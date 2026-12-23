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
}

/// <summary>The Software Domain Pack's read-only provider capability for auditing a declared target.</summary>
public interface ITargetHistoryProvider : IPullRequestProvider
{
    ChangeAuditRead? IPullRequestProvider.ReadCheckedAudit(CheckedAuditInput input, CancellationToken cancellationToken) =>
        SoftwareTargetAudit.Read(this, input, cancellationToken);

    /// <summary>Observes the repository's own visibility, or null when it is unavailable.</summary>
    string? ObserveVisibility(string destination);

    /// <summary>Reads the newly reachable range and its first-parent links to the observed tip or specified landing.</summary>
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
        if (history is not null && SoftwareTargetHistory.Commit(head) && (range.Through is null || head == range.Through)
            && ValidLinks(history, range.Baseline))
        {
            rows.AddRange(history.Commits.Select(row => (row.Commit, row.FirstParent, row.QueueWorkflowChanged, row.PreviouslyReachable)));
            additions.AddRange(history.AdditionalCommits.Select(row => new SoftwareTargetHistory.Addition(row.Commit, row.Landing, row.Parents)));
            linked = history.Complete && !history.BaselineMissing
                && (history.Commits.Count == 0 ? head == range.Baseline : history.Commits[0].FirstParent == range.Baseline);
            rewrite = history.BaselineMissing;
        }
        else
        {
            head = null;
        }
        if (rewrite) gaps.Add("The first-parent path no longer reaches the recorded baseline. The target may have been rewritten.");
        if (!linked && history?.Reason is { Length: > 0 and <= 220 } reason) gaps.Add(reason);
        else if (!linked && !rewrite) gaps.Add("The provider could not establish the target's first-parent interval.");
        if (visibility is null) gaps.Add("The host's visibility could not be read.");
        if (input.RequiresStatus && rules is not { Complete: true }) gaps.Add("The required host rules could not be read.");
        return SoftwareTargetHistory.Receipt(range, head, rows, additions, input.Covered, visibility,
            EstateModel.BodyString(input.Configuration.Repository, "visibility"), rulesDrift, rewrite,
            gaps.Count == 0 ? null : string.Join(' ', gaps), linked, input.AvailableReceiptBytes);
    }

    private static bool ValidLinks(TargetHistoryObservation observation, string baseline)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (TargetHistoryCommit row in observation.Commits)
        {
            if (!SoftwareTargetHistory.Commit(row.Commit) || row.Commit == baseline || !seen.Add(row.Commit)
                || row.FirstParent is not null && !SoftwareTargetHistory.Commit(row.FirstParent)
                || previous is not null && row.FirstParent != previous) return false;
            previous = row.Commit;
        }
        if (previous is not null && previous != observation.Head) return false;
        var landings = new HashSet<string>(seen, StringComparer.Ordinal);
        return (observation.BaselineMissing || observation.Commits.All(row => !row.PreviouslyReachable))
            && observation.AdditionalCommits.All(row => SoftwareTargetHistory.Commit(row.Commit) && row.Commit != baseline
                && seen.Add(row.Commit) && landings.Contains(row.Landing)
                && row.Parents.All(parent => parent != row.Commit && SoftwareTargetHistory.Commit(parent))
                && row.Parents.Distinct(StringComparer.Ordinal).Count() == row.Parents.Count);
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
