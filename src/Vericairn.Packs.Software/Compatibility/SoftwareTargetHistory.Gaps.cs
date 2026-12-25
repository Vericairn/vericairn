// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <remarks>
/// This part holds the one rule for which ask answers for what an audit found.
///
/// A finding is about the target: a commit without a checked merge, a commit that changed the queue workflow, a part of the history that
/// was not read or no longer reaches its start, or a setting of the host. What it is about and the reason identify it. The receipt, the
/// look, the merge that was observed and the time do not.
///
/// An ask of the target that names a finding answers for it at every look, until an audit that began to read after the ask covers what the
/// finding is about and does not find it. Another commit, a part with other commits and another reason are other findings. An audit asks
/// about exactly the findings that no ask answers for.
/// </remarks>
internal sealed partial class SoftwareTargetHistory
{
    internal const string VisibilityUnread = "The host's visibility could not be read.";
    internal const string RulesUnread = "The required host rules could not be read.";
    private const string VisibilityStart = "The host reports ";
    private const string NoCapability = "The provider has no target history and visibility capability.";

    // Each unmet requirement has its own finding, so an ask names the one it is about. Earlier receipts did not say which.
    private const string UnnamedDrift = "The host target rules differ from the declaration on the merge route or required checked-push check.";
    private const string DriftStart = "The host target rules differ from the declaration: ";
    private const string QueueNotRequired = DriftStart + "the declaration requires a merge queue, and the host does not.";
    private const string QueueNotDeclared = DriftStart + "the declaration has no merge queue, and the host requires one.";
    private const string PushStatusOnQueue = DriftStart
        + "the host requires `vericairn/checked-push` in its merge queue, where no push reports it.";
    private const string QueueCheckNotRequired = DriftStart + "the host does not require the merge queue's check `vericairn-checked-push`.";
    private const string PushStatusNotRequired = DriftStart + "the host does not require `vericairn/checked-push`.";
    private static readonly string[] KnownDrifts =
        [UnnamedDrift, QueueNotRequired, QueueNotDeclared, PushStatusOnQueue, QueueCheckNotRequired, PushStatusNotRequired];

    // The host's total is for the person who reads a gap. It can be known at one look and unknown at the next while the gap stays the
    // same, so it is no part of a finding.
    internal static string WithHostCount(string gap, int? count) => count is int total
        ? FormattableString.Invariant($"{gap} The host reported {total} commits for the comparison.")
        : $"{gap} The host's commit count is not known.";

    [GeneratedRegex(@"^The host(?:'s commit count is not known| reported [0-9]+ commits for the comparison)\.$")]
    private static partial Regex HostCount();

    // A gap joins the sentences of several findings. A provider's own reason can end without a period.
    [GeneratedRegex(@"(?<=\.) | (?=The (?:host's visibility|required host rules) could not be read\.)")]
    private static partial Regex SentenceEnd();

    private static string[] Sentences(string? gap) => gap is null ? [] : SentenceEnd().Split(gap);

    /// <summary>The declared requirements of the host that its observed target rules do not meet, each as its own finding.</summary>
    internal static IReadOnlyList<string> RulesDrift(string? declaredQueue, bool queueRequired, bool pushStatusRequired, bool queueCheckRequired)
    {
        var unmet = new List<string>();
        if (declaredQueue == "required" && !queueRequired) unmet.Add(QueueNotRequired);
        if (declaredQueue == "none" && queueRequired) unmet.Add(QueueNotDeclared);
        if (queueRequired && pushStatusRequired) unmet.Add(PushStatusOnQueue);
        if (queueRequired && !queueCheckRequired) unmet.Add(QueueCheckNotRequired);
        if (!queueRequired && !pushStatusRequired) unmet.Add(PushStatusNotRequired);
        return unmet;
    }

    private static string? VisibilityFinding(IEnumerable<string> findings) =>
        findings.FirstOrDefault(finding => finding.StartsWith(VisibilityStart, StringComparison.Ordinal));

    private static string[] Drifts(IEnumerable<string> findings)
    {
        var named = findings.ToHashSet(StringComparer.Ordinal);
        return [.. KnownDrifts.Where(named.Contains)];
    }

    internal override ChangeAuditStanding Standing(EstateModel model, RecordEnvelope receipt)
    {
        Audits audits = AuditsOf(model, ScopeOf(receipt));
        return audits.Standing(audits.Reading(receipt) ?? new(receipt));
    }

    internal override bool Answers(EstateModel model, RecordEnvelope receipt, string ask) =>
        AuditsOf(model, ScopeOf(receipt)).Answers(ask, new(receipt));

    internal override IEnumerable<RecordEnvelope> Unasked(EstateModel model, ChangeAuditScope scope)
    {
        Audits audits = AuditsOf(model, scope);
        return audits.Readings.Where(reading => audits.Standing(reading).Open.Count > 0).Select(reading => reading.Receipt!);
    }

    internal override RecordEnvelope? Repeated(EstateModel model, ChangeAuditScope scope, ChangeAuditRange range, ChangeAuditRead read, string? merge)
    {
        var look = new Reading(range, read);
        var audits = new Audits(model, scope, look);
        if (audits.Standing(look).Open.Count > 0 || audits.Closes(look)) return null;
        // The merge's own audit, or an audit of the same part that has a gap. Its ask has to be one that still answers.
        return audits.Readings.LastOrDefault(earlier => audits.Says(earlier, look)
            && (merge is not null && earlier.Fact("operation") == merge || earlier is { NeedsAsk: true, Complete: false } && earlier.Start == look.Start)
            && (audits.Standing(earlier).Asks is not [var ask, ..] || audits.Answers(ask.Id, look)))?.Receipt;
    }

    // Judging a model asks about one target for each of its audits, so its audits are read once for the records that count in it.
    private static readonly ConditionalWeakTable<EstateModel, ConcurrentDictionary<(IReadOnlyList<RecordEnvelope> Counting, ChangeAuditScope Scope), Audits>>
        Known = new();

    private static Audits AuditsOf(EstateModel model, ChangeAuditScope scope) =>
        Known.GetOrCreateValue(model).GetOrAdd((model.CountingRecords, scope), key => new(model, key.Scope));

    private static ChangeAuditScope ScopeOf(RecordEnvelope receipt) => new(Fact(receipt, "repository") ?? "",
        EstateModel.BodyString(receipt, "provider") ?? "", Fact(receipt, "destination") ?? "", Fact(receipt, "target") ?? "");

    // The receipt's own form and links, judged without the merges that were known when it was written.
    private static bool Sound(EstateModel model, RecordEnvelope receipt) => ScopeOf(receipt) is var scope
        && SettledFactsAgree(model, receipt, scope) && ValidFindings(model, true, scope, receipt, receipt.Body.GetProperty("target"));

    // An unread part lacks commits, or only what the queue workflow held at them.
    private enum About { Commit, Workflow, UnreadCommits, UnreadHistory, Visibility, Rules }

    /// <summary>A finding: the reason in the words of its receipt, what it is about, and for a commit the landing that brought it in.</summary>
    private sealed record Found(string Text, About About, string? Landing = null)
    {
        internal bool IsPart => About is About.UnreadCommits or About.UnreadHistory;
    }

    /// <summary>What one audit read and found, also before it has a receipt.</summary>
    private sealed class Reading
    {
        private readonly Dictionary<string, string> facts;

        internal Reading(RecordEnvelope receipt) : this(receipt.Body.GetProperty("target").EnumerateObject()
            .Where(fact => fact.Value.ValueKind == JsonValueKind.String).ToDictionary(fact => fact.Name, fact => fact.Value.GetString()!, StringComparer.Ordinal),
            SoftwareTargetHistory.Findings(receipt), null)
        {
            Receipt = receipt;
            Began = receipt.Body.TryGetProperty("observed", out JsonElement observed) ? Text(observed, "at") : null;
        }

        internal Reading(ChangeAuditRange range, ChangeAuditRead read) : this(new(read.Facts, StringComparer.Ordinal) { ["baseline"] = range.Baseline },
            read.Findings, range.Through) { }

        private Reading(Dictionary<string, string> facts, IReadOnlyList<string> findings, string? through)
        {
            this.facts = facts;
            Start = facts["baseline"];
            Head = Fact("observedHead");
            End = through ?? Fact("through") ?? Head;
            SeesTip = Head is not null && (through ?? Fact("through")) is null;
            Line.Add(Start);
            foreach (string[] row in Rows("history-"))
            {
                Line.Add(row[0]);
                if (row[1] != "-") Parents[row[0]] = row[1];
                if (row[2] == "unmatched") Add(Unmatched(row[0]), About.Commit, row[0]);
                if (row[3] == "changed") Add(Workflow(row[0]), About.Workflow, row[0]);
            }
            foreach (string[] row in Rows("addition-"))
                if (row[2] == "unmatched") Add(Unmatched(row[0]), About.Commit, row[1]);
            About unread = Fact("historyAttention") is null ? About.UnreadHistory : About.UnreadCommits;
            foreach (string sentence in Sentences(Fact("gap")).Where(sentence => !HostCount().IsMatch(sentence)))
                Add(sentence, sentence switch { VisibilityUnread => About.Visibility, RulesUnread => About.Rules, _ => unread });
            if (Fact("retentionGap") is { } omitted) Add(omitted, unread);
            if (Fact("notEstablished") is { } count) Add(NotEstablished(int.Parse(count, CultureInfo.InvariantCulture)), unread);
            if (VisibilityFinding(findings) is { } visibility) Add(visibility, About.Visibility);
            foreach (string drift in Drifts(findings)) Add(drift, About.Rules);

            void Add(string text, About about, string? landing = null) => Findings.TryAdd(text, new(text, about, landing));
        }

        internal RecordEnvelope? Receipt { get; }
        internal string? Began { get; }
        internal string Start { get; }
        internal string? Head { get; }
        internal string? End { get; }
        internal bool SeesTip { get; }
        internal bool Complete => Fact("complete") == "true";
        internal bool NeedsAsk => Fact("attention") == "true";

        /// <summary>The start with each landing that was placed after it, and the first parent of each landing.</summary>
        internal HashSet<string> Line { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, string> Parents { get; } = new(StringComparer.Ordinal);

        /// <summary>The findings by their words.</summary>
        internal Dictionary<string, Found> Findings { get; } = new(StringComparer.Ordinal);

        internal string? Fact(string name) => facts.GetValueOrDefault(name);

        /// <summary>Whether this audit read that kind of thing over all of its own part, and does not have the finding.</summary>
        internal bool Clears(Found finding) => !Findings.ContainsKey(finding.Text) && finding.About switch
        {
            About.Visibility => Fact("hostVisibility") is not null,
            About.Rules => !Findings.ContainsKey(RulesUnread) && !Findings.ContainsKey(NoCapability),
            About.Commit or About.UnreadCommits => Fact("historyComplete") == "true"
                || Fact("historyVersion") is not (null or "2" or "3") && Head is not null && Fact("historyAttention") is null
                    && Fact("rewrite") == "false" && Fact("retentionGap") is null,
            _ => Fact("historyComplete") == "true",
        };

        private IEnumerable<string[]> Rows(string prefix)
        {
            for (int index = 0; Fact(FormattableString.Invariant($"{prefix}{index}")) is { } row; index++) yield return row.Split(' ');
        }
    }

    /// <summary>The audits of one target and their asks as they are on record, and the rule that joins the two.</summary>
    private sealed class Audits
    {
        // An ask of the target with the audit that it is about.
        private sealed record Question(Reading Of, RecordEnvelope Ask, string Text)
        {
            internal bool Says(string words) => Text.Contains(words, StringComparison.Ordinal);
            internal bool SaysMore => Says(LeavesOut) || Says(EarlierLeavesOut);
        }

        private readonly Question[] questions;
        private readonly Dictionary<RecordReference, Reading> receipts;
        private readonly Dictionary<string, string> parents = new(StringComparer.Ordinal);

        internal Audits(EstateModel model, ChangeAuditScope scope, Reading? look = null)
        {
            RecordEnvelope[] Recorded(string type, Func<RecordEnvelope, bool> wanted) => [.. model.OfType(type)
                .Where(record => wanted(record) && model.Counts(record))
                .OrderBy(record => record.At, StringComparer.Ordinal).ThenBy(record => record.Id, StringComparer.Ordinal)];
            Readings = [.. Recorded("operation", record => Shipped.IsReceipt(record) && Within(model, scope, record) && Sound(model, record))
                .Select(record => new Reading(record))];
            receipts = Readings.ToDictionary(reading => reading.Receipt!.Reference);
            questions = [.. Recorded("ask", ask => ask.Supersedes is null && ask.Subject is { } subject && receipts.ContainsKey(subject)
                && EstateModel.BodyString(ask, "to") == model.RootOperator)
                .Select(ask => new Question(receipts[ask.Subject!], ask, EstateModel.BodyString(ask, "question") ?? "")).Reverse()];
            // The first parent of a commit never changes, so every audit helps to place a part of the history.
            foreach (Reading reading in look is null ? Readings : [.. Readings, look])
                foreach ((string commit, string parent) in reading.Parents) parents.TryAdd(commit, parent);
        }

        /// <summary>The audits that are on record, oldest first.</summary>
        internal IReadOnlyList<Reading> Readings { get; }

        internal Reading? Reading(RecordEnvelope receipt) => receipts.GetValueOrDefault(receipt.Reference);

        /// <summary>The asks that answer for a reading, or those of them that were recorded before a given record.</summary>
        internal ChangeAuditStanding Standing(Reading look, RecordEnvelope? before = null)
        {
            var answering = new HashSet<Question>();
            var open = new List<string>();
            Question[] ordered = [.. questions.Where(question => before is null || GoalRules.Before(question.Ask, before))
                .OrderBy(question => question.Of.Receipt!.Id == look.Receipt?.Id ? 0 : 1)];
            if (look.NeedsAsk)
                foreach (Found finding in look.Findings.Values)
                {
                    // An ask that has the finding's own words goes before one that only says that its pinned audit names more than it does.
                    Question? answer = ordered.FirstOrDefault(question => question.Says(finding.Text) && Answers(question, finding, look))
                        ?? ordered.FirstOrDefault(question => question.SaysMore && Answers(question, finding, look));
                    if (answer is null) open.Add(finding.Text);
                    else answering.Add(answer);
                }
            return new([.. ordered.Where(answering.Contains).Select(question => question.Ask)], open);
        }

        /// <summary>Whether this ask answers for something that the reading found.</summary>
        internal bool Answers(string ask, Reading look) => questions.Any(question => question.Ask.Id == ask
            && look.Findings.Values.Any(finding => (question.Says(finding.Text) || question.SaysMore) && Answers(question, finding, look)));

        // The rule. An ask that was recorded after the audit answers for it as well.
        private bool Answers(Question question, Found finding, Reading look) => Names(question, finding, look)
            && (look.Receipt is { } receipt && GoalRules.Before(receipt, question.Ask) || !Closed(finding, look, Since(question, look)));

        // An ask is about what its audit found. An ask about a part of the history is about each smaller part of it too.
        private bool Names(Question question, Found finding, Reading look) => question.Of.Findings.ContainsKey(finding.Text)
            && (!finding.IsPart || Leads(look.Start, question.Of.Start) && Leads(question.Of.End, look.End));

        // The audits up to this one that began to read after the ask was recorded. Audits are recorded in the order of their reads, and the
        // time of the read tells an audit apart that arrived later from another clone.
        private Reading[] Since(Question question, Reading look) => [.. Readings.Where(reading => GoalRules.Before(question.Ask, reading.Receipt!)
            && (look.Receipt is null || GoalRules.Before(reading.Receipt!, look.Receipt))
            && (reading.Began is null || string.CompareOrdinal(reading.Began, question.Ask.At) >= 0))];

        // Whether later audits read all that the finding is about and did not find it. No gap says which commits it lacks, so a part of the
        // history closes only when they read every landing of it, one of them or several together.
        private bool Closed(Found finding, Reading of, IEnumerable<Reading> since)
        {
            HashSet<string> read = [.. since.SelectMany(reading => Reads(reading, finding, of))];
            if (!finding.IsPart) return read.Count > 0;
            if (of.End is null || of.End == of.Start) return read.Contains(of.Start);
            for (string? landing = of.End; landing != of.Start;)
                if (!read.Remove(landing) || !parents.TryGetValue(landing, out landing)) return false;
            return true;
        }

        // What an audit reads again of what a finding is about: the landings of a part, or the one commit or setting.
        private IEnumerable<string> Reads(Reading reading, Found finding, Reading of)
        {
            // A part without an end lacks nothing else, so any audit that passes its start and sees an end reads it.
            if (finding.IsPart && of.End is null) return reading.Head is null ? [] : reading.Line;
            if (!reading.Clears(finding)) return [];
            if (finding.IsPart) return of.End == of.Start ? reading.Line : reading.Parents.Keys;
            // The place of a commit is after the landing before it. An audit reads the place when it goes on from there or sees the tip.
            bool passed = finding.Landing is not { } landing || (parents.TryGetValue(landing, out string? before)
                ? reading.Line.Contains(before) && (reading.SeesTip || reading.End != before) : reading.SeesTip && reading.Line.Contains(of.Start));
            return passed ? [finding.Text] : [];
        }

        /// <summary>Whether the look reads again something that an ask answers for and does not find it. A receipt has to say so.</summary>
        internal bool Closes(Reading look) => questions.Any(question =>
        {
            Reading of = question.Of;
            Reading[] since = Since(question, look);
            return of.Findings.Values.Any(finding => !Closed(finding, of, since)
                && Reads(look, finding, of).Except(since.SelectMany(reading => Reads(reading, finding, of)), StringComparer.Ordinal)
                    .Any(read => !finding.IsPart || read == (of.End ?? of.Start) || !Leads(of.Start, read) && !Leads(read, of.End)));
        });

        /// <summary>Whether an earlier audit up to the same commit already says what the look says. It can have started before it.</summary>
        internal bool Says(Reading earlier, Reading look) => earlier.End == look.End && earlier.Complete == look.Complete
            && look.Findings.Keys.All(earlier.Findings.ContainsKey) && Leads(look.Start, earlier.Start)
            && earlier.Findings.Values.All(finding => finding.Landing is not null || look.Findings.ContainsKey(finding.Text));

        // Whether first parents lead from a commit back to another one, as far as the audits show them.
        private bool Leads(string? from, string? to)
        {
            var walked = new HashSet<string>(StringComparer.Ordinal);
            while (from != to)
                if (from is null || to is null || !walked.Add(from) || !parents.TryGetValue(from, out from)) return false;
            return true;
        }
    }
}
