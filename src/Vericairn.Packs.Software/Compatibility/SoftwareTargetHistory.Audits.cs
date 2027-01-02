// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <remarks>
/// This part works out once for a set of records what the audits of a target say together: which of them have their ask, and where the next
/// audit starts. Every audit asks about all that it found. An earlier ask answers for no later audit.
/// </remarks>
internal sealed partial class SoftwareTargetHistory
{
    // A model is one read of the records, and it is judged by asking about the same target for each of its audits. Nothing is kept longer
    // than the model, or for other records that count or supersede than it has.
    private static readonly ConditionalWeakTable<EstateModel, ConcurrentDictionary<(IReadOnlyList<RecordEnvelope> Counting,
        IReadOnlyDictionary<string, string> Superseded, ChangeAuditScope Scope), Audits>> Known = new();

    private static Audits AuditsOf(EstateModel model, ChangeAuditScope scope) =>
        Known.GetOrCreateValue(model).GetOrAdd((model.CountingRecords, model.SupersededBy, scope), key => new(model, key.Scope));

    internal override RecordEnvelope? Ask(EstateModel model, RecordEnvelope receipt) => AuditsOf(model, ScopeOf(receipt)).Ask(receipt);

    internal override IReadOnlyList<RecordEnvelope> Unasked(EstateModel model, ChangeAuditScope scope) => AuditsOf(model, scope).Unasked;

    /// <summary>The checked merges, the audits and the asks of one target, as they are on record.</summary>
    private sealed class Audits
    {
        private readonly Dictionary<string, RecordEnvelope> merges = new(StringComparer.Ordinal);
        private readonly ILookup<string, RecordEnvelope> landings;
        private readonly Lazy<ILookup<string, (RecordEnvelope Run, RecordEnvelope Merge)>> groups;
        private readonly ILookup<RecordReference, RecordEnvelope> asks;

        // The audits that a later one can start after, oldest first. And since when an audit could start at a commit, because an audit ended
        // there or a checked merge found the branch there.
        private readonly List<Reading> covering = [];
        private readonly Dictionary<string, RecordEnvelope> ends = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RecordEnvelope> found = new(StringComparer.Ordinal);

        internal Audits(EstateModel model, ChangeAuditScope scope)
        {
            var receipts = new List<RecordEnvelope>();
            foreach (RecordEnvelope record in model.OfType("operation"))
            {
                Statement statement = StatementOf(record);
                if (!statement.IsLanded && !statement.IsReceipt || !Within(model, scope, record) || !model.Counts(record)) continue;
                if (statement.IsReceipt)
                {
                    if (statement.Reading.Value is not null && SettledFactsAgree(record) && VisibilityPinMatches(model, record, statement.Scope)) receipts.Add(record);
                }
                else if (ChangeOperationRules.LastMergeDispatch(model, record) is not null) merges.Add(record.Id, record);
            }
            Merges = Ordered(merges.Values);
            landings = Merges.ToLookup(merge => Fact(merge, "mergeCommit")!, StringComparer.Ordinal);
            foreach (RecordEnvelope merge in Merges) found.TryAdd(FoundAt(merge), merge);
            groups = new(() => model.OfType("operation").Where(run => Fact(run, "operation") is { } id && merges.ContainsKey(id))
                .Select(run => (Run: run, Merge: merges[Fact(run, "operation")!])).Where(pair => QueueGroup(model, pair.Merge, pair.Run) is not null)
                .ToLookup(pair => QueueGroup(model, pair.Merge, pair.Run)!, StringComparer.Ordinal));
            // A revision of an ask, such as its answer, asks nothing new.
            asks = Ordered(model.OfType("ask").Where(ask => ask.Supersedes is null && ask.Subject is not null
                && EstateModel.BodyString(ask, "to") == model.RootOperator && model.Counts(ask))).ToLookup(ask => ask.Subject!);

            var unasked = new List<RecordEnvelope>();
            foreach (RecordEnvelope receipt in Ordered(receipts))
            {
                RecordEnvelope? settled = NeedsAsk(receipt) ? Ask(receipt) : receipt;
                if (settled is null) unasked.Add(receipt);
                else if (ProvenCoverage(model, this, scope, receipt))
                {
                    Reading reading = ReadingOf(receipt)!;
                    covering.Add(reading);
                    // Another clone's clock can place an ask before its audit.
                    if (GoalRules.Before(settled, receipt)) settled = receipt;
                    if (!ends.TryGetValue(reading.Head, out RecordEnvelope? since) || GoalRules.Before(settled, since)) ends[reading.Head] = settled;
                }
            }
            Unasked = unasked;
        }

        private static List<RecordEnvelope> Ordered(IEnumerable<RecordEnvelope> records) =>
            [.. records.OrderBy(record => record.At, StringComparer.Ordinal).ThenBy(record => record.Id, StringComparer.Ordinal)];

        /// <summary>The checked merges, oldest first.</summary>
        internal List<RecordEnvelope> Merges { get; }

        /// <summary>The audits that found something and have no ask of their own about it, oldest first.</summary>
        internal IReadOnlyList<RecordEnvelope> Unasked { get; }

        internal bool Lands(RecordEnvelope merge, RecordEnvelope before) => merges.ContainsKey(merge.Id) && GoalRules.Before(merge, before);

        /// <summary>Whether the checked merges before a receipt stand behind what it credits to them.</summary>
        internal bool Credits(RecordEnvelope receipt) => ValidFindings(receipt,
            commit => landings[commit].Where(merge => GoalRules.Before(merge, receipt)).Select(merge => Fact(merge, "head")),
            commit => groups.Value[commit].Any(group => GoalRules.Before(group.Run, receipt) && GoalRules.Before(group.Merge, receipt)));

        /// <summary>The receipt's own ask. It names all that the receipt found, in any order of words, or says that it leaves some of it to the receipt.</summary>
        internal RecordEnvelope? Ask(RecordEnvelope receipt) => asks[receipt.Reference].FirstOrDefault(ask => EstateModel.BodyString(ask, "question") is { } question
            && (question.Contains(LeavesOut, StringComparison.Ordinal) || question.Contains(EarlierLeavesOut, StringComparison.Ordinal)
                || Findings(receipt).All(finding => question.Contains(finding, StringComparison.Ordinal))));

        /// <summary>
        /// Where the next audit starts: on demand at the first checked merge, and for a merge up to a commit where the audits on record end, also
        /// when that is after the merge. An audit on demand never advances that. A discrepancy advances it only once the audit has its ask.
        /// </summary>
        internal string? Start(RecordEnvelope? merge, string? through)
        {
            if (Merges.Count == 0) return null;
            string start = FoundAt(Merges[0]);
            if (merge is null || through is null) return start;
            foreach (Reading reading in covering)
                // The merge's own audit to the same commit does not count.
                if (reading.Start == start && (reading.Merge != merge.Id || reading.Through != through)) start = reading.Head;
            return start;
        }

        /// <summary>
        /// Whether an audit could start there when it was made: where a checked merge found the branch, or where an earlier audit ended that
        /// had its ask. A later record can add such places and takes none away.
        /// </summary>
        internal bool MayStart(RecordEnvelope receipt, string? start, bool afterAudit) => start is not null
            && (found.TryGetValue(start, out RecordEnvelope? merge) && GoalRules.Before(merge, receipt)
                || afterAudit && ends.TryGetValue(start, out RecordEnvelope? since) && GoalRules.Before(since, receipt));

        // Where a checked merge found the branch.
        private static string FoundAt(RecordEnvelope merge) => Commit(Fact(merge, "targetHead")) ? Fact(merge, "targetHead")! : Fact(merge, "mergeCommit")!;
    }

    /// <summary>What a receipt says that its audit read. It says nothing about what is on record beside it.</summary>
    private sealed class Reading
    {
        private readonly IReadOnlyDictionary<string, string> facts;
        private readonly IReadOnlyDictionary<string, Addition> additions;
        private readonly HashSet<string> line = new(StringComparer.Ordinal);
        private readonly HashSet<string> credited = new(StringComparer.Ordinal);

        internal Reading(IReadOnlyDictionary<string, string> facts, IReadOnlyDictionary<string, Addition> additions)
        {
            this.facts = facts;
            this.additions = additions;
            line.Add(Start);
            foreach (string[] row in Rows("history-"))
            {
                line.Add(row[0]);
                if (row[2] == "checked") credited.Add(row[0]);
            }
            foreach (string[] row in Rows("addition-"))
                if (row[2] == "checked") credited.Add(row[0]);
        }

        internal string Start => facts["baseline"];
        internal string Head => facts["observedHead"];
        internal string? Through => Fact("through");
        internal string? Merge => Fact("operation");

        /// <summary>
        /// Whether checked merges on record stand behind each commit that it credits. One that it does not credit can have a merge that came
        /// on record later, from another clone. The ask about it stands then, and nothing is hidden.
        /// </summary>
        internal bool Credits(Func<string, IEnumerable<string?>> merges, Func<string, bool> isQueueGroup)
        {
            // Older receipts retain their exact attribution so their signed asks remain recoverable.
            if (line.Any(landing => credited.Contains(landing) && !merges(landing).Any() && !(Fact("historyVersion") is null && isQueueGroup(landing)))) return false;
            bool omitted = Fact("historyAttention") is not null || Fact("omittedAdditions") is not (null or "0");
            return additions.Keys.Where(credited.Contains).All(CoveredAdditions(merges, additions, Fact("historyVersion") == CurrentVersion, omitted ? line : null).Contains);
        }

        private string? Fact(string name) => facts.GetValueOrDefault(name);

        private IEnumerable<string[]> Rows(string prefix)
        {
            for (int index = 0; Fact(FormattableString.Invariant($"{prefix}{index}")) is { } row; index++) yield return row.Split(' ');
        }
    }
}
