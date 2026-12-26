// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <remarks>
/// This part holds the one rule for which ask answers for what an audit found.
///
/// A finding is about the target: a commit without a checked merge, a commit that changed the queue workflow, a part of the history that
/// was not read, a branch that no longer reaches its start, a merge that is not on the branch, or a setting of the host. What it is about
/// and the reason identify it. The receipt, the look and the time do not.
///
/// An ask of the target that names a finding answers for it at every look, until an audit that began to read after the ask shows that it
/// is over. Another commit, a part with other commits and another reason are other findings. An audit asks about exactly the findings that
/// no ask answers for.
///
/// What is over is judged by what the branch held when an audit saw it:
///
/// - A commit is over when an audit finds a checked merge for it, or no change of the queue workflow in it. It is also over when an audit
///   shows that the branch was without it: the branch ended at an older commit, or the audit read every commit after its start, this one is
///   not among them, and the record says that the start does not have it. Where the record cannot say it, the ask stands.
/// - A part of the history is over when audits have read all of it, or all that the branch then had after the same start. It is also over
///   when an audit that read what the part lacks shows that the branch was without its end.
/// - A rewrite is over when the branch reaches the start again, or was without the rewritten end.
/// - A missing merge is over when an audit sees it on the branch.
/// - A setting is over when an audit reads it otherwise.
///
/// An audit on demand sees the whole branch. An audit of a merge sees the branch as it was when the merge landed. For an ask that is newer
/// than the merge's request it shows only that the merge is on the branch.
/// </remarks>
internal sealed partial class SoftwareTargetHistory
{
    internal const string VisibilityUnread = "The host's visibility could not be read.";
    internal const string RulesUnread = "The required host rules could not be read.";
    private const string VisibilityStart = "The host reports ";
    private const string NoCapability = "The provider has no target history and visibility capability.";
    internal const string AbsentBaseline = "The audit baseline is absent from the target's first-parent history.";
    internal const string MissingLanding = "The selected landing was not found between the live target head and the audit baseline.";
    private const string LostStart = "The first-parent path no longer reaches the recorded baseline.";
    private const string MayBeRewritten = "The target may have been rewritten.";
    internal const string Rewrite = LostStart + " " + MayBeRewritten;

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

    internal override ChangeAuditStanding Standing(EstateModel model, RecordEnvelope receipt) =>
        AuditsOf(model, ScopeOf(receipt)).Standing(receipt);

    internal override IEnumerable<RecordEnvelope> Unasked(EstateModel model, ChangeAuditScope scope) =>
        AuditsOf(model, scope).Unasked.Select(reading => reading.Receipt!);

    internal override RecordEnvelope? Repeated(EstateModel model, ChangeAuditScope scope, ChangeAuditRange range, ChangeAuditRead read, string? merge) =>
        // The look joins what is on record here, so this record of the target is its own.
        new Audits(model, scope).Repeated(new Reading(range, read, merge));

    // An unread part lacks commits, or only what the queue workflow held at them.
    private enum About { Commit, Workflow, Unread, UnreadWorkflow, Rewritten, Missing, Visibility, Rules }

    /// <summary>A finding: the reason in the words of its receipt, and what it is about.</summary>
    private sealed record Found(string Text, About About, string? Commit = null)
    {
        internal bool IsUnread => About is About.Unread or About.UnreadWorkflow;
        internal bool IsPart => IsUnread || About is About.Rewritten or About.Missing;
    }

    /// <summary>What one audit read and found, also before it has a receipt. It says nothing about what is on record beside it.</summary>
    private sealed class Reading
    {
        private readonly IReadOnlyDictionary<string, string> facts;
        private readonly IReadOnlyDictionary<string, Addition> additions = new Dictionary<string, Addition>();
        private readonly HashSet<string> credited = new(StringComparer.Ordinal);

        internal Reading(RecordEnvelope receipt, IReadOnlyDictionary<string, string> facts, IReadOnlyList<string> findings,
            IReadOnlyDictionary<string, Addition> additions) : this(facts, findings)
        {
            Receipt = receipt;
            Began = receipt.Body.TryGetProperty("observed", out JsonElement observed) ? Text(observed, "at") : null;
            this.additions = additions;
        }

        internal Reading(ChangeAuditRange range, ChangeAuditRead read, string? merge) : this(WithRange(range, read, merge), read.Findings) { }

        private Reading(IReadOnlyDictionary<string, string> facts, IReadOnlyList<string> findings)
        {
            this.facts = facts;
            Start = facts["baseline"];
            Head = Fact("observedHead");
            Line.Add(Start);
            foreach (string[] row in Rows("history-"))
            {
                Place(row[0], row[0], row[2]);
                Line.Add(row[0]);
                if (row[1] != "-") Parents[row[0]] = row[1];
                if (row[3] == "changed") Add(Workflow(row[0]), About.Workflow, row[0]);
            }
            foreach (string[] row in Rows("addition-"))
            {
                Place(row[0], row[1], row[2]);
                if (row.Length > 3 && Commit(row[3])) SideParents[row[0]] = row[3];
            }

            bool lacksCommits = Fact("historyAttention") is not null;
            About part = lacksCommits ? About.Unread : Fact("rewrite") == "true" ? About.Rewritten : About.UnreadWorkflow;
            foreach (string sentence in Sentences(Fact("gap")).Where(sentence => !HostCount().IsMatch(sentence)))
                Add(sentence, sentence switch
                {
                    VisibilityUnread => About.Visibility,
                    RulesUnread => About.Rules,
                    LostStart or MayBeRewritten or AbsentBaseline => About.Rewritten,
                    MissingLanding => About.Missing,
                    _ => part,
                });
            if (Fact("retentionGap") is { } omitted) Add(omitted, About.Unread);
            if (Fact("notEstablished") is { } count) Add(NotEstablished(int.Parse(count, CultureInfo.InvariantCulture)), About.Unread);
            if (VisibilityFinding(findings) is { } visibility) Add(visibility, About.Visibility);
            foreach (string drift in Drifts(findings)) Add(drift, About.Rules);

            void Place(string commit, string landing, string credit)
            {
                Places[commit] = landing;
                if (credit == "checked") credited.Add(commit);
                else if (credit == "unmatched") Add(Unmatched(commit), About.Commit, commit);
            }
            void Add(string text, About about, string? commit = null) => Findings.TryAdd(text, new(text, about, commit));
        }

        private static Dictionary<string, string> WithRange(ChangeAuditRange range, ChangeAuditRead read, string? merge)
        {
            var facts = new Dictionary<string, string>(read.Facts, StringComparer.Ordinal) { ["baseline"] = range.Baseline };
            if (range.Through is not null) facts["through"] = range.Through;
            if (merge is not null) facts["operation"] = merge;
            return facts;
        }

        internal RecordEnvelope? Receipt { get; }
        internal string? Began { get; }
        internal string Start { get; }
        internal string? Head { get; }
        internal string? Through => Fact("through");
        internal string? End => Through ?? Head;
        internal string? Merge => Fact("operation");
        internal bool Complete => Fact("complete") == "true";
        internal bool NeedsAsk => Fact("attention") == "true";

        /// <summary>Whether it read every commit that its end has and its start does not, and also the queue workflow at each landing.</summary>
        internal bool ReadCommits => ReadHistory || Fact("historyVersion") is not (null or "2" or "3") && Head is not null
            && Fact("historyAttention") is null && Fact("retentionGap") is null;
        internal bool ReadHistory => Fact("historyComplete") == "true";

        /// <summary>Whether it read what an unread part lacks over all of its own range, back to its start.</summary>
        internal bool HasRead(Found part) => (part.About == About.UnreadWorkflow ? ReadHistory : ReadCommits && Fact("rewrite") == "false")
            && !Findings.ContainsKey(part.Text);

        /// <summary>The start with each landing that was placed after it, the first parent of each landing, and the landing of each commit.</summary>
        internal HashSet<string> Line { get; } = new(StringComparer.Ordinal);
        internal bool Holds(string landing) => landing == Head || Line.Contains(landing);
        internal Dictionary<string, string> Parents { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, string> Places { get; } = new(StringComparer.Ordinal);

        /// <summary>The first parent of each side commit whose receipt shows it.</summary>
        internal Dictionary<string, string> SideParents { get; } = new(StringComparer.Ordinal);

        /// <summary>The findings by their words.</summary>
        internal Dictionary<string, Found> Findings { get; } = new(StringComparer.Ordinal);

        internal string? Fact(string name) => facts.GetValueOrDefault(name);

        /// <summary>Whether this audit read what the finding is about and found it otherwise: a setting, or a commit that it placed.</summary>
        internal bool Refutes(Found finding) => !Findings.ContainsKey(finding.Text) && finding.About switch
        {
            About.Visibility => Fact("hostVisibility") is not null,
            About.Rules => !Findings.ContainsKey(RulesUnread) && !Findings.ContainsKey(NoCapability),
            About.Commit => credited.Contains(finding.Commit!),
            // Only a landing shows what it changed. A side commit keeps its change.
            About.Workflow => ReadHistory && Parents.ContainsKey(finding.Commit!),
            _ => false,
        };

        /// <summary>
        /// Whether checked merges on record stand behind each commit that it credits. One that it does not credit can have a merge that came
        /// on record later, from another clone. The ask about it stands then, and nothing is hidden.
        /// </summary>
        internal bool Credits(Func<string, IEnumerable<string?>> merges, Func<string, bool> isQueueGroup)
        {
            // Older receipts retain their exact attribution so their signed asks remain recoverable.
            if (Line.Any(landing => credited.Contains(landing) && !merges(landing).Any() && !(Fact("historyVersion") is null && isQueueGroup(landing)))) return false;
            bool omitted = Fact("historyAttention") is not null || Fact("omittedAdditions") is not (null or "0");
            return additions.Keys.Where(credited.Contains).All(CoveredAdditions(merges, additions, Fact("historyVersion") == CurrentVersion, omitted ? Line : null).Contains);
        }

        private IEnumerable<string[]> Rows(string prefix)
        {
            for (int index = 0; Fact(FormattableString.Invariant($"{prefix}{index}")) is { } row; index++) yield return row.Split(' ');
        }
    }

    private static bool BeganAfter(Reading reading, RecordEnvelope record) =>
        reading.Began is null || string.CompareOrdinal(reading.Began, record.At) >= 0;

    /// <summary>An ask of the target, the audit that it is about, and how many audits were on record before it.</summary>
    private sealed class Ask(RecordEnvelope record, Reading of, string text, int next)
    {
        internal RecordEnvelope Record => record;
        internal Reading Of => of;
        internal int Next => next;
        internal bool Says(string words) => text.Contains(words, StringComparison.Ordinal);

        /// <summary>Whether it is about this finding of its audit: in the finding's words, or because it leaves findings to its audit.</summary>
        internal bool Names(string words) => of.Findings.ContainsKey(words) && (Says(words) || Says(LeavesOut) || Says(EarlierLeavesOut));

        /// <summary>
        /// Whether the audit began to read after this ask. Audits are recorded in the order of their reads, and the time of the read tells
        /// an audit apart that arrived later from another clone.
        /// </summary>
        internal bool IsBefore(Reading reading) => BeganAfter(reading, record);
    }
}
