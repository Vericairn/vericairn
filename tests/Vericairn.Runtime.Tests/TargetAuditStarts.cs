// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Where each audit starts, worked out the slow way: from all the records that were there when the audit was recorded, anew for each audit
/// and with no order of work that saves anything. The product works it out in one pass over the records, and must say the same. The way of
/// version 0.9.7 before FIX-267 is here too, so that a test can say where and why a start is another one now.
/// </summary>
internal static class TargetAuditStarts
{
    private static readonly string[] Pins = ["product", "productHash", "repository", "repositoryHash", "destination", "target", "head"];

    /// <summary>Compares the start of every audit of a merge, and of the next look at each merge. Gives each start that is another one now.</summary>
    internal static IReadOnlyList<string> Compare(EstateModel model, Action<bool, string> check)
    {
        var differences = new List<string>();
        foreach (RecordEnvelope receipt in model.OfType("operation").Where(ChangeAuditProfile.Shipped.IsReceipt).Where(receipt => Fact(receipt, "operation") is not null))
        {
            EstateModel then = Until(model, receipt, itself: false);
            Same(then, model.ById[Fact(receipt, "operation")!], Fact(receipt, "targetRun") is { } run ? model.ById[run] : null, "audit " + receipt.Id);

            // What was recorded later changes nothing about which asks answered for the audit.
            string[] now = [.. ChangeAuditProfile.Shipped.Standing(model, receipt).Asks.Where(ask => GoalRules.Before(ask, receipt)).Select(ask => ask.Id)];
            string[] first = [.. ChangeAuditProfile.Shipped.Standing(Until(model, receipt, itself: true), receipt).Asks.Select(ask => ask.Id)];
            check(first.SequenceEqual(now), "a later record changed which asks answered for audit " + receipt.Id);
        }
        foreach (RecordEnvelope merge in model.OfType("operation").Where(IsLanded)) Same(model, merge, null, "the next audit of merge " + merge.Id);
        return differences;

        void Same(EstateModel records, RecordEnvelope merge, RecordEnvelope? run, string audit)
        {
            var scope = new ChangeAuditScope(Fact(merge, "repository")!, EstateModel.BodyString(merge, "provider")!, Fact(merge, "destination")!, Fact(merge, "target")!);
            string through = (run is null ? null : SoftwareTargetHistory.QueueGroup(records, merge, run)) ?? Fact(merge, "mergeCommit")!;
            var reasons = new List<string>();
            string expected = Start(records, scope, merge, through, reasons);
            ChangeAuditRange? range = ChangeAuditProfile.Shipped.Range(records, scope, merge, run);
            check((expected, through) == (range?.Baseline, range?.Through), $"{audit} starts at {range?.Baseline}, and worked out anew at {expected}");
            string before = StartBefore(records, scope, merge, through);
            if (before == expected) return;
            check(reasons.Count > 0, $"{audit} starts at {expected}, before FIX-267 at {before}, and nothing explains it");
            differences.Add($"{audit}: {expected[^4..]}, before FIX-267 {before[^4..]}: {string.Join(", ", reasons)}");
        }
    }

    // The corrected way. An audit covers its range once asks answer for all that it found, and until the branch was without its end.
    private static string Start(EstateModel model, ChangeAuditScope scope, RecordEnvelope merge, string through, List<string> reasons)
    {
        RecordEnvelope[] receipts = [.. Ordered(model.OfType("operation").Where(record => ChangeAuditProfile.Shipped.IsReceipt(record)
            && ChangeAuditProfile.Shipped.MatchesTarget(model, scope, record) && model.Counts(record)))];
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        var places = new HashSet<(string Commit, string Landing)>();
        foreach (RecordEnvelope receipt in receipts)
        {
            foreach (string[] row in Rows(receipt, "history-"))
            {
                places.Add((row[0], row[0]));
                if (row[1] != "-") parents[row[0]] = row[1];
            }
            foreach (string[] row in Rows(receipt, "addition-"))
            {
                places.Add((row[0], row[1]));
                if (row.Length > 3 && SoftwareTargetHistory.Commit(row[3])) parents[row[0]] = row[3];
            }
        }

        string first = FirstStart(model, scope)!;
        var covering = new List<RecordEnvelope>();
        foreach (RecordEnvelope receipt in receipts)
        {
            for (; covering is [.., var last] && Lost(receipt, last); covering.RemoveAt(covering.Count - 1))
                reasons.Add($"the branch was without {Fact(last, "observedHead")![^4..]} at audit {receipt.Id}");
            if (Fact(receipt, "complete") != "true" || Fact(receipt, "operation") is not { } operation
                || Fact(receipt, "baseline") != (covering is [.., var end] ? Fact(end, "observedHead") : first) || !ProvenCoverage(model, scope, receipt)) continue;
            ChangeAuditStanding standing = ChangeAuditProfile.Shipped.Standing(model, receipt);
            if (standing.Open.Count > 0 || operation == merge.Id && Fact(receipt, "through") == through) continue;
            if (Fact(receipt, "observedHead") != through && Rows(receipt, "history-").Any(row => row[0] == through && row[1] != "-"))
            {
                reasons.Add($"audit {receipt.Id} goes past the merge");
                continue;
            }
            if (Fact(receipt, "attention") == "true" && standing.Asks.All(ask => ask.Subject != receipt.Reference)) reasons.Add($"asks of other audits answer for audit {receipt.Id}");
            covering.Add(receipt);
        }
        return covering is [.., var newest] ? Fact(newest, "observedHead")! : first;

        // Whether an audit since then shows that the branch was without the other one's end.
        bool Lost(RecordEnvelope seen, RecordEnvelope covered)
        {
            string lost = Fact(covered, "observedHead")!;
            if (Fact(seen, "observedHead") is not { } head || string.CompareOrdinal(seen.Body.GetProperty("observed").GetProperty("at").GetString(), covered.At) < 0) return false;
            string[] line = Line(head), landings = [.. places.Where(place => place.Commit == lost).Select(place => place.Landing).Append(lost)];
            string[][] seenRows = [.. Rows(seen, "history-"), .. Rows(seen, "addition-")];
            if (seenRows.Any(row => row[0] == lost) || landings.Any(line.Contains)) return false;
            bool whole = Fact(seen, "through") is null || GoalRules.Before(covered, model.ById[model.Chain(model.ById[Fact(seen, "operation")!])[0]]);
            if (landings.Any(landing => Line(landing).Contains(head))) return whole;
            bool read = Fact(seen, "historyComplete") == "true" || Fact(seen, "historyVersion") is "4" or "5" && Fact(seen, "historyAttention") is null && Fact(seen, "retentionGap") is null;
            return read && (landings.All(landing => Line(landing).Intersect(line).Any())
                || whole && Rows(covered, "history-").Any(row => row[0] == lost) && Line(Fact(covered, "baseline")!).Contains(Fact(seen, "baseline")));
        }

        string[] Line(string from)
        {
            var line = new List<string>();
            for (string? commit = from; commit is not null && !line.Contains(commit); commit = parents.GetValueOrDefault(commit)) line.Add(commit);
            return [.. line];
        }
    }

    // Before FIX-267 only its own ask let the next audit start after one, also after the next one's own end, and nothing took that back.
    private static string StartBefore(EstateModel model, ChangeAuditScope scope, RecordEnvelope merge, string through)
    {
        string start = FirstStart(model, scope)!;
        foreach (RecordEnvelope receipt in Ordered(model.OfType("operation").Where(receipt => ChangeAuditProfile.Shipped.IsReceipt(receipt)
            && Fact(receipt, "complete") == "true" && Fact(receipt, "operation") is { } operation && (operation != merge.Id || Fact(receipt, "through") != through)
            && ChangeAuditProfile.Shipped.MatchesTarget(model, scope, receipt) && model.Counts(receipt))))
            if (Fact(receipt, "baseline") == start && ProvenCoverage(model, scope, receipt)
                && (Fact(receipt, "attention") != "true" || model.OfType("ask").Any(ask => ask.Subject == receipt.Reference && model.Counts(ask))))
                start = Fact(receipt, "observedHead")!;
        return start;
    }

    private static bool ProvenCoverage(EstateModel model, ChangeAuditScope scope, RecordEnvelope receipt)
    {
        if (!model.ById.TryGetValue(Fact(receipt, "operation")!, out RecordEnvelope? merge) || receipt.Subject != merge.Reference
            || Pins.Any(name => Fact(receipt, name) != Fact(merge, name))
            || Fact(merge, "declaration") is { } key && (Fact(receipt, "declaration") != key || Fact(receipt, "declarationHash") != Fact(merge, "declarationHash"))
            || !Merges(model, scope, receipt).Any(candidate => candidate.Id == merge.Id)
            || EstateModel.BodyString(receipt, "action") != "change-observe" || EstateModel.BodyString(receipt, "status") != "observed-success"
            || !model.Chain(receipt).Any(id => EstateModel.BodyString(model.ById[id], "status") == "dispatched")) return false;
        string? through = Fact(receipt, "through");
        string? runId = Fact(receipt, "targetRun");
        if (through == Fact(merge, "mergeCommit") ? runId is not null || Fact(receipt, "targetRunHash") is not null
            : runId is null || !model.ById.TryGetValue(runId, out RecordEnvelope? run) || run.ComputedHash != Fact(receipt, "targetRunHash")
                || !GoalRules.Before(run, receipt) || SoftwareTargetHistory.QueueGroup(model, merge, run) != through) return false;
        return SoftwareTargetHistory.SettledFactsAgree(receipt) && SoftwareTargetHistory.VisibilityPinMatches(model, receipt, scope)
            && SoftwareTargetHistory.ValidFindings(receipt,
            commit => Merges(model, scope, receipt).Where(candidate => Fact(candidate, "mergeCommit") == commit).Select(candidate => Fact(candidate, "head")),
            commit => model.OfType("operation").Any(run => GoalRules.Before(run, receipt) && Fact(run, "operation") is { } id
                && Merges(model, scope, receipt).FirstOrDefault(candidate => candidate.Id == id) is { } of && SoftwareTargetHistory.QueueGroup(model, of, run) == commit));
    }

    private static string? FirstStart(EstateModel model, ChangeAuditScope scope) =>
        Ordered(Merges(model, scope, null)).FirstOrDefault() is not { } first ? null
            : SoftwareTargetHistory.Commit(Fact(first, "targetHead")) ? Fact(first, "targetHead") : Fact(first, "mergeCommit");

    private static IEnumerable<RecordEnvelope> Merges(EstateModel model, ChangeAuditScope scope, RecordEnvelope? before) =>
        model.OfType("operation").Where(record => IsLanded(record) && (before is null || GoalRules.Before(record, before))
            && ChangeAuditProfile.Shipped.MatchesTarget(model, scope, record) && model.Counts(record) && ChangeOperationRules.LastMergeDispatch(model, record) is not null);

    private static bool IsLanded(RecordEnvelope record) => EstateModel.BodyString(record, "action") == "change-merge"
        && EstateModel.BodyString(record, "status") == "observed-success" && SoftwareTargetHistory.Commit(Fact(record, "mergeCommit"));

    private static IEnumerable<RecordEnvelope> Ordered(IEnumerable<RecordEnvelope> records) =>
        records.OrderBy(record => record.AtTime).ThenBy(record => record.Id, StringComparer.Ordinal);

    private static IEnumerable<string[]> Rows(RecordEnvelope receipt, string prefix)
    {
        for (int index = 0; Fact(receipt, FormattableString.Invariant($"{prefix}{index}")) is { } row; index++) yield return row.Split(' ');
    }

    // The records as they were just before or just after one of them, each superseded only by one of them.
    private static EstateModel Until(EstateModel model, RecordEnvelope last, bool itself)
    {
        RecordEnvelope[] kept = [.. model.CountingRecords.Where(record => GoalRules.Before(record, last) || itself && record.Id == last.Id)];
        Dictionary<string, RecordEnvelope> byId = kept.ToDictionary(record => record.Id, StringComparer.Ordinal);
        Dictionary<string, string> superseded = model.SupersededBy.Where(pair => byId.ContainsKey(pair.Key) && byId.ContainsKey(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var then = new EstateModel(model.Root, kept, byId, superseded, new FindingList()) { Manifest = model.Manifest, ObjectReader = model.ObjectReader };
        then.ApplyCounting(model.Trust, new HashSet<string>(), superseded);
        return then;
    }

    private static string? Fact(RecordEnvelope record, string name) => ChangeAuditProfile.Fact(record, name);
}
