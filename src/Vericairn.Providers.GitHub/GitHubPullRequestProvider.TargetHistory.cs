// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Records.Types;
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

        const string canceled = "The target history read was canceled.";
        const string endpointUnreadable = "The exact target history endpoint could not be read.";
        const string baselineAbsent = "The audit baseline is absent from the target's first-parent history.";
        const string selectedMissing = "The selected landing was not found between the live target head and the audit baseline.";
        string tip;
        PinnedHistoryCommit? branchCommit;
        try
        {
            using JsonDocument document = ReadTargetHistoryJson(cancellationToken,
                "api", $"repos/{destination}/branches/{Uri.EscapeDataString(branch)}");
            if (Text(document.RootElement, "name") != branch)
                throw new ProviderRefusedException("The host returned a different branch.");
            JsonElement observedTip = document.RootElement.GetProperty("commit");
            tip = ExactComparisonId(observedTip.GetProperty("sha"))
                ?? throw new ProviderRefusedException("The host returned an unreadable branch tip.");
            branchCommit = ReadBranchTipMetadata(observedTip, tip);
        }
        catch (OperationCanceledException)
        {
            return new(null, [], false, SoftwareTargetHistory.WithHostCount(canceled, null)) { CommitHistoryRead = false };
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            return new(null, [], false, SoftwareTargetHistory.WithHostCount(endpointUnreadable, null)) { CommitHistoryRead = false };
        }

        string endpoint = through ?? tip;
        if (tip == baseline)
            return new(endpoint == baseline ? endpoint : null, [], endpoint == baseline, endpoint == baseline ? null : selectedMissing)
            {
                CommitHistoryRead = endpoint == baseline,
            };

        (TargetComparison comparison, TargetWalk walk, bool stopped) =
            ReadTargetComparison(destination, baseline, tip, endpoint, branchCommit, cancellationToken);
        if (comparison.Unanswered && !stopped)
            (comparison, walk, stopped) = ReadCommitList(destination, baseline, tip, endpoint, branchCommit, comparison, walk, cancellationToken);

        // The comparison runs to the branch's tip. Later pushes make its total grow, so it counts the audited range only when that ends there.
        int? count = endpoint == tip ? comparison.Count : null;
        string? reason = null;
        if (stopped)
            reason = SoftwareTargetHistory.WithHostCount(canceled, count);
        else if (walk.Cycle)
            reason = SoftwareTargetHistory.WithHostCount("The host reported a cycle in the target's first-parent history.", count);
        else if (!comparison.Complete || !walk.ReachedEveryCommit)
            reason = SoftwareTargetHistory.WithHostCount((comparison.BaselineAbsent ? baselineAbsent + " " : "")
                + "The target's pinned newly reachable range could not be read completely.", count);
        else if (walk.Head is null)
            reason = selectedMissing;
        else if (walk.BaselineMissing)
        {
            reason = baselineAbsent;
            if (walk.NoCommonFirstParent) reason += " A common first parent with the baseline could not be established.";
        }

        bool readCommitHistory = !stopped && comparison.Complete && walk.ReachedEveryCommit && walk.Head is not null;
        CancellationToken workflowStop = stopped ? new CancellationToken(true) : cancellationToken;
        List<TargetHistoryCommit> commits = CompareTargetWorkflows(destination, walk.NewestFirst, workflowStop, out bool workflowsComplete);
        if (!workflowsComplete && reason is null)
        {
            const string workflowUnread = "The queue workflow could not be read at every pinned target commit.";
            // Every commit of the range was read here, so a missing total leaves nothing unknown.
            reason = count is null ? workflowUnread : SoftwareTargetHistory.WithHostCount(workflowUnread, count);
        }
        return new(walk.Head, commits, Complete: reason is null, Reason: reason,
            BaselineMissing: walk.BaselineMissing || comparison.BaselineAbsent && walk.Head is not null)
        {
            AdditionalCommits = walk.Additions,
            CommitHistoryRead = readCommitHistory,
        };
    }

    private sealed record PinnedHistoryCommit(string Sha, string Tree, string[] Parents)
    {
        public string? FirstParent => Parents.FirstOrDefault();
    }

    private sealed record TargetWalk(string? Head, List<PinnedHistoryCommit> NewestFirst, List<TargetHistoryAddition> Additions,
        bool BaselineMissing, bool NoCommonFirstParent, bool ReachedEveryCommit, bool Cycle);

    private static TargetWalk WalkTargetHistory(TargetComparison comparison, string baseline, string tip, string endpoint)
    {
        List<PinnedHistoryCommit> newestFirst = [];
        var firstParents = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = tip;
        int endpointIndex = -1;
        bool cycle = false;
        while (cursor is not null)
        {
            if (cursor == endpoint && endpointIndex < 0) endpointIndex = newestFirst.Count;
            if (cursor == baseline || !comparison.Commits.TryGetValue(cursor, out PinnedHistoryCommit? commit)) break;
            if (!firstParents.Add(cursor))
            {
                cycle = true;
                break;
            }
            newestFirst.Add(commit);
            cursor = commit.FirstParent;
        }

        // A walk that reached the baseline has it as the merge base. A list for another base can leave out commits of this range.
        bool otherBase = cursor == baseline && comparison.MergeBase is { } mergeBase && mergeBase != baseline;
        if (otherBase) comparison = comparison with { Complete = false, Prior = new HashSet<string>(StringComparer.Ordinal) };

        bool provedPrior = cursor is null || cursor == baseline || comparison.Prior.Contains(cursor);
        // The comparison excludes the baseline's ancestry. An unlisted parent is a known boundary
        // only after all pages were read, or when the host's answer shows that the baseline already held it.
        bool boundaryKnown = provedPrior || comparison.Complete;
        Dictionary<string, TargetHistoryAddition> additions = cycle ? []
            : AttributeTargetAdditions(comparison, newestFirst, firstParents, baseline, boundaryKnown);
        bool reachedEveryCommit = !cycle && !otherBase && newestFirst.Count + additions.Count == comparison.Commits.Count
            && (newestFirst.Count != 0 || comparison.Prior.Contains(tip));
        if (comparison.Complete && !reachedEveryCommit && !cycle)
        {
            comparison = comparison with { Complete = false };
            boundaryKnown = provedPrior;
            additions = AttributeTargetAdditions(comparison, newestFirst, firstParents, baseline, boundaryKnown);
        }

        string? head = endpointIndex >= 0 ? endpoint : null;
        bool baselineMissing = head is not null && boundaryKnown && !cycle && cursor != baseline;
        if (head is null) return new(null, [], [], false, false, reachedEveryCommit, cycle);

        newestFirst.RemoveRange(0, endpointIndex);
        var selectedLandings = newestFirst.Select(commit => commit.Sha).ToHashSet(StringComparer.Ordinal);
        return new(head, newestFirst,
            [.. additions.Values.Where(addition => selectedLandings.Contains(addition.Landing)).OrderBy(addition => addition.Commit, StringComparer.Ordinal)],
            baselineMissing, cursor is null, reachedEveryCommit, cycle);
    }

    private static Dictionary<string, TargetHistoryAddition> AttributeTargetAdditions(TargetComparison comparison,
        List<PinnedHistoryCommit> newestFirst, HashSet<string> firstParents, string baseline, bool previousAncestryKnown)
    {
        var additions = new Dictionary<string, TargetHistoryAddition>(StringComparer.Ordinal);
        for (int index = newestFirst.Count - 1; index >= 0 && previousAncestryKnown; index--)
        {
            PinnedHistoryCommit landing = newestFirst[index];
            var pending = new Stack<string>(landing.Parents.Skip(1));
            while (pending.TryPop(out string? sha))
            {
                if (sha == baseline || comparison.Prior.Contains(sha) || firstParents.Contains(sha) || additions.ContainsKey(sha)) continue;
                if (!comparison.Commits.TryGetValue(sha, out PinnedHistoryCommit? commit))
                {
                    // A missing path could already contain commits found under a later landing.
                    previousAncestryKnown &= comparison.Complete;
                    continue;
                }

                additions.Add(sha, new(sha, landing.Sha, commit.Parents));
                foreach (string parent in commit.Parents) pending.Push(parent);
            }
        }
        return additions;
    }
}
