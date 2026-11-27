// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

/// <summary>
/// Workspaces with their own Git administration. The historical
/// provider name is retained for compatibility. No agent-controlled Git configuration is loaded by the worker.
/// </summary>
public sealed partial class GitWorktreeWorkspaces : IWorkspaceProvider
{
    private readonly IReadOnlyList<string>? auditCommand;
    private readonly Action? beforeReferenceUpdate;
    private readonly ConditionalWeakTable<PreparedWorkspace, Review> reviews = new();

    /// <summary>Uses the installed Vericairn command as the isolated scope observer.</summary>
    public GitWorktreeWorkspaces() { }

    internal GitWorktreeWorkspaces(IReadOnlyList<string> auditCommand, Action? beforeReferenceUpdate = null)
    {
        this.auditCommand = auditCommand;
        this.beforeReferenceUpdate = beforeReferenceUpdate;
    }

    /// <inheritdoc />
    public ProviderDescriptor Descriptor { get; } = new(
        "git-worktree", IWorkspaceProvider.Contract, "implemented", ["prepare"],
        [
            "Requires git on the PATH. The historical provider id is retained; new workspaces are independent repositories.",
            "Keeps index, references and objects inside the run workspace, fetching only its starting commit and ancestry. The clone's working tree and index never change; the audited branch is fetched into it after settlement, with a guarded reference update.",
            "Reuses a branch's workspace path only inside the selected root. A run replaces its contents with a clean checkout. Save uncommitted work before starting another run.",
        ]);

    /// <inheritdoc />
    public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
        Prepare(clone, branch, baseReference, directory, Path.GetDirectoryName(Path.GetFullPath(directory))!);

    /// <inheritdoc />
    public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory, string workspaceRoot)
        => Prepare(clone, branch, baseReference, directory, workspaceRoot, clean: false);

    /// <inheritdoc />
    public PreparedWorkspace PrepareClean(string clone, string branch, string? baseReference, string directory, string workspaceRoot)
        => Prepare(clone, branch, baseReference, directory, workspaceRoot, clean: true);

    private PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory, string workspaceRoot, bool clean)
    {
        Checkout checkout = Locate(clone, branch, baseReference, directory, workspaceRoot);
        directory = checkout.Directory;
        bool reused = checkout.Reused;
        string? expected = checkout.CloneHead;
        string registration = checkout.Registration;
        bool isolated = clean || checkout.Isolated;
        WorkspaceSnapshot? unused = null;
        if (!reused || clean)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            string parent = WorkspacePaths.Canonical(Path.GetDirectoryName(directory)!);
            if (!Within(checkout.Root, parent) && !Same(checkout.Root, parent))
                throw new ProviderRefusedException("The workspace parent resolves outside the selected workspace root.");

            // Publish only a complete checkout. Only a fresh worker-created repository is passed to Git as a working repository.
            string preparing = Path.Combine(parent, ".vericairn-preparing-" + Guid.NewGuid().ToString("N"));
            try
            {
                WorkspaceGitCommand.Require(parent, "init", "--quiet", "--template=", "--object-format=" + (checkout.Head.Length == 64 ? "sha256" : "sha1"), preparing);
                if (clean)
                {
                    using var view = new WorkspaceGitView(checkout.Objects, checkout.Head);
                    WorkspaceGitCommand.Require(preparing, "fetch", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", "--no-auto-maintenance", "--",
                        view.Path, "refs/heads/review");
                }
                else
                {
                    File.WriteAllText(Path.Combine(preparing, ".git", "objects", "info", "alternates"), checkout.Objects.Replace('\\', '/') + "\n");
                }
                WorkspaceGitCommand.Require(preparing, "update-ref", "refs/heads/" + branch, checkout.Head);
                WorkspaceGitCommand.Require(preparing, "symbolic-ref", "HEAD", "refs/heads/" + branch);
                WorkspaceGitCommand.Require(preparing, "reset", "--hard", checkout.Head);
                if (!reused && checkout.Head == checkout.BaseCommit)
                    unused = WorkspaceScopeProbe.Capture(preparing, WorkspaceScopeAudit.Deadline, auditCommand, includeGit: true);
                if (reused)
                    ReplaceCheckout(checkout, branch, preparing);
                else
                    Directory.Move(preparing, directory);
            }
            finally
            {
                if (Directory.Exists(preparing)) WorkspaceCleanup.Delete(preparing);
            }
            directory = WorkspacePaths.Canonical(directory);
        }

        PreparedWorkspace? workspace = null;
        try
        {
            string git = Path.Combine(directory, ".git");
            string head = WorkspaceGitScope.Head(git, "refs/heads/" + branch);
            if (head != checkout.Head || CloneHead(clone, branch) != expected)
                throw new ProviderRefusedException("The branch moved during preparation. Preserve the workspace and reconcile the branch before retrying.");
            using (var view = new WorkspaceGitView(Path.Combine(git, "objects"), head))
                WorkspaceGitCommand.Require(view.Path, "cat-file", "-e", head + "^{commit}");
            string preparation = Guid.NewGuid().ToString("N");
            workspace = new PreparedWorkspace(directory, branch, head, reused);
            var review = new Review(clone, expected, git, registration, preparation, isolated)
            {
                Unused = unused,
                PreparedGit = clean ? unused ?? WorkspaceScopeProbe.Capture(directory, WorkspaceScopeAudit.Deadline, auditCommand, includeGit: true) : null,
            };
            reviews.Add(workspace, review);
            Register(registration, new Location(directory, expected, preparation, isolated));
            review.Registered = true;
            return workspace;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            string? retained = workspace is null ? "Its completed preparation could not be verified." : DiscardUnused(workspace, null, string.Empty);
            string guidance = retained is null ? string.Empty
                : $" Workspace kept at '{directory}'. {retained} Preserve its commits and files before removing it or choosing a root that contains it.";
            throw new ProviderRefusedException(exception.Message + guidance, exception);
        }
    }

    /// <inheritdoc />
    public WorkspaceSnapshot Capture(PreparedWorkspace workspace) => WorkspaceScopeProbe.Capture(workspace.Path, WorkspaceScopeAudit.Deadline, auditCommand);

    /// <inheritdoc />
    public RunScope CheckScope(PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted) => CheckScope(workspace, baseline, permitted, []);

    /// <inheritdoc />
    public RunScope CheckScope(PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted, IReadOnlyList<string> excluded)
    {
        WorkspaceSnapshot after = WorkspaceScopeProbe.Capture(workspace.Path, WorkspaceScopeAudit.Deadline, auditCommand, workspace.Branch, workspace.Commit, baseline.GitDirectory,
            startExclude: baseline.ExcludeHash);
        RunScope scope = WorkspaceScopeAudit.Compare(baseline, after, permitted, excluded);
        if (reviews.TryGetValue(workspace, out Review? review))
            review.Head = baseline.Identity is not null && baseline.Identity == after.Identity
                && Same(review.GitDirectory, baseline.GitDirectory ?? string.Empty) ? after.Head : null;
        return scope;
    }

    /// <inheritdoc />
    public string? RetainForReview(PreparedWorkspace workspace)
    {
        if (!reviews.TryGetValue(workspace, out Review? review) || review.Head is null)
            return "The workspace branch was not fetched: its committed scope audit is unavailable or incomplete. Preserve the workspace for review.";
        try
        {
            // Never fetch from the agent's repository itself: upload-pack would load its configuration. The disposable
            // source exposes only the audited object id and object storage, never hooks, includes, remotes or helpers.
            if (WorkspaceGitScope.Head(review.GitDirectory, "refs/heads/" + workspace.Branch) != review.Head)
                return "The workspace branch was not fetched: its head changed after the scope audit. Preserve the workspace for review.";
            if (CloneHead(review.Clone, workspace.Branch) != review.Expected)
                return "The workspace branch was not fetched: the branch in the registered clone moved unexpectedly after preparation. Preserve the workspace and reconcile the branch before retrying.";
            RefuseCheckedOut(review.Clone, workspace.Branch, null);
            using var view = new WorkspaceGitView(Path.Combine(review.GitDirectory, "objects"), review.Head);
            WorkspaceGitCommand.Require(review.Clone, "fetch", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", "--no-auto-maintenance", "--", view.Path, "refs/heads/review");
            // Fetch objects first, then compare-and-swap the destination ref. A concurrent move, creation or deletion
            // cannot be overwritten, including a move to a descendant of the expected head.
            RefuseCheckedOut(review.Clone, workspace.Branch, null);
            beforeReferenceUpdate?.Invoke();
            if (Git(review.Clone, out _, "update-ref", "--no-deref", "refs/heads/" + workspace.Branch, review.Head,
                review.Expected ?? new string('0', review.Head.Length)) != 0)
                return "The workspace branch was not retained: the registered clone refused the guarded branch update, possibly because the branch moved during the fetch. Preserve the workspace and reconcile the branch.";
            review.Expected = review.Head;
            try { Register(review.Registration, new Location(workspace.Path, review.Head, review.Preparation, review.Isolated)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return "The workspace branch was fetched, but its local recovery registration could not be saved. Preserve the workspace; preparation can recover when the clone still has this head.";
            }
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            // Git diagnostics may contain local paths or configuration. This message is safe for the existing run signal.
            return "The workspace branch was not fetched: Git could not safely read its objects or update the registered clone; the branch may be checked out there. Preserve the workspace for review.";
        }
    }

    /// <summary>
    /// Refuses a directory at the workspace's location that is not this branch's own repository of the clone, naming it and why: one
    /// the catalogue registered and someone altered, or one the worker never prepared, such as a clone made by hand.
    /// </summary>
    private static void OwnRepository(string directory, string common, string branch, bool registered, bool isolated)
    {
        string git = Path.Combine(directory, ".git");
        if (File.Exists(git) && Same(WorkspaceGitScope.DirectoryOf(directory), common))
            throw new ProviderRefusedException($"Branch {branch} has a legacy linked worktree at '{directory}'. Preserve its committed and uncommitted work, then use git worktree remove with that path from the registered clone. Retry to prepare an independent workspace repository.");
        if (Unowned() is not string why) return;
        throw new ProviderRefusedException(registered
            ? $"The registered workspace of branch {branch} at '{directory}' was altered: {why} Preserve its work, then remove that directory or name another branch."
            : $"'{directory}' exists but is not a registered workspace of branch {branch}: {why} The worker prepares and registers each workspace itself; to install dependencies before the agent starts, prepare one with vericairn worker run --prepare-only and install there. Preserve anything in that directory, then remove it or name another branch.");

        string? Unowned()
        {
            if (!Path.Exists(git)) return "it has no .git directory.";
            FileAttributes attributes = File.GetAttributes(git);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return "its .git is a symbolic link or reparse point.";
            if ((attributes & FileAttributes.Directory) == 0) return "its .git is a file pointing elsewhere, not its own repository directory.";
            if (Path.Exists(Path.Combine(git, "commondir"))) return "its .git shares another repository's administration (.git/commondir).";
            if (isolated)
            {
                if (Path.Exists(Path.Combine(git, "objects", "info", "alternates"))) return "its isolated object store now borrows objects.";
            }
            else
            {
                string alternate;
                try { alternate = WorkspaceGitScope.Read(Path.Combine(git, "objects", "info", "alternates"), 32768).TrimEnd('\r', '\n'); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return "it does not borrow the registered clone's objects, having no readable .git/objects/info/alternates of its own; a repository made with git clone is not a worker workspace.";
                }

                bool borrowed;
                try { borrowed = Same(Path.GetFullPath(alternate), Path.Combine(common, "objects")); }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { borrowed = false; }
                if (!borrowed) return "its .git/objects/info/alternates names objects other than the registered clone's.";
            }
            string head;
            try { head = WorkspaceGitScope.Read(Path.Combine(git, "HEAD"), 4096).Trim(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return "its .git/HEAD is missing or unreadable."; }
            return head == "ref: refs/heads/" + branch ? null : $"its HEAD is not on branch {branch}.";
        }
    }

    private static void RefuseCheckedOut(string clone, string branch, string? root)
    {
        string inventory = WorkspaceGitCommand.Require(clone, "worktree", "list", "--porcelain", "-z");
        string? existing = null;
        foreach (string field in inventory.Split('\0'))
        {
            if (field.StartsWith("worktree ", StringComparison.Ordinal)) existing = Path.GetFullPath(field[9..]);
            else if (field == "branch refs/heads/" + branch && existing is not null)
            {
                string physical = Directory.Exists(existing) ? WorkspacePaths.Canonical(existing) : existing;
                if (Same(physical, WorkspacePaths.Canonical(clone)))
                    throw new ProviderRefusedException($"Branch {branch} is checked out in the registered clone; choose a work branch so its working tree stays unchanged.");
                string where = root is not null && !Within(root, physical) ? ", outside the selected workspace root" : string.Empty;
                throw new ProviderRefusedException($"Branch {branch} has a legacy linked worktree at '{physical}'{where}. Preserve its committed and uncommitted work, then use git worktree remove with that path from the registered clone. Retry to prepare an independent workspace repository.");
            }
        }
    }

    private static string? CloneHead(string clone, string branch) => Git(clone, out string head, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch) == 0 ? head.Trim() : null;

    private static string Registration(string common, string branch) => Path.Combine(VericairnHome.Path(), "workspaces",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((OperatingSystem.IsLinux() ? common : common.ToUpperInvariant()) + "\n" + branch))) + ".json");

    private static void Register(string registration, Location location)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(registration)!);
        // Replace rather than opening an existing entry for writing; the catalogue is outside every agent workspace.
        string temporary = registration + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(location));
            File.Move(temporary, registration, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static bool Within(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative != "." && !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void RefuseLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new ProviderRefusedException("The workspace is a symbolic link or reparse point; no repository was prepared through it.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static string CanonicalRoot(string directory)
    {
        var missing = new Stack<string>();
        var parent = new DirectoryInfo(Path.GetFullPath(directory));
        while (!parent.Exists)
        {
            RefuseLink(parent.FullName);
            missing.Push(parent.Name);
            parent = parent.Parent ?? throw new ProviderRefusedException("The workspace root could not be canonicalized.");
        }
        string path = WorkspacePaths.Canonical(parent.FullName);
        foreach (string name in missing) path = Path.Combine(path, name);
        return path;
    }

    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    private static int Git(string directory, out string output, params string[] arguments) => WorkspaceGitCommand.Run(directory, out output, arguments);

    private sealed record Location(string Path, string? CloneHead, string? Preparation = null, bool Isolated = false);

    private sealed class Review(string clone, string? expected, string gitDirectory, string registration, string preparation, bool isolated)
    {
        internal string Clone { get; } = clone;
        internal string? Expected { get; set; } = expected;
        internal string GitDirectory { get; } = gitDirectory;
        internal string Registration { get; } = registration;
        internal string Preparation { get; } = preparation;
        internal bool Isolated { get; } = isolated;
        internal WorkspaceSnapshot? PreparedGit { get; set; }
        internal bool Registered { get; set; }
        internal string? Head { get; set; }
        internal WorkspaceSnapshot? Unused { get; init; }
    }
}
