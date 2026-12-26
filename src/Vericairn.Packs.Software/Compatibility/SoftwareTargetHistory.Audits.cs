// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <remarks>
/// This part works out what the audits of a target say together: which ask answers for which finding, by the rule in the part beside it, and
/// where the next audit starts. It goes once over the records in the order in which they were recorded. So which ask answers for what an
/// audit found rests on the records before that audit and on the asks about it, and a later audit does not change it.
/// </remarks>
internal sealed partial class SoftwareTargetHistory
{
    // A model is one read of the records, and it is judged by asking about the same target for each of its audits. Nothing is kept longer
    // than the model, or for other records that count or supersede than it has.
    private static readonly ConditionalWeakTable<EstateModel, ConcurrentDictionary<(IReadOnlyList<RecordEnvelope> Counting,
        IReadOnlyDictionary<string, string> Superseded, ChangeAuditScope Scope), Audits>> Known = new();

    private static Audits AuditsOf(EstateModel model, ChangeAuditScope scope) =>
        Known.GetOrCreateValue(model).GetOrAdd((model.CountingRecords, model.SupersededBy, scope), key => new(model, key.Scope));

    /// <summary>The checked merges, the audits and the asks of one target, as they are on record.</summary>
    private sealed class Audits
    {
        private readonly Dictionary<string, RecordEnvelope> merges = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RecordEnvelope> requests = new(StringComparer.Ordinal);
        private readonly ILookup<string, RecordEnvelope> landings;
        private readonly Lazy<ILookup<string, (RecordEnvelope Run, RecordEnvelope Merge)>> groups;

        private readonly List<Reading> readings = [];
        private readonly Dictionary<RecordReference, Reading> receipts = [];
        private readonly Dictionary<string, List<Ask>> naming = new(StringComparer.Ordinal);
        private readonly Dictionary<Reading, Dictionary<string, Ask>> answers = [];
        private readonly List<Reading> waiting = [];
        private readonly Dictionary<(Ask Ask, string Finding, string? Start, string? End), Trace> traces = [];

        // A commit never changes, so each audit helps to say which commit comes from which: the first parent of each commit, the oldest one
        // that is known below it with its distance from there, and the landings that brought it in on one line or another.
        private readonly Dictionary<string, string> parents = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Oldest, int Distance)> below = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> places = new(StringComparer.Ordinal);

        // The audits that a later one can start after, and since when. And where the checked merges found the branch.
        private readonly HashSet<Reading> covering = [];
        private readonly Dictionary<string, RecordEnvelope> ends = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RecordEnvelope> found = new(StringComparer.Ordinal);

        internal Audits(EstateModel model, ChangeAuditScope scope)
        {
            var records = new List<RecordEnvelope>();
            foreach (RecordEnvelope record in model.OfType("operation"))
            {
                Statement statement = StatementOf(record);
                if (!statement.IsLanded && !statement.IsReceipt || !Within(model, scope, record) || !model.Counts(record)) continue;
                if (statement.IsReceipt)
                {
                    if (statement.Reading.Value is not null && SettledFactsAgree(record) && VisibilityPinMatches(model, record, statement.Scope)) records.Add(record);
                }
                else if (ChangeOperationRules.LastMergeDispatch(model, record) is not null) merges.Add(record.Id, record);
            }
            foreach (RecordEnvelope merge in merges.Values) requests.Add(merge.Id, model.ById[model.Chain(merge)[0]]);
            Merges = Ordered(merges.Values);
            foreach (RecordEnvelope merge in Merges) found.TryAdd(FoundAt(merge), merge);
            landings = Merges.ToLookup(merge => Fact(merge, "mergeCommit")!, StringComparer.Ordinal);
            groups = new(() => model.OfType("operation").Where(run => Fact(run, "operation") is { } id && merges.ContainsKey(id))
                .Select(run => (Run: run, Merge: merges[Fact(run, "operation")!])).Where(pair => QueueGroup(model, pair.Merge, pair.Run) is not null)
                .ToLookup(pair => QueueGroup(model, pair.Merge, pair.Run)!, StringComparer.Ordinal));
            if (records.Count == 0) return;

            // A revision of an ask, such as its answer, asks nothing new.
            HashSet<RecordReference> subjects = [.. records.Select(record => record.Reference)];
            records.AddRange(model.OfType("ask").Where(ask => ask.Supersedes is null && ask.Subject is { } subject && subjects.Contains(subject)
                && EstateModel.BodyString(ask, "to") == model.RootOperator && model.Counts(ask)));
            var early = new List<RecordEnvelope>();
            foreach (RecordEnvelope record in Ordered(records))
            {
                if (record.Type != "ask") Take(ReadingOf(record)!, covers: ProvenCoverage(model, this, scope, record));
                else early.Add(record);
                // Another clone's clock can place an ask before its audit.
                foreach (RecordEnvelope ask in early.Where(ask => receipts.ContainsKey(ask.Subject!)).ToArray())
                {
                    Take(new Ask(ask, receipts[ask.Subject!], EstateModel.BodyString(ask, "question") ?? "", readings.Count));
                    early.Remove(ask);
                }
            }
        }

        private static List<RecordEnvelope> Ordered(IEnumerable<RecordEnvelope> records) =>
            [.. records.OrderBy(record => record.At, StringComparer.Ordinal).ThenBy(record => record.Id, StringComparer.Ordinal)];

        /// <summary>The checked merges, oldest first, and the audits with a finding that no ask answers for.</summary>
        internal List<RecordEnvelope> Merges { get; }
        internal IEnumerable<Reading> Unasked => waiting;

        internal bool Lands(RecordEnvelope merge, RecordEnvelope before) => merges.ContainsKey(merge.Id) && GoalRules.Before(merge, before);

        /// <summary>Whether the checked merges before a receipt stand behind what it credits to them.</summary>
        internal bool Credits(RecordEnvelope receipt) => ValidFindings(receipt,
            commit => landings[commit].Where(merge => GoalRules.Before(merge, receipt)).Select(merge => Fact(merge, "head")),
            commit => groups.Value[commit].Any(group => GoalRules.Before(group.Run, receipt) && GoalRules.Before(group.Merge, receipt)));

        // What an audit found is judged by the asks before it. Its own links help to say what the branch held.
        private void Take(Reading reading, bool covers)
        {
            Judge(reading);
            readings.Add(reading);
            receipts.Add(reading.Receipt!.Reference, reading);
            if (Open(reading).Any()) waiting.Add(reading);
            if (!covers) return;
            covering.Add(reading);
            if (IsNamed(reading)) ends.TryAdd(reading.Head!, reading.Receipt);
        }

        // An ask answers for its own audit, and for each earlier one that still waits for an ask about the same.
        private void Take(Ask ask)
        {
            foreach (string words in ask.Of.Findings.Keys.Where(ask.Names))
            {
                if (!naming.TryGetValue(words, out List<Ask>? asks)) naming.Add(words, asks = []);
                asks.Add(ask);
                if (ask.Of.NeedsAsk && (ask.Says(words) || !answers[ask.Of].ContainsKey(words))) answers[ask.Of][words] = ask;
            }
            foreach (Reading reading in waiting)
                foreach (string words in Open(reading).Where(words => ask.Names(words) && Contains(ask, reading.Findings[words], reading)).ToArray())
                    answers[reading][words] = ask;
            foreach (Reading reading in waiting.Append(ask.Of).Where(reading => covering.Contains(reading) && (reading == ask.Of || IsNamed(reading))))
                ends.TryAdd(reading.Head!, ask.Record);
            waiting.RemoveAll(reading => !Open(reading).Any());
        }

        // Whether some ask names each finding of an audit, whether or not it still answered for it then.
        private bool IsNamed(Reading reading) => !reading.NeedsAsk || reading.Findings.Keys.All(naming.ContainsKey);

        private IEnumerable<string> Open(Reading reading) => reading.NeedsAsk
            ? reading.Findings.Keys.Where(finding => !answers.TryGetValue(reading, out Dictionary<string, Ask>? given) || !given.ContainsKey(finding)) : [];

        private void Judge(Reading reading)
        {
            foreach ((string commit, string parent) in reading.Parents.Concat(reading.SideParents)) Link(commit, parent);
            foreach ((string commit, string landing) in reading.Places)
                if (places.TryGetValue(commit, out HashSet<string>? known)) known.Add(landing);
                else places.Add(commit, new(StringComparer.Ordinal) { landing });
            if (!reading.NeedsAsk) return;
            answers.Add(reading, new(StringComparer.Ordinal));
            foreach (Found finding in reading.Findings.Values)
                if (Answer(finding, reading) is { } ask) answers[reading].Add(finding.Text, ask);
        }

        internal ChangeAuditStanding Standing(RecordEnvelope receipt)
        {
            if ((receipts.GetValueOrDefault(receipt.Reference) ?? ReadingOf(receipt)) is not { } reading) return new([], []);
            IEnumerable<Ask> given = answers.TryGetValue(reading, out Dictionary<string, Ask>? asks) ? asks.Values.Distinct() : [];
            return new([.. given.OrderBy(ask => ask.Of == reading ? 0 : 1)
                .ThenByDescending(ask => ask.Record.At, StringComparer.Ordinal).ThenByDescending(ask => ask.Record.Id, StringComparer.Ordinal)
                .Select(ask => ask.Record)], [.. Open(reading)]);
        }

        internal RecordEnvelope? Repeated(Reading look)
        {
            Judge(look);
            if (Open(look).Any() || Ends(look)) return null;
            // The merge's own audit, or an audit of the same part that has a gap. Its ask has to be one that still answers.
            return readings.FindLast(earlier => Says(earlier, look)
                && (look.Merge is not null && earlier.Merge == look.Merge || earlier is { NeedsAsk: true, Complete: false } && earlier.Start == look.Start)
                && (Standing(earlier.Receipt!).Asks is not [var ask, ..] || look.Findings.Values.Any(finding => naming.GetValueOrDefault(finding.Text)
                    ?.Find(named => named.Record.Id == ask.Id) is { } named && StillAnswers(named, finding, look))))?.Receipt;
        }

        // Whether an earlier audit up to the same commit already says what the look says. It can have started before it.
        private bool Says(Reading earlier, Reading look) => earlier.End == look.End && earlier.Complete == look.Complete
            && look.Findings.Keys.All(earlier.Findings.ContainsKey) && Leads(look.Start, earlier.Start)
            && earlier.Findings.Values.All(finding => finding.Commit is not null || look.Findings.ContainsKey(finding.Text));

        // The ask that answers for a finding: the newest that has its words, or else the newest that leaves it to its audit.
        private Ask? Answer(Found finding, Reading look)
        {
            if (!naming.TryGetValue(finding.Text, out List<Ask>? asks)) return null;
            foreach (bool words in new[] { true, false })
                for (int index = asks.Count - 1; index >= 0; index--)
                {
                    if (asks[index].Says(finding.Text) != words) continue;
                    if (StillAnswers(asks[index], finding, look)) return asks[index];
                    // What is over since the newest ask is over since each earlier one too. Only parts of the history differ.
                    if (!finding.IsPart) break;
                }
            return null;
        }

        private bool StillAnswers(Ask ask, Found finding, Reading look) => Contains(ask, finding, look) && !IsOver(ask, finding, look);

        // An ask about a part of the history is about each smaller part of it too, as far as the audits show that it is one.
        private bool Contains(Ask ask, Found finding, Reading look) => finding.About == About.Missing ? ask.Of.End == look.End
            : !finding.IsPart || Leads(look.Start, ask.Of.Start) && Leads(ask.Of.End, look.End);

        // The audits since the ask that began to read after it.
        private IEnumerable<Reading> Since(Ask ask) => readings.Skip(ask.Next).Where(ask.IsBefore);

        private bool IsOver(Ask ask, Found finding, Reading look)
        {
            Trace trace = Follow(ask, finding, look);
            for (; trace.Next < readings.Count; trace.Next++)
                if (ask.IsBefore(readings[trace.Next]) && Ends(readings[trace.Next], ask, finding, look, trace)) return true;
            // The look can itself show that the branch has gone back from the end that it was rewritten to.
            return finding.About == About.Rewritten ? WasWithout(look, ask, finding, look, trace)
                : finding.IsUnread && look.End is not null && HaveRead(Since(ask), finding, look);
        }

        // Whether one audit since the ask shows by itself that what the look finds was over.
        private bool Ends(Reading seen, Ask ask, Found finding, Reading look, Trace trace) => finding.About switch
        {
            About.Visibility or About.Rules => seen.Refutes(finding),
            About.Commit or About.Workflow => seen.Refutes(finding) || WasWithout(seen, ask, finding, look, trace),
            About.Missing => seen.Head is not null && Leads(seen.Head, look.End),
            // A part without an end lacks nothing else, so any audit that passes its start and sees an end has read it.
            _ when look.End is null => seen.Head is not null && seen.Line.Contains(look.Start),
            About.Rewritten when seen.Head is not null && Leads(seen.Head, look.Start) && !Leads(look.End, look.Start) => true,
            About.Rewritten when seen.ReadCommits && seen.Start == look.Start && seen.Holds(look.End) && !seen.Findings.ContainsKey(finding.Text) => true,
            // It read all that the branch then had after the same start, whatever that was.
            About.Unread or About.UnreadWorkflow when seen.HasRead(finding) && seen.Head is not null && SawBranch(seen, ask.Record) && Leads(look.Start, seen.Start) => true,
            _ => WasWithout(seen, ask, finding, look, trace),
        };

        // Whether an audit shows that the branch was without a commit, or without the end of a part.
        private bool WasWithout(Reading seen, Ask ask, Found finding, Reading look, Trace trace)
        {
            // An ask about a rewrite is about the end that the branch was rewritten to, also for an older end of that line.
            string commit = finding.Commit ?? (finding.About == About.Rewritten ? ask.Of.End : look.End)!;
            bool? had = Had(seen, ask.Record, commit, trace.With, ask.Of, look);
            if (had == true && (trace.With is null || !Leads(trace.With, seen.Head))) trace.With = seen.Head;
            // An audit that could not read it either has the same gap, whatever left the branch.
            return had == false && (finding.About == About.UnreadWorkflow ? seen.ReadHistory : finding.About != About.Unread || seen.ReadCommits);
        }

        // Whether the branch had a commit when an audit saw it that was made after a record. Null when nothing on record shows it either way.
        private bool? Had(Reading seen, RecordEnvelope after, string commit, string? with, params Reading[] listing)
        {
            if (seen.Head is not { } end) return null;
            // The branch goes on from an end that had it, or from where it came in.
            if (with is not null && Leads(end, with) || seen.Places.ContainsKey(commit) || Places(commit).Any(place => Leads(end, place))) return true;
            // The end is older than the commit. For the audit of an old merge the commit can have come later.
            if (Places(commit).Any(place => Leads(place, end))) return SawBranch(seen, after) ? false : null;
            // The audit read every commit after its start. The commit is not one of them, and it is known that the start does not have it:
            // each line that is known to have it meets this one in a known commit, or the commit was new for the same start.
            return seen.ReadCommits && (Places(commit).All(place => Oldest(place).Oldest == Oldest(end).Oldest)
                || SawBranch(seen, after) && listing.Any(reading => reading.Places.ContainsKey(commit) && Leads(reading.Start, seen.Start))) ? false : null;
        }

        // An audit of a merge ends at the merge. That was the whole branch when the merge landed, so it says what the branch held after a
        // record only when the merge was requested after that record.
        private bool SawBranch(Reading seen, RecordEnvelope after) => seen.Through is null || seen.Merge is not null
            && requests.TryGetValue(seen.Merge, out RecordEnvelope? request) && GoalRules.Before(after, request);

        // Whether audits read an unread part together. No gap says which commits it lacks, so they have to read every landing of it.
        private bool HaveRead(IEnumerable<Reading> since, Found finding, Reading look)
        {
            Reading[] whole = [.. since.Where(seen => seen.HasRead(finding))];
            var read = new HashSet<string>(whole.SelectMany(seen => seen.Parents.Keys), StringComparer.Ordinal);
            for (string? landing = look.End; landing is not null; landing = parents.GetValueOrDefault(landing))
                if (landing == look.Start && landing != look.End || whole.Any(seen => seen.Holds(landing) && Leads(look.Start, seen.Start))) return true;
                else if (!read.Contains(landing)) return false;
            return false;
        }

        // Whether the look ends what an ask still answers for, or reads a part of it. A receipt has to say so.
        private bool Ends(Reading look) => naming.Values.SelectMany(asks => asks).Distinct().Any(ask => ask.Of.Findings.Values.Any(finding =>
        {
            if (!ask.Names(finding.Text)) return false;
            // What a later audit reads can still show that the branch was not without a commit. So its absence is recorded for each end of it.
            bool lasting = finding.IsUnread || finding.About is About.Missing or About.Visibility or About.Rules || look.Refutes(finding);
            if (IsOver(ask, finding, ask.Of) && lasting) return false;
            if (Ends(look, ask, finding, ask.Of, Follow(ask, finding, ask.Of)))
                return lasting || !Since(ask).Any(seen => seen.Head == look.Head && (SawBranch(seen, ask.Record) || !SawBranch(look, ask.Record)));
            if (!finding.IsUnread) return false;
            Reading[] since = [.. Since(ask)];
            if (ask.Of.End is null) return look.Head is not null && look.Line.Any(commit => !Leads(ask.Of.Start, commit)
                && !since.Any(seen => seen.Head is not null && seen.Line.Contains(commit)));
            return look.HasRead(finding) && (HaveRead(since.Append(look), finding, ask.Of) || look.Parents.Keys.Any(landing =>
                !Leads(ask.Of.Start, landing) && (landing == ask.Of.End || !Leads(landing, ask.Of.End))
                && !since.Any(seen => seen.HasRead(finding) && seen.Parents.ContainsKey(landing))));
        }));

        // How far the audits since an ask have been followed for one finding, and the last end of the branch that is known to have had it.
        // Each audit is looked at once, however many later ones find the same.
        private sealed class Trace(int next)
        {
            internal int Next { get; set; } = next;
            internal string? With { get; set; }
        }

        private Trace Follow(Ask ask, Found finding, Reading look)
        {
            var key = (ask, finding.Text, finding.IsPart ? look.Start : null, finding.IsPart ? look.End : null);
            if (!traces.TryGetValue(key, out Trace? trace)) traces.Add(key, trace = new(ask.Next) { With = ask.Of.Head });
            return trace;
        }

        // A commit has its own place too. Nothing that comes from it is without it, and nothing that it comes from has it.
        private IEnumerable<string> Places(string commit) => places.TryGetValue(commit, out HashSet<string>? known) ? known.Append(commit) : [commit];

        private void Link(string commit, string parent)
        {
            (string oldest, int distance) = Oldest(parent);
            // Links in a circle are no history, so the one that would close it is left out.
            if (oldest != commit && parents.TryAdd(commit, parent)) below.Add(commit, (oldest, distance + 1));
        }

        private (string Oldest, int Distance) Oldest(string commit)
        {
            int distance = 0;
            while (below.TryGetValue(commit, out var next)) (commit, distance) = (next.Oldest, distance + next.Distance);
            return (commit, distance);
        }

        // Whether first parents lead from a commit back to another one, as far as the audits show them.
        private bool Leads(string? from, string? to)
        {
            if (from == to) return true;
            if (from is null || to is null) return false;
            (string oldest, int distance) = Oldest(from);
            (string other, int shorter) = Oldest(to);
            if (oldest != other) return false;
            for (; distance > shorter; distance--) from = parents[from];
            return from == to;
        }

        /// <summary>An audit that the next one can start after, and the one that it started after itself.</summary>
        private sealed record Step(Reading Audit, Step? Before);

        /// <summary>
        /// Where the next audit starts: on demand at the first checked merge, and for a merge up to a commit where the audits before it end. An
        /// audit on demand never advances that. A discrepancy advances it only once asks answer for all that it found. When the branch was
        /// without the end of an audit since then, commits can have come back that nobody named again. So that audit covers nothing any more,
        /// and the next one starts at the last end that the branch held without a break.
        /// </summary>
        internal string? Start(RecordEnvelope? merge, string? through)
        {
            if (Merges.Count == 0) return null;
            Step? last = null;
            if (merge is not null)
                foreach (Reading reading in readings)
                {
                    while (last is { Audit: { Head: { } end, Receipt: { } receipt } } && BeganAfter(reading, receipt)
                        && Had(reading, receipt, end, null, last.Audit) == false) last = last.Before;
                    if (covering.Contains(reading) && reading.Start == (last?.Audit.Head ?? FoundAt(Merges[0])) && !Open(reading).Any() && !LeavesOut(reading))
                        last = new(reading, last);
                }
            return last?.Audit.Head ?? FoundAt(Merges[0]);

            // The merge's own audit to the same commit, or one that goes past that commit. A range that started at its end would not hold the
            // commit.
            bool LeavesOut(Reading reading) => reading.Merge == merge?.Id && reading.Through == through
                || reading.Head != through && reading.Parents.ContainsKey(through!);
        }

        /// <summary>
        /// Whether an audit could start there when it was made: where a checked merge found the branch, or where an earlier audit ended whose
        /// findings an ask named. A later record can add such places and takes none away.
        /// </summary>
        internal bool MayStart(RecordEnvelope receipt, string? start, bool afterAudit) => start is not null
            && (found.TryGetValue(start, out RecordEnvelope? merge) && GoalRules.Before(merge, receipt)
                || afterAudit && ends.TryGetValue(start, out RecordEnvelope? since) && GoalRules.Before(since, receipt));

        // Where a checked merge found the branch.
        private static string FoundAt(RecordEnvelope merge) => Commit(Fact(merge, "targetHead")) ? Fact(merge, "targetHead")! : Fact(merge, "mergeCommit")!;
    }
}
