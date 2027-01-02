// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Where each audit starts, worked out as before FIX-267: from all the records that were there when the audit was recorded, anew for each
/// audit and with no order of work that saves anything. The product works it out in one pass over the records, and must say the same.
/// </summary>
internal static class TargetAuditStarts
{
    private static readonly string[] Pins = ["product", "productHash", "repository", "repositoryHash", "destination", "target", "head"];

    /// <summary>Compares the start of every audit of a merge, and of the next look at each merge.</summary>
    internal static void Compare(EstateModel model, Action<bool, string> check)
    {
        foreach (RecordEnvelope receipt in model.OfType("operation").Where(ChangeAuditProfile.Shipped.IsReceipt).Where(receipt => Fact(receipt, "operation") is not null))
            Same(Until(model, receipt), model.ById[Fact(receipt, "operation")!], Fact(receipt, "targetRun") is { } run ? model.ById[run] : null, "audit " + receipt.Id);
        foreach (RecordEnvelope merge in model.OfType("operation").Where(IsLanded)) Same(model, merge, null, "the next audit of merge " + merge.Id);

        void Same(EstateModel records, RecordEnvelope merge, RecordEnvelope? run, string audit)
        {
            string through = (run is null ? null : SoftwareTargetHistory.QueueGroup(records, merge, run)) ?? Fact(merge, "mergeCommit")!;
            string expected = Start(records, merge, through);
            ChangeAuditRange? range = ChangeAuditProfile.Shipped.Range(records, Scope(merge), merge, run);
            check((expected, through) == (range?.Baseline, range?.Through), $"{audit} starts at {range?.Baseline}, and before FIX-267 at {expected}");
        }
    }

    /// <summary>The start of the merge's next audit: from where the first checked merge found the branch, over each whole audit of a merge that has its ask.</summary>
    internal static string Start(EstateModel model, RecordEnvelope merge, string through)
    {
        ChangeAuditScope scope = Scope(merge);
        RecordEnvelope first = Ordered(Merges(model, scope, null)).First();
        string start = SoftwareTargetHistory.Commit(Fact(first, "targetHead")) ? Fact(first, "targetHead")! : Fact(first, "mergeCommit")!;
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

    private static ChangeAuditScope Scope(RecordEnvelope merge) =>
        new(Fact(merge, "repository")!, EstateModel.BodyString(merge, "provider")!, Fact(merge, "destination")!, Fact(merge, "target")!);

    private static IEnumerable<RecordEnvelope> Merges(EstateModel model, ChangeAuditScope scope, RecordEnvelope? before) =>
        model.OfType("operation").Where(record => IsLanded(record) && (before is null || GoalRules.Before(record, before))
            && ChangeAuditProfile.Shipped.MatchesTarget(model, scope, record) && model.Counts(record) && ChangeOperationRules.LastMergeDispatch(model, record) is not null);

    private static bool IsLanded(RecordEnvelope record) => EstateModel.BodyString(record, "action") == "change-merge"
        && EstateModel.BodyString(record, "status") == "observed-success" && SoftwareTargetHistory.Commit(Fact(record, "mergeCommit"));

    private static IEnumerable<RecordEnvelope> Ordered(IEnumerable<RecordEnvelope> records) =>
        records.OrderBy(record => record.AtTime).ThenBy(record => record.Id, StringComparer.Ordinal);

    // The records as they were just before one of them, each superseded only by one of them.
    private static EstateModel Until(EstateModel model, RecordEnvelope last)
    {
        RecordEnvelope[] kept = [.. model.CountingRecords.Where(record => GoalRules.Before(record, last))];
        Dictionary<string, RecordEnvelope> byId = kept.ToDictionary(record => record.Id, StringComparer.Ordinal);
        Dictionary<string, string> superseded = model.SupersededBy.Where(pair => byId.ContainsKey(pair.Key) && byId.ContainsKey(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var then = new EstateModel(model.Root, kept, byId, superseded, new FindingList()) { Manifest = model.Manifest, ObjectReader = model.ObjectReader };
        then.ApplyCounting(model.Trust, new HashSet<string>(), superseded);
        return then;
    }

    private static string? Fact(RecordEnvelope record, string name) => ChangeAuditProfile.Fact(record, name);
}
