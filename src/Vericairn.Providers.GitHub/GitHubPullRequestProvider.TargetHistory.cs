// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    /// <inheritdoc />
    public string? ObserveVisibility(string destination)
    {
        Destination(destination);
        try
        {
            using JsonDocument document = Read("api", $"repos/{destination}");
            JsonElement repository = document.RootElement;
            string visibility = Text(repository, "visibility");
            return string.Equals(Text(repository, "full_name"), destination, StringComparison.OrdinalIgnoreCase)
                && visibility is "public" or "private" or "internal" ? visibility : null;
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            return null;
        }
    }

    /// <inheritdoc />
    public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
        CancellationToken cancellationToken = default)
    {
        Destination(destination);
        Commit(baseline);
        if (through is not null) Commit(through);
        string? head = null;
        string? reason = null;
        bool baselineMissing = false;
        List<PinnedHistoryCommit> newestFirst = [];
        IReadOnlyList<TargetHistoryAddition> additions = [];
        HashSet<string>? reachable = null;
        try
        {
            using JsonDocument document = ReadBranch(destination, branch, cancellationToken);
            string tip = Text(document.RootElement.GetProperty("commit"), "sha");
            Commit(tip);
            string endpoint = through ?? tip;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = tip;
            while (cursor is not null && seen.Add(cursor))
            {
                if (cursor == endpoint) head = endpoint;
                if (cursor == baseline) break;

                PinnedHistoryCommit commit = ReadHistoryCommit(destination, cursor, cancellationToken);
                if (head is not null) newestFirst.Add(commit);
                cursor = commit.FirstParent;
            }

            if (head is null)
                reason = "The selected landing was not found between the live target head and the audit baseline.";
            else if (cursor is null)
            {
                baselineMissing = true;
                reason = "The audit baseline is absent from the target's first-parent history.";
                bool reachedCommonParent;
                try { reachedCommonParent = TrimToCommonFirstParent(destination, baseline, newestFirst, cancellationToken); }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception) || exception is OperationCanceledException)
                {
                    reachedCommonParent = false;
                }
                if (!reachedCommonParent) reason += " A common first parent with the baseline could not be established.";
            }
            else if (cursor != baseline)
            {
                reason = "The host reported a cycle in the target's first-parent history.";
            }

            if (head is not null && (cursor == baseline && newestFirst.Any(commit => commit.HasSideParents)
                || baselineMissing && newestFirst.Count != 0))
            {
                try
                {
                    HashSet<string> range = ReadReachableRange(destination, baseline, head, cancellationToken);
                    if (!baselineMissing && newestFirst.Any(commit => !range.Contains(commit.Sha)))
                        throw new ProviderRefusedException("The newly reachable range omitted a first-parent landing.");
                    additions = ReadAdditionalCommits(destination, newestFirst, range, cancellationToken);
                    reachable = range;
                }
                catch (Exception exception) when (IncompleteCheckedPushRead(exception) || exception is OperationCanceledException)
                {
                    const string gap = "The target's pinned newly reachable range could not be read completely.";
                    reason = reason is null ? gap : reason + " " + gap;
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason ??= "The target history read was canceled.";
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            reason ??= head is null ? "The exact target history endpoint could not be read."
                : "The target's pinned first-parent history could not be read completely.";
        }

        bool readCommitHistory = reason is null;
        List<TargetHistoryCommit> commits = CompareTargetWorkflows(destination, newestFirst, reachable, cancellationToken, out bool workflowsComplete);
        if (!workflowsComplete) reason ??= "The queue workflow could not be read at every pinned target commit.";
        return new(head, commits, Complete: reason is null, Reason: reason, BaselineMissing: baselineMissing)
        {
            AdditionalCommits = additions,
            CommitHistoryRead = readCommitHistory,
        };
    }

    private sealed record PinnedHistoryCommit(string Sha, string Tree, string[] Parents)
    {
        public string? FirstParent => Parents.FirstOrDefault();
        public bool HasSideParents => Parents.Skip(1).Any(parent => parent != Parents[0]);
    }

    private PinnedHistoryCommit ReadHistoryCommit(string destination, string sha, CancellationToken cancellationToken)
    {
        using JsonDocument document = ReadPinnedCommit(destination, sha, cancellationToken);
        JsonElement commit = document.RootElement;
        string[] parents = [.. commit.GetProperty("parents").EnumerateArray().Select(parent => Text(parent, "sha"))];
        foreach (string parent in parents) Commit(parent);
        return new(sha, PinnedTree(commit), parents);
    }

    private HashSet<string> ReadReachableRange(string destination, string baseline, string head, CancellationToken cancellationToken)
    {
        // Keep only immutable commit IDs and the total from each page within the process output bound.
        ProcessResult result = Invoke(["api", $"repos/{destination}/compare/{baseline}...{head}?per_page=100", "--paginate",
            "--jq", "[.total_commits, (.commits[].sha)] | @tsv"], cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("The host's pinned comparison is incomplete.");

        int? expected = null;
        var range = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] page = line.TrimEnd('\r').Split('\t');
            if (!int.TryParse(page[0], NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                || expected is not null && expected != count)
                throw new ProviderRefusedException("The host's pinned comparison changed across pages.");
            expected = count;
            foreach (string sha in page.Skip(1))
            {
                Commit(sha);
                if (sha == baseline || !range.Add(sha)) throw new ProviderRefusedException("The host's pinned comparison repeated a commit.");
            }
        }
        if (range.Count != expected) throw new ProviderRefusedException("The host's pinned comparison omitted commits.");
        return range;
    }

    private IReadOnlyList<TargetHistoryAddition> ReadAdditionalCommits(string destination, List<PinnedHistoryCommit> newestFirst,
        HashSet<string> reachable, CancellationToken cancellationToken)
    {
        var firstParents = new HashSet<string>(newestFirst.Select(commit => commit.Sha), StringComparer.Ordinal);
        var additions = new Dictionary<string, TargetHistoryAddition>(StringComparer.Ordinal);
        for (int index = newestFirst.Count - 1; index >= 0; index--)
        {
            PinnedHistoryCommit landing = newestFirst[index];
            var pending = new Stack<string>(landing.Parents.Skip(1));
            while (pending.TryPop(out string? sha))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!reachable.Contains(sha) || firstParents.Contains(sha) || additions.ContainsKey(sha)) continue;
                // The oldest landing that made this commit reachable owns its attribution.
                PinnedHistoryCommit commit = ReadHistoryCommit(destination, sha, cancellationToken);
                additions.Add(sha, new(sha, landing.Sha, commit.Parents));
                foreach (string parent in commit.Parents) pending.Push(parent);
            }
        }
        if (reachable.Any(sha => !firstParents.Contains(sha) && !additions.ContainsKey(sha)))
            throw new ProviderRefusedException("The host's comparison contained commits beyond the pinned target history.");
        return [.. additions.Values.OrderBy(addition => addition.Commit, StringComparer.Ordinal)];
    }

    private bool TrimToCommonFirstParent(string destination, string baseline, List<PinnedHistoryCommit> newestFirst,
        CancellationToken cancellationToken)
    {
        var newPath = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < newestFirst.Count; index++) newPath.Add(newestFirst[index].Sha, index);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (string? cursor = baseline; cursor is not null && seen.Add(cursor);)
        {
            if (newPath.TryGetValue(cursor, out int shared))
            {
                newestFirst.RemoveRange(shared, newestFirst.Count - shared);
                return true;
            }
            cursor = ReadHistoryCommit(destination, cursor, cancellationToken).FirstParent;
        }
        return false;
    }

    private List<TargetHistoryCommit> CompareTargetWorkflows(string destination, List<PinnedHistoryCommit> newestFirst, HashSet<string>? reachable,
        CancellationToken cancellationToken, out bool complete)
    {
        var entries = new Dictionary<(string Tree, string Path), TreeEntry?>();
        var commits = new List<TargetHistoryCommit>(newestFirst.Count);
        complete = true;
        for (int index = newestFirst.Count - 1; index >= 0; index--)
        {
            PinnedHistoryCommit commit = newestFirst[index];
            bool changed = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                TreeEntry? before = commit.FirstParent is string parent
                    ? WorkflowRevision(destination, index + 1 < newestFirst.Count ? newestFirst[index + 1].Tree
                        : ReadPinnedTree(destination, parent, cancellationToken), entries, cancellationToken)
                    : null;
                changed = WorkflowRevision(destination, commit.Tree, entries, cancellationToken) != before;
            }
            catch (Exception exception) when (exception is OperationCanceledException || IncompleteCheckedPushRead(exception))
            {
                complete = false;
            }
            commits.Add(new(commit.Sha, changed, commit.FirstParent) { PreviouslyReachable = reachable is not null && !reachable.Contains(commit.Sha) });
        }
        return commits;
    }
}
