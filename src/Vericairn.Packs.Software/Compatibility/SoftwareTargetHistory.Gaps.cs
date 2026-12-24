// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <remarks>This part holds the one rule for when a reading repeats a gap that an earlier ask already names.</remarks>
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

    private static readonly string[] GapFacts =
        ["complete", "attention", "historyAttention", "gap", "retentionGap", "omittedHistory", "omittedAdditions"];
    private static readonly string[] OutcomeFacts = [.. GapFacts, "unmatched"];

    // The host's total is for the person who reads a gap. It can be known at one look and unknown at the next while the gap stays the
    // same, so the comparison leaves it out.
    internal static string WithHostCount(string gap, int? count) => count is int total
        ? FormattableString.Invariant($"{gap} The host reported {total} commits for the comparison.")
        : $"{gap} The host's commit count is not known.";

    [GeneratedRegex(@" The host(?:'s commit count is not known| reported [0-9]+ commits for the comparison)\.")]
    private static partial Regex HostCount();

    private static string? WithoutHostCount(string? text) => text is null ? null : HostCount().Replace(text, "");

    private static HashSet<string> WithoutHostCount(IEnumerable<string> findings) =>
        findings.Select(finding => WithoutHostCount(finding)!).ToHashSet(StringComparer.Ordinal);

    private static bool SameFacts(string[] names, RecordEnvelope receipt, ChangeAuditRead read) => names.All(name =>
        name == "gap" ? WithoutHostCount(Fact(receipt, name)) == WithoutHostCount(read.Facts.GetValueOrDefault(name))
            : Fact(receipt, name) == read.Facts.GetValueOrDefault(name));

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

    internal override bool SameOutcome(RecordEnvelope receipt, ChangeAuditRead read) =>
        SameFacts(OutcomeFacts, receipt, read) && WithoutHostCount(Findings(receipt)).SetEquals(WithoutHostCount(read.Findings));

    /// <remarks>
    /// The latest receipts of the same start and endpoint must have the same gap, and the receipt returned names every finding of the
    /// reading: a reading that places fewer commits than an earlier one shows nothing new. A gap that later evidence closed is a new
    /// gap when it returns, whatever endpoint that evidence had.
    /// </remarks>
    internal override RecordEnvelope? StandingGap(EstateModel model, ChangeAuditScope scope, ChangeAuditRange range, ChangeAuditRead read,
        Func<RecordEnvelope, bool> valid)
    {
        if (read.Facts["complete"] == "true" || read.Facts["attention"] != "true") return null;
        string? endpoint = range.Through ?? read.Facts.GetValueOrDefault("observedHead");
        RecordEnvelope[] receipts = [.. model.Current("operation")
            .Where(receipt => IsReceipt(receipt) && Within(model, scope, receipt) && model.Counts(receipt))
            .OrderByDescending(receipt => receipt.AtTime).ThenByDescending(receipt => receipt.Id, StringComparer.Ordinal)];
        for (int index = 0; index < receipts.Length; index++)
        {
            RecordEnvelope receipt = receipts[index];
            if (Fact(receipt, "baseline") != range.Baseline || Endpoint(receipt) != endpoint || !valid(receipt)) continue;
            if (!SameGap(receipt, read)) return null;
            if (!WithoutHostCount(Findings(receipt)).IsSupersetOf(WithoutHostCount(read.Findings))) continue;
            return ClosedSince(model, range.Baseline, endpoint, read, receipts[..index], receipts[(index + 1)..]) ? null : receipt;
        }
        return null;
    }

    private static bool SameGap(RecordEnvelope receipt, ChangeAuditRead read) =>
        SameFacts(GapFacts, receipt, read)
        && VisibilityFinding(Findings(receipt)) == VisibilityFinding(read.Findings)
        && Drifts(Findings(receipt)).SequenceEqual(Drifts(read.Findings), StringComparer.Ordinal);

    // Whether the evidence recorded after a gap's receipt closed what the reading finds open again.
    private static bool ClosedSince(EstateModel model, string baseline, string? endpoint, ChangeAuditRead read,
        RecordEnvelope[] later, RecordEnvelope[] earlier)
    {
        RecordEnvelope[] since = [.. later.Where(receipt => Sound(model, receipt))];
        if (since.Length == 0) return false;
        // The host's settings belong to the whole target, so every later receipt that read them counts.
        if (since.Any(receipt => SettingsDiffer(receipt, read))) return true;
        if (read.Facts["historyComplete"] == "true") return false;
        // A gap without an endpoint says that nothing was read from its start. A later reading from there that reached a head closed it.
        if (endpoint is null && since.Any(receipt => Fact(receipt, "baseline") == baseline && Fact(receipt, "observedHead") is not null)) return true;

        // Commits that were read close a gap in the commits. Only a complete history closes a gap in the workflow observations.
        bool commitsOnly = read.Facts.ContainsKey("historyAttention");
        RecordEnvelope[] proofs = [.. since.Where(receipt => ReadHistory(receipt, commitsOnly))];
        if (proofs.Length == 0) return false;
        Dictionary<string, string> proven = FirstParents(proofs);
        var before = new Lazy<Dictionary<string, string>>(() =>
            FirstParents(earlier.Where(receipt => ReadHistory(receipt, commitsOnly) && Sound(model, receipt))));
        return endpoint is not null ? Covers(endpoint) : proofs.Select(receipt => Fact(receipt, "observedHead")).OfType<string>().Any(Covers);

        // The interval is closed when proven first-parent links join its end to its start, and either some of them had no proof before
        // the gap or all of them were proven again after it. The later evidence can be one receipt or several, with any endpoints.
        bool Covers(string end)
        {
            if (end == baseline) return proven.ContainsKey(end) || proofs.Any(receipt => Fact(receipt, "baseline") == end);
            bool first = false;
            bool again = true;
            var walked = new HashSet<string>(StringComparer.Ordinal);
            for (string cursor = end; cursor != baseline;)
            {
                if (!walked.Add(cursor)) return false;
                bool now = proven.TryGetValue(cursor, out string? parent);
                bool known = before.Value.TryGetValue(cursor, out string? earlierParent);
                if (!now && !known) return false;
                first |= !known;
                again &= now;
                cursor = parent ?? earlierParent!;
            }
            return first || again;
        }
    }

    private static bool SettingsDiffer(RecordEnvelope later, ChangeAuditRead read)
    {
        string? gap = Fact(later, "gap");
        if (gap == NoCapability) return false;
        string? unread = read.Facts.GetValueOrDefault("gap");
        bool visibilityRead = Fact(later, "hostVisibility") is not null;
        bool rulesRead = !Says(gap, RulesUnread);
        return visibilityRead && (!read.Facts.ContainsKey("hostVisibility")
                || VisibilityFinding(Findings(later)) != VisibilityFinding(read.Findings))
            || rulesRead && (Says(unread, RulesUnread)
                || !Drifts(Findings(later)).SequenceEqual(Drifts(read.Findings), StringComparer.Ordinal));
    }

    private static bool Says(string? gap, string sentence) => gap?.Contains(sentence, StringComparison.Ordinal) == true;

    private static string? VisibilityFinding(IEnumerable<string> findings) =>
        findings.FirstOrDefault(finding => finding.StartsWith(VisibilityStart, StringComparison.Ordinal));

    private static string[] Drifts(IEnumerable<string> findings)
    {
        var named = findings.ToHashSet(StringComparer.Ordinal);
        return [.. KnownDrifts.Where(named.Contains)];
    }

    // The receipt's own form and links, judged without the merges that were known when it was written.
    private static bool Sound(EstateModel model, RecordEnvelope receipt)
    {
        var scope = new ChangeAuditScope(Fact(receipt, "repository") ?? "", EstateModel.BodyString(receipt, "provider") ?? "",
            Fact(receipt, "destination") ?? "", Fact(receipt, "target") ?? "");
        return SettledFactsAgree(model, receipt, scope) && ValidFindings(model, true, scope, receipt, receipt.Body.GetProperty("target"));
    }

    private static bool ReadHistory(RecordEnvelope receipt, bool commitsOnly) => Fact(receipt, "historyComplete") == "true"
        || commitsOnly && Fact(receipt, "historyVersion") is not (null or "2" or "3") && Fact(receipt, "observedHead") is not null
            && Fact(receipt, "historyAttention") is null && Fact(receipt, "rewrite") == "false" && Fact(receipt, "retentionGap") is null;

    private static Dictionary<string, string> FirstParents(IEnumerable<RecordEnvelope> receipts)
    {
        var links = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (RecordEnvelope receipt in receipts)
            foreach (var fact in receipt.Body.GetProperty("target").EnumerateObject())
                if (fact.Name.StartsWith("history-", StringComparison.Ordinal) && fact.Value.GetString()?.Split(' ') is [var commit, var parent, ..])
                    links.TryAdd(commit, parent);
        return links;
    }
}
