// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>One verified first-parent link and any observed change to the checked-push queue workflow.</summary>
public sealed record TargetHistoryCommit(string Commit, bool QueueWorkflowChanged, string? FirstParent = null)
{
    /// <summary>Whether this first-parent link was already reachable from the baseline before a rewrite.</summary>
    public bool PreviouslyReachable { get; init; }
}

/// <summary>A newly reachable commit outside the first-parent path, its introducing landing and its parents.</summary>
public sealed record TargetHistoryAddition(string Commit, string Landing, IReadOnlyList<string> Parents);

/// <summary>
/// The verified first-parent links of the target interval, oldest first. If a read is incomplete the retained links
/// do not establish coverage. The head is null when the requested endpoint could not be verified on the branch.
/// </summary>
public sealed record TargetHistoryObservation(string? Head, IReadOnlyList<TargetHistoryCommit> Commits, bool Complete = true,
    string? Reason = null, bool BaselineMissing = false)
{
    /// <summary>Newly reachable commits outside the first-parent path.</summary>
    public IReadOnlyList<TargetHistoryAddition> AdditionalCommits { get; init; } = [];

    /// <summary>
    /// Whether all commit links were read, independently of queue workflow observations.
    /// When unset, the audit counts the commit history as unread, whatever interval the observation gives.
    /// </summary>
    public bool? CommitHistoryRead { get; init; }
}

/// <summary>The Software Domain Pack's read-only provider capability for auditing a declared target.</summary>
public interface ITargetHistoryProvider : IPullRequestProvider
{
    ChangeAuditRead? IPullRequestProvider.ReadCheckedAudit(CheckedAuditInput input, CancellationToken cancellationToken) =>
        SoftwareTargetAudit.Read(this, input, cancellationToken);

    /// <summary>Observes the repository's own visibility, or null when it is unavailable.</summary>
    string? ObserveVisibility(string destination);

    /// <summary>Reads the newly reachable range and its first-parent links to the observed tip or specified landing.</summary>
    /// <remarks>
    /// Report <see cref="TargetHistoryObservation.CommitHistoryRead"/> independently of queue workflow observations.
    /// If it is unset, the audit keeps the commits it can verify, records that the history could not be read
    /// completely, and asks the operator about it. This holds for a complete interval too.
    /// </remarks>
    TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
        CancellationToken cancellationToken = default);
}


internal static class SoftwareTargetAudit
{
    internal static ChangeAuditRead Read(ITargetHistoryProvider provider, CheckedAuditInput input, CancellationToken cancellationToken)
    {
        ChangeAuditScope scope = input.Scope;
        ChangeAuditRange range = input.Range;
        TargetHistoryObservation? history = TryRead(() =>
            provider.ObserveTargetHistory(scope.Destination, scope.Target, range.Baseline, range.Through, cancellationToken));
        string? visibility = cancellationToken.IsCancellationRequested ? null : TryRead(() => provider.ObserveVisibility(scope.Destination));
        if (visibility is not ("public" or "private" or "internal")) visibility = null;
        CheckedPushRulesObservation? rules = !cancellationToken.IsCancellationRequested && input.RequiresStatus && provider is ICheckedPushProvider checkedPush
            ? TryRead(() => checkedPush.ObserveCheckedPushRules(scope.Destination, scope.Target)) : null;
        string? queue = input.Configuration.Declaration.Entry.TryGetProperty("mergeQueue", out var declared) ? declared.GetString() : null;
        bool rulesDrift = rules is { Complete: true }
            && (queue == "required" && !rules.MergeQueueRequired || queue == "none" && rules.MergeQueueRequired
                || rules.MergeQueueRequired && rules.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal)
                || !rules.RequiredChecks.Contains(rules.MergeQueueRequired ? CheckedPushStatus.QueueCheck : CheckedPushStatus.Context, StringComparer.Ordinal));

        string? head = history?.Head;
        List<(string Commit, string? Parent, bool Workflow, bool Prior)> rows = [];
        List<SoftwareTargetHistory.Addition> additions = [];
        var gaps = new List<string>();
        bool linked = false;
        bool rewrite = false;
        bool historyAttention;
        string? linkGap = null;
        if (history is not null && SoftwareTargetHistory.Commit(head) && (range.Through is null || head == range.Through))
        {
            linkGap = ReadLandings(history, range.Baseline, rows);
            if (ReadAdditions(history, range.Baseline, rows, additions) is { } sideGap)
            {
                additions.Clear();
                linkGap = linkGap is null ? sideGap : $"{linkGap} {sideGap}";
            }
            rewrite = history.BaselineMissing;
            bool rooted = rows.Count == 0 ? head == range.Baseline : rows[0].Parent == range.Baseline;
            linked = history.Complete && history.CommitHistoryRead == true && !rewrite && rooted && linkGap is null;
            historyAttention = linkGap is not null || !rooted && !rewrite
                || history.CommitHistoryRead != true;
        }
        else
        {
            historyAttention = history is null or { CommitHistoryRead: not true } or { Complete: true }
                || head is not null || history.Commits.Count != 0 || history.AdditionalCommits.Count != 0;
            head = null;
        }
        bool unconfirmedHistory = history is { CommitHistoryRead: null };
        if (unconfirmedHistory) gaps.Add("The target commit history could not be read completely.");
        if (rewrite) gaps.Add("The first-parent path no longer reaches the recorded baseline. The target may have been rewritten.");
        if (linkGap is not null) gaps.Add(linkGap);
        else if (!linked && history?.Reason is { Length: > 0 and <= 220 } reason) gaps.Add(reason);
        else if (!linked && !rewrite && !unconfirmedHistory) gaps.Add("The provider could not establish the target's first-parent interval.");
        if (visibility is null) gaps.Add("The host's visibility could not be read.");
        if (input.RequiresStatus && rules is not { Complete: true }) gaps.Add("The required host rules could not be read.");
        return SoftwareTargetHistory.Receipt(range, head, rows, additions, input.Covered, visibility,
            EstateModel.BodyString(input.Configuration.Repository, "visibility"), rulesDrift, rewrite,
            gaps.Count == 0 ? null : string.Join(' ', gaps), linked, input.AvailableReceiptBytes, historyAttention, input.MeasureReceipt);
    }

    private static string? ReadLandings(TargetHistoryObservation observation, string baseline,
        List<(string Commit, string? Parent, bool Workflow, bool Prior)> rows)
    {
        // An invalid older link cannot invalidate the contiguous suffix pinned to the endpoint.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? expected = observation.Head;
        string? gap = null;
        for (int index = observation.Commits.Count - 1; index >= 0; index--)
        {
            TargetHistoryCommit row = observation.Commits[index];
            if (!SoftwareTargetHistory.Commit(row.Commit) || row.Commit == baseline || row.Commit != expected
                || row.PreviouslyReachable && !observation.BaselineMissing)
            {
                gap = "The provider could not establish every first-parent landing.";
                break;
            }
            seen.Add(row.Commit);
            if (row.FirstParent is not null && (!SoftwareTargetHistory.Commit(row.FirstParent) || seen.Contains(row.FirstParent)))
            {
                rows.Add((row.Commit, null, false, row.PreviouslyReachable));
                gap = "The provider reported an invalid first-parent link or a cycle.";
                break;
            }
            rows.Add((row.Commit, row.FirstParent, row.QueueWorkflowChanged, row.PreviouslyReachable));
            expected = row.FirstParent;
        }
        rows.Reverse();
        return gap;
    }

    private static string? ReadAdditions(TargetHistoryObservation observation, string baseline,
        List<(string Commit, string? Parent, bool Workflow, bool Prior)> rows, List<SoftwareTargetHistory.Addition> additions)
    {
        if (observation.AdditionalCommits.Count == 0) return null;
        var landings = rows.Select(row => row.Commit).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(landings, StringComparer.Ordinal);
        foreach (TargetHistoryAddition row in observation.AdditionalCommits)
        {
            if (!SoftwareTargetHistory.Commit(row.Commit) || row.Commit == baseline
                || !seen.Add(row.Commit) || !landings.Contains(row.Landing))
                return "The provider could not establish every side commit in the newly reachable range.";
            if (row.Parents is null)
                return "The provider could not read every side commit's parent links.";

            var unique = new HashSet<string>(StringComparer.Ordinal);
            var parents = new List<string>(row.Parents.Count);
            foreach (string parent in row.Parents)
            {
                if (!SoftwareTargetHistory.Commit(parent) || parent == row.Commit)
                    return "The provider reported an invalid side commit parent link.";
                if (unique.Add(parent)) parents.Add(parent);
            }
            additions.Add(new(row.Commit, row.Landing, parents));
        }
        return HasParentCycle(rows, additions) ? "The provider reported a cycle in the side commit parent links." : null;
    }

    private static bool HasParentCycle(List<(string Commit, string? Parent, bool Workflow, bool Prior)> rows,
        List<SoftwareTargetHistory.Addition> additions)
    {
        var landingLinks = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var parents = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            List<string> links = row.Parent is null ? [] : [row.Parent];
            landingLinks.Add(row.Commit, links);
            parents.Add(row.Commit, links);
        }
        foreach (var addition in additions)
        {
            // A commit introduced by a landing is reachable from that landing.
            landingLinks[addition.Landing].Add(addition.Commit);
            parents.Add(addition.Commit, addition.Parents);
        }
        var incoming = parents.Keys.ToDictionary(commit => commit, _ => 0, StringComparer.Ordinal);
        foreach (IReadOnlyList<string> links in parents.Values)
            foreach (string parent in links)
                if (incoming.TryGetValue(parent, out int count)) incoming[parent] = count + 1;
        var pending = new Queue<string>(incoming.Where(pair => pair.Value == 0).Select(pair => pair.Key));
        int visited = 0;
        while (pending.TryDequeue(out string? commit))
        {
            visited++;
            foreach (string parent in parents[commit])
                if (incoming.ContainsKey(parent) && --incoming[parent] == 0) pending.Enqueue(parent);
        }
        return visited != parents.Count;
    }

    private static T? TryRead<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
            or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }
}
