// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitWorktreeWorkspaces
{
    private sealed record Checkout(string RegisteredClone, string Root, string Directory, string Objects, string Head, string? BaseCommit, string? CloneHead,
        string Registration, bool Reused, bool Isolated);

    private static Checkout Locate(string clone, string branch, string? baseReference, string directory, string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clone);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string common = Common(clone);
        if (Git(clone, out _, "check-ref-format", "refs/heads/" + branch) != 0 || branch.StartsWith('-'))
            throw new ProviderRefusedException($"'{branch}' is not a branch name git accepts.");

        string root = CanonicalRoot(workspaceRoot);
        RefuseCheckedOut(clone, branch, root);
        string registration = Registration(common, branch);
        Location? registered = null;
        if (File.Exists(registration))
        {
            try
            {
                registered = JsonSerializer.Deserialize<Location>(WorkspaceGitScope.Read(registration, 65536))
                    ?? throw new JsonException();
                if (string.IsNullOrWhiteSpace(registered.Path) || !Path.IsPathFullyQualified(registered.Path)
                    || registered.CloneHead is not null && !WorkspaceGitScope.ObjectId(registered.CloneHead)
                    || registered.Preparation is not null && !Guid.TryParseExact(registered.Preparation, "N", out _)) throw new JsonException();
            }
            catch (JsonException exception)
            {
                throw new ProviderRefusedException("The local workspace registration is unreadable; preserve the workspace and repair its registration before retrying.", exception);
            }
            if (Directory.Exists(registered.Path)) directory = registered.Path;
        }

        string? expected = CloneHead(clone, branch);
        RefuseLink(directory);
        bool reused = Directory.Exists(directory);
        string reference = (string.IsNullOrWhiteSpace(baseReference) ? "HEAD" : baseReference) + "^{commit}";
        string? baseCommit = Git(clone, out string resolved, "rev-parse", "--verify", "--end-of-options", reference) == 0 ? resolved.Trim() : null;
        string objects = Path.Combine(common, "objects");
        string? head = expected ?? baseCommit;
        bool isolated = false;
        if (reused)
        {
            directory = WorkspacePaths.Canonical(directory);
            if (!Within(root, directory))
                throw new ProviderRefusedException($"Branch {branch} already has a workspace at '{directory}', outside the selected workspace root. Preserve its work, then remove that workspace directory, or configure a root containing it.");
            bool catalogued = registered is not null && Same(registered.Path, directory);
            isolated = catalogued && registered!.Isolated;
            OwnRepository(directory, common, branch, catalogued, isolated);
            string git = Path.Combine(directory, ".git");
            head = WorkspaceGitScope.Head(git, "refs/heads/" + branch);
            objects = Path.Combine(git, "objects");
            if (catalogued && registered!.CloneHead != expected && expected != head)
                throw new ProviderRefusedException("The branch in the registered clone moved unexpectedly since this workspace was prepared or retained. Preserve the workspace and reconcile the branch before retrying.");
        }
        else
        {
            directory = CanonicalRoot(Path.GetFullPath(directory));
            if (!Within(root, directory)) throw new ProviderRefusedException("The workspace resolves outside the selected workspace root.");
        }

        if (head is null || !WorkspaceGitScope.ObjectId(head))
            throw new ProviderRefusedException("The requested workspace base could not be resolved to a commit.");
        RefuseLink(objects);
        RefuseLink(Path.Combine(objects, "info"));
        return new(clone, root, directory, objects, head, baseCommit, expected, registration, reused, isolated);
    }

    private static string Common(string clone) => Git(clone, out string common, "rev-parse", "--path-format=absolute", "--git-common-dir") == 0
        ? WorkspacePaths.Canonical(common.TrimEnd('\r', '\n'))
        : throw new ProviderRefusedException("The registered clone is not a git repository with this git.");

    private static void ReplaceCheckout(Checkout checkout, string branch, string preparing)
    {
        string git = Path.Combine(checkout.Directory, ".git");
        RefuseLink(checkout.Directory);
        RefuseLink(git);
        if (WorkspaceGitScope.Head(git, "refs/heads/" + branch) != checkout.Head || CloneHead(checkout.RegisteredClone, branch) != checkout.CloneHead)
            throw new ProviderRefusedException("The branch moved while its clean checkout was prepared. Preserve the workspace and reconcile the branch before retrying.");
        string previous = preparing + "-previous";
        Directory.Move(checkout.Directory, previous);
        try { Directory.Move(preparing, checkout.Directory); }
        catch
        {
            if (!Path.Exists(checkout.Directory)) Directory.Move(previous, checkout.Directory);
            throw;
        }
        WorkspaceCleanup.Delete(previous);
    }

    /// <inheritdoc />
    public WorkspaceHistory CheckHistory(string clone, string branch, string? baseReference, string directory, string workspaceRoot)
    {
        try
        {
            Checkout checkout = Locate(clone, branch, baseReference, directory, workspaceRoot);
            return ReadHistory(clone, checkout.Objects, checkout.Head);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return new(null, [], [], "The workspace branch and its complete commit ancestry could not be verified.")
            {
                CheckoutProblem = (exception as ProviderRefusedException)?.Message,
            };
        }
    }

    /// <inheritdoc />
    public WorkspaceHistory CheckCommitHistory(string clone, string head)
    {
        if (!WorkspaceGitScope.ObjectId(head)) return new(null, [], [], "An exact Git commit is required.");
        try { return ReadHistory(clone, Path.Combine(Common(clone), "objects"), head); }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return new(head, [], [], "The repository's committed history could not be verified.");
        }
    }

    private static WorkspaceHistory ReadHistory(string clone, string objects, string head)
    {
        try
        {
            RefuseLink(objects);
            RefuseLink(Path.Combine(objects, "info"));
            using var view = new WorkspaceGitView(objects, head);
            string inventory = WorkspaceGitCommand.Require(view.Path, "rev-list", "--parents", "--max-count=100001", head, "--");
            string[] lines = inventory.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length is 0 or > 100000)
                return new(head, [], [], "The workspace history could not be verified within its commit inventory limit.");
            var parents = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (string line in lines)
            {
                string[] commits = line.TrimEnd('\r').Split(' ');
                if (commits.Any(id => !WorkspaceGitScope.ObjectId(id)) || !parents.TryAdd(commits[0], commits[1..]))
                    return new(head, [], [], "Git returned an invalid workspace commit inventory.");
            }

            if (parents.Values.SelectMany(p => p).Any(p => !parents.ContainsKey(p)))
                return new(head, [], [], "The workspace commit history is incomplete.");
            string? remote = Git(clone, out string origin, "remote", "get-url", "origin") == 0 ? origin.Trim() : null;
            return new(head, [.. parents.Keys], [.. parents.Where(p => p.Value.Count == 0).Select(p => p.Key).Order(StringComparer.Ordinal)], null)
            {
                Parents = parents,
                Remote = remote,
                RenderRange = (@base, reviewedHead) => RenderRange(objects, @base, reviewedHead),
                ReadInstructionFiles = commit => parents.ContainsKey(commit) ? ReadInstructions(objects, commit)
                    : new WorkspaceInstructions(new Dictionary<string, byte[]>(StringComparer.Ordinal), "The instruction review commit is outside the verified history."),
            };
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return new(head, [], [], "The branch head's complete commit ancestry could not be verified.");
        }
    }

    private static string? RenderRange(string objects, string @base, string head)
    {
        if (!WorkspaceGitScope.ObjectId(@base) || !WorkspaceGitScope.ObjectId(head)) return null;
        try
        {
            using var view = new WorkspaceGitView(objects, head);
            return WorkspaceGitCommand.Require(view.Path, "-c", "core.quotePath=true", "log", "--format=raw", "--encoding=UTF-8",
                "--topo-order", "--reverse", "--no-notes", "--patch", "--full-index", "--binary", "--no-renames", "--no-color",
                "--no-ext-diff", "--no-textconv", "--diff-merges=separate", "--unified=3", "--src-prefix=a/", "--dst-prefix=b/",
                @base + ".." + head, "--");
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void CheckPreparedHistory(PreparedWorkspace workspace) => _ = CheckPrepared(workspace);

    /// <inheritdoc />
    public string? CheckPreparedInstructions(PreparedWorkspace workspace, IReadOnlyDictionary<string, string> instructions) =>
        PreparedInstructionProblem(CheckPrepared(workspace), instructions);

    private WorkspaceSnapshot CheckPrepared(PreparedWorkspace workspace)
    {
        if (!reviews.TryGetValue(workspace, out Review? review) || review.PreparedGit is not { Problem: null, Identity: not null } before)
            throw new ProviderRefusedException("The clean workspace's Git administration was not inventoried before setup.");
        WorkspaceSnapshot after = WorkspaceScopeProbe.Capture(workspace.Path, WorkspaceScopeAudit.Deadline, auditCommand, includeGit: true);
        if (after.Problem is not null || after.Identity != before.Identity
            || GitFiles(before).Any(file => after.Files.GetValueOrDefault(file.Key) != file.Value)
            || GitFiles(after).Any(file => !before.Files.ContainsKey(file.Key)))
            throw new ProviderRefusedException("The clean workspace's Git administration changed after preparation; leave it unchanged in the setup command.");

        return after;

        static IEnumerable<KeyValuePair<string, string>> GitFiles(WorkspaceSnapshot snapshot) => snapshot.Files
            .Where(f => (f.Key == ".git" || f.Key.StartsWith(".git/", StringComparison.Ordinal)) && f.Key != ".git/index");
    }

    /// <inheritdoc />
    public WorkspaceCommits? SettlementCommits(PreparedWorkspace workspace) =>
        reviews.TryGetValue(workspace, out Review? review) && review.Head is string head ? new(workspace.Commit, head) : null;
}
