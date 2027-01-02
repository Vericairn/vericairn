// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    // Each page is one compact line, so a canceled or failed process can still give complete earlier pages.
    private const string TargetComparisonFilter =
        "[(try .total_commits catch null), (try .merge_base_commit.sha catch null), "
        + "(try (.commits | if type == \"array\" then map(try [.sha, .commit.tree.sha, "
        + "(.parents | if type == \"array\" then map(.sha) else null end)] catch null) else null end) catch null)] | @json";

    /// <summary>The new commits that one way of asking gave, and what it showed about the history before them.</summary>
    private sealed record TargetComparison(Dictionary<string, PinnedHistoryCommit> Commits, string? MergeBase, int? Count,
        bool Complete, bool Retryable)
    {
        /// <summary>Commits that the baseline is known to hold already.</summary>
        public HashSet<string> Prior { get; init; } = MergeBase is null ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal) { MergeBase };

        /// <summary>The host did not give the whole answer, or a part of it is unreadable, as opposed to an answer that contradicts itself.</summary>
        public bool Unanswered { get; init; }

        /// <summary>The branch does not contain the baseline.</summary>
        public bool BaselineAbsent { get; init; }
    }

    private (TargetComparison Comparison, TargetWalk Walk, bool Stopped) ReadTargetComparison(string destination, string baseline,
        string tip, string endpoint, PinnedHistoryCommit? branchCommit, CancellationToken cancellationToken)
    {
        string[] arguments = ["api", $"repos/{destination}/compare/{baseline}...{tip}?per_page=100", "--paginate", "--jq", TargetComparisonFilter];

        if (cancellationToken.IsCancellationRequested)
        {
            TargetComparison empty = new(new(StringComparer.Ordinal), null, null, false, false);
            return (empty, WalkTargetHistory(empty, baseline, tip, endpoint), true);
        }

        var first = ReadOnce();
        if (first.Stopped || !first.Comparison.Retryable) return first;
        try { WaitForTargetHistoryRetry(cancellationToken); }
        catch (OperationCanceledException) { return (first.Comparison, first.Walk, true); }

        var second = ReadOnce();
        // Attempts are separate observations. Preserve the attempt with more proved material if neither finished.
        int firstPlaced = first.Walk.NewestFirst.Count + first.Walk.Additions.Count;
        int secondPlaced = second.Walk.NewestFirst.Count + second.Walk.Additions.Count;
        if (second.Comparison.Complete && second.Walk.ReachedEveryCommit || secondPlaced > firstPlaced
            || (secondPlaced == firstPlaced && (second.Comparison.Count is not null || first.Comparison.Count is null)))
            return (second.Comparison with { Count = second.Comparison.Count ?? first.Comparison.Count }, second.Walk, second.Stopped);
        return (first.Comparison with { Count = first.Comparison.Count ?? second.Comparison.Count }, first.Walk, second.Stopped);

        (TargetComparison Comparison, TargetWalk Walk, bool Stopped) ReadOnce()
        {
            ProcessResult result = Invoke(arguments, cancellationToken);
            bool stopped = TargetHistoryStopped(result, cancellationToken);
            TargetComparison comparison = ParseTargetComparison(result, baseline, tip, branchCommit, stopped);
            return (comparison, WalkTargetHistory(comparison, baseline, tip, endpoint), stopped || cancellationToken.IsCancellationRequested);
        }
    }

    private static TargetComparison ParseTargetComparison(ProcessResult result, string baseline, string tip,
        PinnedHistoryCommit? branchCommit, bool stopped)
    {
        int? expected = null;
        bool valid = true;
        bool contradicts = false;
        bool totalChanged = false;
        var commits = new Dictionary<string, PinnedHistoryCommit>(StringComparer.Ordinal);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var mergeBases = new HashSet<string>(StringComparer.Ordinal);
        using var output = new StringReader(result.StandardOutput);
        while (output.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement page = document.RootElement;
                if (page.ValueKind != JsonValueKind.Array || page.GetArrayLength() != 3)
                {
                    valid = false;
                    continue;
                }

                if (page[0].ValueKind != JsonValueKind.Number || !page[0].TryGetInt32(out int count) || count < 0)
                    valid = false;
                else
                {
                    totalChanged |= expected is int previousTotal && count != previousTotal;
                    expected ??= count;
                }

                if (ExactComparisonId(page[1]) is not string pageBase) valid = false;
                else mergeBases.Add(pageBase);

                if (page[2].ValueKind != JsonValueKind.Array)
                {
                    valid = false;
                    continue;
                }
                foreach (JsonElement row in page[2].EnumerateArray())
                {
                    string? rowId = row.ValueKind == JsonValueKind.Array && row.GetArrayLength() != 0 ? ExactComparisonId(row[0]) : null;
                    if (rowId is not null && !listed.Add(rowId))
                    {
                        valid = false;
                        commits.Remove(rowId);
                        continue;
                    }
                    PinnedHistoryCommit? commit = ParseComparisonCommit(row, rowId);
                    if (commit is null || commit.Sha == baseline)
                    {
                        valid = false;
                        contradicts |= commit is not null;
                        continue;
                    }
                    commits.Add(commit.Sha, commit);
                }
            }
            catch (JsonException)
            {
                // A trailing fragment may be left when the bounded process is stopped.
                valid = false;
            }
        }

        bool mergeBaseChanged = mergeBases.Count > 1;
        string? mergeBase = mergeBases.Count == 1 ? mergeBases.Single() : null;
        foreach (string announced in mergeBases.Where(listed.Contains))
        {
            // Contradictory evidence establishes neither a newly reachable row nor a prior boundary.
            commits.Remove(announced);
            mergeBase = null;
            valid = false;
            contradicts = true;
        }
        if (branchCommit is not null && commits.TryGetValue(tip, out PinnedHistoryCommit? comparedTip)
            && !SameCommit(branchCommit, comparedTip))
        {
            commits.Remove(tip);
            valid = false;
            contradicts = true;
        }

        bool changed = totalChanged || mergeBaseChanged;
        bool succeeded = result.Outcome == ProcessOutcome.Exited && result.ExitCode == 0;
        bool complete = succeeded && !stopped && valid && !changed && expected == commits.Count;
        // The two histories share no commit. That is an answer, and asking again would give the same one.
        bool unrelated = !succeeded && NoCommonAncestor(result);
        bool retryable = !stopped && !unrelated && (RetryableTargetHistoryRequest(result)
            || succeeded && (changed || valid && expected is int total && commits.Count < total));
        bool unanswered = !stopped && (unrelated || retryable || result.Outcome is ProcessOutcome.TimedOut or ProcessOutcome.OutputLimitExceeded
            || !contradicts && (!valid || expected is null));

        // The live ref can independently supply its tip when the newest page does not arrive.
        // A distinct merge base proves the tip is outside the baseline's ancestry.
        if (!complete && !listed.Contains(tip) && mergeBase is not null && mergeBase != tip && branchCommit is not null)
            commits.Add(tip, branchCommit);
        return new(commits, mergeBase, totalChanged ? null : expected, complete, retryable) { Unanswered = unanswered, BaselineAbsent = unrelated };
    }

    private static bool NoCommonAncestor(ProcessResult result) => result.Outcome == ProcessOutcome.Exited
        && (result.StandardError.Contains("No common ancestor", StringComparison.OrdinalIgnoreCase)
            || result.StandardOutput.Contains("No common ancestor", StringComparison.OrdinalIgnoreCase));

    private static PinnedHistoryCommit? ParseComparisonCommit(JsonElement row, string? sha)
    {
        if (sha is null || row.GetArrayLength() != 3 || ExactComparisonId(row[1]) is not string tree
            || row[2].ValueKind != JsonValueKind.Array)
            return null;
        string[]? parents = ParseComparisonParents(row[2], nested: false);
        return parents is null ? null : new(sha, tree, parents);
    }

    private static PinnedHistoryCommit? ReadBranchTipMetadata(JsonElement observedTip, string sha)
    {
        try
        {
            string? tree = ExactComparisonId(observedTip.GetProperty("commit").GetProperty("tree").GetProperty("sha"));
            string[]? parents = ParseComparisonParents(observedTip.GetProperty("parents"), nested: true);
            return tree is null || parents is null ? null : new(sha, tree, parents);
        }
        catch (Exception exception) when (IncompleteCheckedPushRead(exception))
        {
            // The tip ID remains useful when the branch response omits optional commit metadata.
            return null;
        }
    }

    private static string[]? ParseComparisonParents(JsonElement values, bool nested)
    {
        if (values.ValueKind != JsonValueKind.Array) return null;
        var parents = new string[values.GetArrayLength()];
        int index = 0;
        foreach (JsonElement parent in values.EnumerateArray())
        {
            JsonElement value = nested ? parent.GetProperty("sha") : parent;
            if (ExactComparisonId(value) is not string id) return null;
            parents[index++] = id;
        }
        return parents;
    }

    private static bool SameCommit(PinnedHistoryCommit first, PinnedHistoryCommit second) =>
        first.Tree == second.Tree && first.Parents.SequenceEqual(second.Parents, StringComparer.Ordinal);

    private static string? ExactComparisonId(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 40 } id && Patterns.Commit.IsMatch(id) ? id : null;

    private JsonDocument ReadTargetHistoryJson(CancellationToken cancellationToken, params string[] arguments) =>
        TargetHistoryJson(InvokeTargetHistory(cancellationToken, arguments));

    private ProcessResult InvokeTargetHistory(CancellationToken cancellationToken, params string[] arguments)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProcessResult result = Invoke(arguments, cancellationToken);
        if (TargetHistoryStopped(result, cancellationToken)) throw new OperationCanceledException(cancellationToken);
        if (RetryableTargetHistoryRequest(result))
        {
            WaitForTargetHistoryRetry(cancellationToken);
            result = Invoke(arguments, cancellationToken);
            if (TargetHistoryStopped(result, cancellationToken)) throw new OperationCanceledException(cancellationToken);
        }
        return result;
    }

    private static JsonDocument TargetHistoryJson(ProcessResult result)
    {
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("GitHub could not be observed completely; check gh installation, login and repository access.");
        try { return JsonDocument.Parse(result.StandardOutput); }
        catch (JsonException) { throw new ProviderRefusedException("GitHub returned an unreadable observation."); }
    }

    // Only the caller and the audit's own limit stop the reading. A request that reaches the limit of one call is not asked again,
    // and the reading goes on in another way where it has one.
    private static bool TargetHistoryStopped(ProcessResult result, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested || result.Outcome == ProcessOutcome.Canceled;

    private static bool RetryableTargetHistoryRequest(ProcessResult result) =>
        result.Outcome is ProcessOutcome.NotStarted or ProcessOutcome.Failed
        || result.Outcome == ProcessOutcome.Exited && result.ExitCode != 0;

    private void WaitForTargetHistoryRetry(CancellationToken cancellationToken)
    {
        Task.Delay(targetHistoryRetryDelay, cancellationToken).GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
    }
}
