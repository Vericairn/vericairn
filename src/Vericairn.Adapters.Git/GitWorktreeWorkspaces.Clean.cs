// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitWorktreeWorkspaces
{
    private sealed record Checkout(string RegisteredClone, string Common, string Root, string Directory, string View, string Head,
        string? BaseCommit, string? CloneHead, string Registration, bool Reused, string? Remote);

    private static Checkout Locate(GitHardening sourceScope, GitHardening workspaceScope, string clone, string branch,
        string? baseReference, string directory, string workspaceRoot, IReadOnlyList<RepositoryConfigurationReview>? configurationReviews = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clone);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var adapter = new GitCommandAdapter();
        AcquisitionGitView source;
        AcquisitionConfiguration settings;
        try { (source, settings) = adapter.Acquire(sourceScope, clone, null); }
        catch (ProviderRefusedException refusal)
        {
            throw new ProviderRefusedException("The registered clone is not a git repository that could be acquired safely. " + refusal.Message, refusal);
        }
        if (configurationReviews is not null) Reviewed(settings, configurationReviews);
        if (Git(source.Directory, out _, "check-ref-format", "refs/heads/" + branch) != 0 || branch.StartsWith('-'))
            throw new ProviderRefusedException($"'{branch}' is not a branch name git accepts.");

        string root = CanonicalRoot(workspaceRoot);
        RefuseCheckedOut(source, branch);
        string registration = Registration(source.Common, branch);
        Location? registered = null;
        if (ReadRegistration(registration) is string registrationJson)
        {
            try
            {
                registered = JsonSerializer.Deserialize<Location>(registrationJson)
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

        string? expected = CloneHead(source.Directory, branch);
        RefuseLink(directory);
        bool reused = Directory.Exists(directory);
        string reference = (string.IsNullOrWhiteSpace(baseReference) ? "HEAD" : baseReference) + "^{commit}";
        string? baseCommit = Git(source.Directory, out string resolved, "rev-parse", "--verify", "--end-of-options", reference) == 0 ? resolved.Trim() : null;
        string? head = expected ?? baseCommit;
        string view = source.Directory;
        if (reused)
        {
            directory = WorkspacePaths.Canonical(directory);
            if (!Within(root, directory))
                throw new ProviderRefusedException($"Branch {branch} already has a workspace at '{directory}', outside the selected workspace root. Preserve its work, then remove that workspace directory, or configure a root containing it.");
            bool catalogued = registered is not null && Same(registered.Path, directory);
            OwnRepository(directory, branch, catalogued);
            (AcquisitionGitView existing, AcquisitionConfiguration workspaceSettings) = adapter.Acquire(workspaceScope, directory, null);
            if (configurationReviews is not null) Reviewed(workspaceSettings, configurationReviews, workspace: true);
            view = existing.Directory;
            head = CloneHead(view, branch);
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
        return new(clone, source.Common, root, directory, view, head, baseCommit, expected, registration, reused, settings.Remote);
    }

    private static bool SourceStillMatches(Checkout checkout, string branch, IReadOnlyList<RepositoryConfigurationReview> configurationReviews)
    {
        using GitHardening check = GitHardening.Create();
        (AcquisitionGitView latest, AcquisitionConfiguration settings) = new GitCommandAdapter().Acquire(check, checkout.RegisteredClone, null, includeObjects: false);
        Reviewed(settings, configurationReviews);
        RefuseCheckedOut(latest, branch);
        return Same(latest.Common, checkout.Common) && CloneHead(latest.Directory, branch) == checkout.CloneHead;
    }

    private static void ReplaceCheckout(Checkout checkout, string branch, string preparing,
        IReadOnlyList<RepositoryConfigurationReview> configurationReviews)
    {
        string git = Path.Combine(checkout.Directory, ".git");
        RefuseLink(checkout.Directory);
        RefuseLink(git);
        if (WorkspaceGitScope.Head(git, "refs/heads/" + branch) != checkout.Head || !SourceStillMatches(checkout, branch, configurationReviews))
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
    public WorkspaceHistory CheckHistory(string clone, string branch, string? baseReference, string directory, string workspaceRoot) =>
        CheckHistory(clone, branch, baseReference, directory, workspaceRoot, null);

    /// <inheritdoc />
    public WorkspaceHistory CheckHistory(string clone, string branch, string? baseReference, string directory, string workspaceRoot,
        IReadOnlyList<RepositoryConfigurationReview>? configurationReviews)
    {
        try
        {
            using GitHardening source = GitHardening.Create();
            using GitHardening existing = GitHardening.Create();
            Checkout checkout = Locate(source, existing, clone, branch, baseReference, directory, workspaceRoot, configurationReviews);
            return ReadHistory(checkout.View, checkout.Reused ? checkout.Directory : clone, checkout.Head, checkout.Remote);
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
        try
        {
            using GitHardening scope = GitHardening.Create();
            (AcquisitionGitView view, AcquisitionConfiguration settings) = new GitCommandAdapter().Acquire(scope, clone, null);
            return ReadHistory(view.Directory, clone, head, settings.Remote);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return new(head, [], [], "The repository's committed history could not be verified.");
        }
    }

    private static WorkspaceHistory ReadHistory(string view, string repository, string head, string? remote)
    {
        try
        {
            string inventory = WorkspaceGitCommand.Require(view, "rev-list", "--parents", "--max-count=100001", head, "--");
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
            return new(head, [.. parents.Keys], [.. parents.Where(p => p.Value.Count == 0).Select(p => p.Key).Order(StringComparer.Ordinal)], null)
            {
                Parents = parents,
                Remote = remote,
                RenderRange = (@base, reviewedHead) => RenderRange(repository, @base, reviewedHead),
                ReadInstructionFiles = commit => parents.ContainsKey(commit) ? ReadInstructions(repository, commit)
                    : new WorkspaceInstructions(new Dictionary<string, byte[]>(StringComparer.Ordinal), "The instruction review commit is outside the verified history."),
            };
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return new(head, [], [], "The branch head's complete commit ancestry could not be verified.");
        }
    }

    private static string? RenderRange(string repository, string @base, string head)
    {
        if (!WorkspaceGitScope.ObjectId(@base) || !WorkspaceGitScope.ObjectId(head)) return null;
        try
        {
            using GitHardening scope = GitHardening.Create();
            AcquisitionGitView view = scope.Acquire(repository);
            return WorkspaceGitCommand.Require(view.Directory, "-c", "core.quotePath=true", "log", "--format=raw", "--encoding=UTF-8",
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
        PreparedInstructionProblem(CheckPrepared(workspace, checkInstructionBoundaries: true), instructions);

    private WorkspaceSnapshot CheckPrepared(PreparedWorkspace workspace, bool checkInstructionBoundaries = false)
    {
        if (!reviews.TryGetValue(workspace, out Review? review) || review.PreparedGit is not { Problem: null, Identity: not null } before)
            throw new ProviderRefusedException("The clean workspace's Git administration was not inventoried before setup.");
        WorkspaceSnapshot after = WorkspaceScopeProbe.Capture(workspace.Path, WorkspaceScopeAudit.Deadline, auditCommand, includeGit: true,
            checkInstructionBoundaries: checkInstructionBoundaries);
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
