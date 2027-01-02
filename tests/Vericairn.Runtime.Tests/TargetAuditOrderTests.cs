// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using static Vericairn.Runtime.Tests.ChangesFlowTests;
using static Vericairn.Runtime.Tests.TargetAuditGapTests;

namespace Vericairn.Runtime.Tests;

/// <summary>What an audit asks depends on what was recorded before it: which step stopped, which route came next, and what was read in between.</summary>
public sealed class TargetAuditOrderTests
{
    private static readonly string DirectPush = new('d', 40);
    private static readonly string OutsideMerge = new('e', 40);
    private static readonly string LaterMerge = new('f', 40);
    // The target's first-parent line, oldest first.
    private static readonly string[] Line = [Basis, Head, DirectPush, OutsideMerge, LaterMerge];
    private const string Unread = "An older parent could not be read.";

    [Theory]
    [InlineData("rewritten")]
    [InlineData("history unread")]
    [InlineData("workflow unread")]
    [InlineData("visibility")]
    [InlineData("visibility unread")]
    [InlineData("rule")]
    [InlineData("workflow changed")]
    [InlineData("nothing else")]
    [InlineData("rewritten|visibility")]
    [InlineData("rewritten|rule")]
    [InlineData("rewritten|workflow changed")]
    [InlineData("history unread|rule")]
    [InlineData("history unread|visibility unread")]
    [InlineData("workflow unread|visibility")]
    [InlineData("visibility|rule")]
    [InlineData("rule|workflow changed")]
    public void TheQuestionSaysWhatIsWrongThenTheCountsThenTheCommits(string kinds)
    {
        string[] found = kinds.Split('|');
        int changes = found.Contains("workflow changed") ? 2 : 0;
        string reading = found.FirstOrDefault(kind => kind is "rewritten" or "history unread" or "workflow unread") ?? "whole";
        foreach (int count in new[] { 5, 45, 60, 100, 300 })
        {
            using var host = new Host(queue: true, custody: false);
            if (found.Contains("rule")) host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
            if (found.Contains("visibility")) host.Provider.TargetAuditVisibility = "public";
            if (found.Contains("visibility unread")) host.Provider.TargetAuditVisibility = null;
            int next = 1;
            string[] commits = Commits();
            ChangeResponse audit = host.Fixture.Service.ChangesAudit(host.Request(Head));
            string text = host.Question(audit.Ask);
            Assert.InRange(text.Length, 1, 4000);
            int first = text.IndexOf("Target commit `", StringComparison.Ordinal);
            Assert.All(found.Select(Sentence).Where(sentence => sentence.Length > 0), sentence =>
                Assert.InRange(text.IndexOf(sentence, StringComparison.Ordinal), 0, first));
            // Everything that is not named is counted.
            int named = commits.Count(commit => text.Contains($"`{commit}` has no recorded checked merge.", StringComparison.Ordinal));
            int workflows = commits.Count(commit => text.Contains($"`{commit}` changed the checked-push queue workflow.", StringComparison.Ordinal));
            string left = string.Join(" and ", new[]
            {
                named < count ? $"{count - named} unmatched commits" : null, workflows < changes ? $"{changes - workflows} queue workflow changes" : null,
            }.OfType<string>());
            if (count == 5) Assert.Equal((5, changes), (named, workflows));
            else Assert.InRange(named, 30, count - 1);
            Assert.EndsWith(left.Length == 0 ? "." : $" The question leaves out {left}. The pinned observation names them all.", text, StringComparison.Ordinal);
            Assert.Equal(left.Length == 0, !text.Contains("leaves out", StringComparison.Ordinal));

            // An ask that was written in the earlier order names all that its receipt found.
            _ = Commits();
            host.Interrupt(IsAsk);
            ChangeResponse unasked = host.Fixture.Service.ChangesAudit(host.Request(Head));
            Assert.Null(unasked.Ask);
            host.Interrupt(null);
            AssertEarlierAskIsRecognized(host.Fixture, host.Record(unasked.Observation));
            host.Valid();

            string[] Commits()
            {
                string[] commits = [.. Enumerable.Range(next, count).Select(number => number.ToString("x40", CultureInfo.InvariantCulture))];
                next += count;
                host.Provider.TargetHistory = (_, _) => Reading(reading, commits[^1], commits, count, changes);
                return commits;
            }
        }
    }

    [Fact]
    public void EachUnmetHostRequirementHasItsOwnQuestionBesideALongListOfCommits()
    {
        using var host = new Host(queue: true, custody: false);
        string[] commits = [.. Enumerable.Range(1, 100).Select(number => number.ToString("x40", CultureInfo.InvariantCulture))];
        host.Provider.TargetHistory = (_, _) => Reading("history unread", commits[^1], commits, commits.Length);
        List<string> questions = [];
        foreach (bool queue in new[] { false, true })
        {
            host.Provider.CheckedPushRules = Rules(queue ? "tests" : CheckedPushStatus.Context, queue);
            ChangeResponse audit = host.Fixture.Service.ChangesAudit(host.Request(Head));
            questions.Add(EstateModel.BodyString(host.Record(audit.Ask), "question")!);
            Assert.Contains(queue ? "the host does not require the merge queue's check" : "the declaration requires a merge queue, and the host does not",
                questions[^1], StringComparison.Ordinal);
        }
        Assert.NotEqual(questions[0], questions[1]);
        Assert.Equal(2, host.Asks().Length);
        host.Valid();
    }

    // What the target's reading says for one cause. It places the newest of the given commits.
    private static TargetHistoryObservation Reading(string cause, string end, string[] commits, int placed, int workflowChanges = 0) => new(end,
        [.. commits.Select((commit, index) => new TargetHistoryCommit(commit, index >= commits.Length - workflowChanges, index == 0 ? cause == "rewritten" ? null : Head : commits[index - 1]))
            .TakeLast(placed)],
        Complete: cause == "whole", Reason: cause == "whole" ? null : Sentence(cause), BaselineMissing: cause == "rewritten")
    {
        CommitHistoryRead = !cause.StartsWith("history unread", StringComparison.Ordinal),
    };

    private static string Sentence(string kind) => kind switch
    {
        "rewritten" => "The target may have been rewritten.",
        "history unread, later part" => "A later parent could not be read.",
        "workflow unread" => "The queue workflow could not be read at every pinned target commit.",
        "visibility" => "The host reports public visibility.",
        "visibility unread" => "The host's visibility could not be read.",
        "rule" => "the declaration requires a merge queue, and the host does not.",
        "workflow changed" or "nothing else" => "",
        _ => Unread,
    };

    /// <summary>Writes the lost ask of a receipt in the earlier order. The receipt then has its ask, and an observation writes no other.</summary>
    internal static void AssertEarlierAskIsRecognized(Fixture fixture, RecordEnvelope receipt)
    {
        string by = fixture.Estate.OperatorId;
        WriteOutcome written = fixture.Service.NewRecord(new("ask", by, JsonSerializer.SerializeToElement(new
        {
            to = by, state = "open", question = EarlierQuestion(receipt),
            recommendation = "Review the pinned target-history observation and reconcile the target branch and host settings.",
            consequence = "The target audit findings remain unresolved.",
        }), $"operation:{receipt.Id}:{receipt.ComputedHash}"));
        Assert.True(written.Ok, written.Problem?.Message);
        int before = fixture.Service.Session.Load().Current("ask").Count();
        Assert.Equal(written.Written, fixture.Service.ChangesObserve(new(receipt.Id, by)).Ask);
        Assert.Equal(before, fixture.Service.Session.Load().Current("ask").Count());
    }

    // The order before this revision: the omitted evidence, the credit that was not established, the gap of an unread history, then the
    // commits, and everything else until the 4,000 characters are full.
    private static string EarlierQuestion(RecordEnvelope receipt)
    {
        JsonElement target = receipt.Body.GetProperty("target");
        string? Fact(string name) => target.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        int unmatched = int.Parse(Fact("unmatched")!, CultureInfo.InvariantCulture);
        string question = "How should the target audit findings be resolved?";
        List<string> rest = [.. receipt.Body.GetProperty("evidence").EnumerateArray().Where(item => !item.TryGetProperty("location", out _))
            .Select(item => item.GetProperty("summary").GetString()!)];
        foreach (string first in new[]
        {
            Fact("retentionGap"),
            Fact("notEstablished") is null ? null : rest.Single(finding => finding.StartsWith("Checked merge credit was not established", StringComparison.Ordinal)),
            Fact("historyAttention") == "true" ? Fact("gap") : null,
        }.OfType<string>())
        {
            question += " " + first;
            rest.Remove(first);
        }
        int included = 0;
        while (included < rest.Count && question.Length + 1 + rest[included].Length + Omission(included + 1).Length <= 4000)
            question += " " + rest[included++];
        return question + Omission(included);

        string Omission(int shown) => unmatched > shown ? $" The question leaves out {unmatched - shown} unmatched commits. The pinned observation names "
                + (Fact("retentionGap") is null ? "them all." : "the retained commits.")
            : shown < rest.Count ? " The pinned observation shows the remaining findings." : "";
    }

    [Theory]
    [InlineData("the host timed out")]
    [InlineData("Page 2 of 3 is missing. It holds the oldest commits.")]
    public void AProvidersOwnReasonIsInEachQuestionWhateverStandsBesideIt(string reason)
    {
        using var host = new Host(queue: true, custody: false) { Reason = reason, Tip = OutsideMerge };
        host.Unreadable.Add((Head, OutsideMerge));
        var asks = new List<RecordWritten?>();
        foreach (bool read in new[] { true, false, true, false })
        {
            host.Provider.TargetAuditVisibility = read ? "private" : null;
            host.Provider.CheckedPushRules = read ? Rules(CheckedPushStatus.QueueCheck, queue: true) : new(false, [], false);
            asks.Add(host.Fixture.Service.ChangesAudit(host.Request(Head)).Ask);
        }

        Assert.All(asks, ask => Assert.Contains(reason, host.Question(ask), StringComparison.Ordinal));
        foreach (string setting in new[] { "The host's visibility could not be read.", "The required host rules could not be read." })
            Assert.Equal([false, true, false, true], asks.Select(ask => host.Question(ask).Contains(setting, StringComparison.Ordinal)));
        Assert.Equal(4, host.Asks().Length);
        host.Valid();
    }

    [Fact]
    public void ADifferentUnmetHostRequirementRaisesItsOwnAskDuringAnOpenGap()
    {
        using var host = new Host(queue: true);
        host.Tip = OutsideMerge;
        host.Unreadable.Add((Head, OutsideMerge));
        host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
        ChangeResponse route = host.Audit(Head, 4);
        AssertGap(host.Fixture, route.Observation, route.Ask, "requires a merge queue, and the host does not");

        host.Provider.CheckedPushRules = Rules("tests", queue: true);
        ChangeResponse check = host.Audit(Head, 4);
        AssertGap(host.Fixture, check.Observation, check.Ask, CheckedPushStatus.QueueCheck);
        Assert.NotEqual(route.Ask, check.Ask);
        Assert.DoesNotContain("requires a merge queue, and the host does not", EstateModel.BodyString(host.Record(check.Ask), "question"), StringComparison.Ordinal);

        host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
        ChangeResponse returned = host.Audit(Head, 4);
        AssertGap(host.Fixture, returned.Observation, returned.Ask, "requires a merge queue, and the host does not");
        Assert.NotEqual(route.Ask, returned.Ask);
        host.Valid();
    }

    [Theory]
    [InlineData("required", false, true, false, "requires a merge queue, and the host does not")]
    [InlineData("none", true, false, true, "has no merge queue, and the host requires one")]
    [InlineData("required", true, true, true, "where no push reports it")]
    [InlineData("required", true, false, false, "the merge queue's check `vericairn-checked-push`")]
    [InlineData("none", false, false, false, "the host does not require `vericairn/checked-push`.")]
    [InlineData("required", false, false, false, "requires a merge queue, and the host does not|the host does not require `vericairn/checked-push`.")]
    [InlineData("required", true, false, true, "")]
    [InlineData("none", false, true, false, "")]
    public void EachUnmetHostRequirementIsNamed(string declared, bool queue, bool pushStatus, bool queueCheck, string named)
    {
        IReadOnlyList<string> unmet = SoftwareTargetHistory.RulesDrift(declared, queue, pushStatus, queueCheck);
        string[] expected = named.Split('|', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected.Length, unmet.Count);
        Assert.All(expected.Zip(unmet), pair => Assert.Contains(pair.First, pair.Second, StringComparison.Ordinal));
        Assert.Equal(unmet.Count, unmet.Distinct(StringComparer.Ordinal).Count());
        Assert.All(unmet, finding => Assert.StartsWith("The host target rules differ from the declaration", finding, StringComparison.Ordinal));
        Assert.Equal(("vericairn/checked-push", "vericairn-checked-push"), (CheckedPushStatus.Context, CheckedPushStatus.QueueCheck));
    }

    [Theory]
    [InlineData("the earlier wording", true)]
    [InlineData("no finding", false)]
    [InlineData("a finding without the fact", false)]
    [InlineData("the earlier wording and a named requirement", false)]
    public void AReceiptKeepsItsHostFindingInTheKnownForm(string form, bool accepted)
    {
        const string earlier = "The host target rules differ from the declaration on the merge route or required checked-push check.";
        using var host = new Host(queue: true, custody: false);
        host.Tip = OutsideMerge;
        host.Provider.CheckedPushRules = Rules("tests", queue: true);
        RecordEnvelope? settled = null;
        host.Fixture.Service.BeforeValidatingRecords = records =>
        {
            settled = records.Select(record => record.Envelope).FirstOrDefault(IsAuditReceipt);
            if (settled is not null) throw new IOException("Interrupted audit receipt.");
        };
        host.Fixture.Service.ChangesAudit(host.Request(Head));
        host.Fixture.Service.BeforeValidatingRecords = null;
        RecordEnvelope expected = Assert.IsType<RecordEnvelope>(settled);
        JsonObject body = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonArray evidence = body["evidence"]!.AsArray();
        JsonNode finding = Assert.Single(evidence, item => item!["summary"]!.GetValue<string>().StartsWith("The host target rules", StringComparison.Ordinal))!;
        switch (form)
        {
            case "the earlier wording": finding["summary"] = earlier; break;
            case "no finding": evidence.Remove(finding); break;
            case "a finding without the fact": body["target"]!["rulesDrift"] = "false"; break;
            case "the earlier wording and a named requirement":
                evidence.Insert(evidence.IndexOf(finding), new JsonObject { ["summary"] = earlier });
                break;
        }

        WriteOutcome written = host.Fixture.Service.NewRecord(new("operation", host.By, JsonSerializer.SerializeToElement(body),
            $"product:{expected.Subject!.Id}:{expected.Subject.Hash}", expected.Supersedes));

        Assert.Equal(accepted, written.Ok);
        if (accepted) Assert.Contains(earlier, EstateModel.BodyString(host.Record(host.Fixture.Service.ChangesObserve(new(written.Written!.Id, host.By)).Ask), "question"), StringComparison.Ordinal);
        else Assert.Contains(written.Problem!.Findings, problem => problem.Code == "operation.target-history");
        host.Valid();
    }

    [Fact]
    public void AMergeRecoversTheLostAskOfAnOnDemandAuditBeforeItsOwnAudit()
    {
        using var host = new Host();
        host.Tip = OutsideMerge;
        host.Unreadable.Add((Head, OutsideMerge));
        host.Interrupt(IsAuditReceipt);
        ChangeResponse merge = host.Merge("1", OutsideMerge, 12);
        Assert.Null(merge.Audit);

        host.Interrupt(IsAsk);
        ChangeResponse onDemand = host.Audit(Head, 4);
        Assert.Null(onDemand.Ask);
        ChangeResponse pending = host.Observe(merge, 4);
        // While that ask cannot be recorded, the merge has no audit of its own yet.
        Assert.Null(pending.Audit);
        Assert.Null(pending.AuditAsk);
        Assert.Contains("The ask is pending", pending.Message, StringComparison.Ordinal);

        host.Interrupt(null);
        host.Reason = "The oldest page could not be read.";
        ChangeResponse changed = host.Observe(merge, 8);

        AssertGap(host.Fixture, changed.Audit, changed.AuditAsk, host.Reason);
        Assert.NotEqual(onDemand.Observation, changed.Audit);
        RecordEnvelope[] asks = host.Asks();
        Assert.Equal(2, asks.Length);
        RecordEnvelope recovered = Assert.Single(asks, ask => ask.Subject!.Id == onDemand.Observation!.Id);
        Assert.Contains(Unread, EstateModel.BodyString(recovered, "question"), StringComparison.Ordinal);
        Assert.True(string.CompareOrdinal(recovered.Id, changed.AuditAsk!.Id) < 0);
        host.Valid();
    }

    [Fact]
    public void AnOnDemandAuditRecoversTheLostAskOfAMergeBeforeItsOwnFindings()
    {
        using var host = new Host();
        host.Unreadable.Add((Head, OutsideMerge));
        host.Interrupt(IsAsk);
        ChangeResponse merge = host.Merge("1", OutsideMerge);
        Assert.NotNull(merge.Audit);
        Assert.Null(merge.AuditAsk);

        // While the lost ask cannot be recorded, no newer finding takes its place.
        host.Tip = OutsideMerge;
        host.Reason = "The oldest page could not be read.";
        ChangeResponse held = host.Audit(Head, 1);
        Assert.Equal(merge.Audit, held.Observation);
        Assert.Null(held.Ask);
        Assert.Single(AuditReceipts(host.Fixture));

        host.Interrupt(null);
        ChangeResponse changed = host.Audit(Head, 5);
        AssertGap(host.Fixture, changed.Observation, changed.Ask, host.Reason);
        Assert.Equal(new[] { merge.Audit!.Id, changed.Observation!.Id }, host.Asks().Select(ask => ask.Subject!.Id));
        host.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALaterMergeRecoversTheLostAskOfAnEarlierOneAndContinuesFromIt(bool stillInterrupted)
    {
        using var host = new Host();
        host.Interrupt(IsAsk);
        ChangeResponse first = host.Merge("1", OutsideMerge);
        Assert.Equal("true", host.Fact(first.Audit, "complete"));
        Assert.Null(first.AuditAsk);
        if (!stillInterrupted) host.Interrupt(null);

        // The first merge's discrepancy lets coverage advance once its ask exists.
        ChangeResponse second = host.Merge("2", LaterMerge, stillInterrupted ? 10 : 13);
        if (stillInterrupted)
        {
            Assert.Null(second.Audit);
            Assert.Contains(first.Audit!.Id, second.Message, StringComparison.Ordinal);
            Assert.Contains($"The target audit is pending. Run changes observe --operation {second.Operation!.Id}", second.Message, StringComparison.Ordinal);
            Assert.Single(AuditReceipts(host.Fixture));
            host.Interrupt(null);
            second = host.Observe(second, 7);
        }

        RecordEnvelope ask = Assert.Single(host.Asks());
        Assert.Equal(first.Audit!.Id, ask.Subject!.Id);
        Assert.Equal(OutsideMerge, host.Fact(second.Audit, "baseline"));
        Assert.Equal("true", host.Fact(second.Audit, "complete"));
        Assert.Null(second.AuditAsk);
        host.Valid();
    }

    [Fact]
    public void AnUnsetReadStatusNeverLetsALaterAuditStartAfterItsInterval()
    {
        using var host = new Host();
        Func<string, string?, TargetHistoryObservation> stated = host.Provider.TargetHistory;
        host.Provider.TargetHistory = (baseline, through) => stated(baseline, through) with { CommitHistoryRead = null };
        ChangeResponse first = host.Merge("1", OutsideMerge);
        RecordEnvelope ask = AssertGap(host.Fixture, first.Audit, first.AuditAsk, "The target commit history could not be read completely.");
        // The commits that could be verified are kept, and the unmatched one is still named.
        Assert.Equal(("2", "1", "1"), (host.Fact(first.Audit, "commits"), host.Fact(first.Audit, "matched"), host.Fact(first.Audit, "unmatched")));
        Assert.Contains(DirectPush, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        Assert.NotEqual(first.AuditAsk, host.Observe(first, 7).AuditAsk);

        host.Provider.TargetHistory = stated;
        ChangeResponse second = host.Merge("2", LaterMerge);
        Assert.Equal(Head, host.Fact(second.Audit, "baseline"));
        Assert.Equal("true", host.Fact(second.Audit, "complete"));

        // Nothing new on the branch is an interval too.
        host.Provider.TargetHistory = (baseline, _) => new(baseline, []);
        ChangeResponse empty = host.Audit(LaterMerge, 4);
        AssertGap(host.Fixture, empty.Observation, empty.Ask, "The target commit history could not be read completely.");
        host.Valid();
    }

    private static CheckedPushRulesObservation Rules(string check, bool queue) => new(true, [check], queue);

    private static bool IsAsk(RecordEnvelope record) => record.Type == "ask";

    /// <summary>A checked merge fixture on one line of commits whose readings a test can make unreadable.</summary>
    private sealed class Host : IDisposable
    {
        private readonly RecordingCustody? custody;

        internal Host(bool queue = false, bool custody = true)
        {
            Provider = new();
            Fixture = new(provider: Provider);
            if (queue)
            {
                JsonObject declaration = Fixture.Entry("code");
                declaration["mergeQueue"] = "required";
                declaration["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
                declaration["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
                Product = Fixture.Declare(Fixture.Product, declaration);
                // The declaration moved the estate's clock to now, and the device must be admitted before its first signature.
                Fixture.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-10));
            }
            else
            {
                Product = Fixture.Product;
                Fixture.SeedPull();
            }
            Provider.CheckedPushRules = Rules(CheckedPushStatus.QueueCheck, queue: true);
            Provider.TargetHistory = Read;
            if (custody) this.custody = UsePresence(Fixture, Fixture.Estate.AdmitFileSigner().DeviceId);
        }

        internal TargetAuditTests.AuditProvider Provider { get; }
        internal Fixture Fixture { get; }
        internal string Product { get; }
        internal string By => Fixture.Estate.OperatorId;
        /// <summary>The branch's tip, or null while the host does not answer for it.</summary>
        internal string? Tip { get; set; }
        internal string Reason { get; set; } = Unread;
        internal HashSet<(string Start, string End)> Unreadable { get; } = [];

        private TargetHistoryObservation Read(string baseline, string? through)
        {
            string? end = through ?? Tip;
            if (end is null) return new(null, [], Complete: false, Reason: Reason) { CommitHistoryRead = false };
            if (Unreadable.Contains((baseline, end))) return new(end, [new(end, false)], Complete: false, Reason: Reason) { CommitHistoryRead = false };
            int start = Array.IndexOf(Line, baseline);
            int last = Array.IndexOf(Line, end);
            if (last < start) return new(null, [], Complete: false, Reason: "The selected landing was not found.") { CommitHistoryRead = false };
            return new(end, [.. Enumerable.Range(start + 1, last - start).Select(index => new TargetHistoryCommit(Line[index], false, Line[index - 1]))])
                { CommitHistoryRead = true };
        }

        internal ChangesAuditRequest Request(string from) => new(Product, By) { From = from };

        internal ChangeResponse Audit(string from, int signatures) => Signed(signatures, () => Fixture.Service.ChangesAudit(Request(from)));

        internal ChangeResponse Merge(string number, string landing, int? signatures = null)
        {
            Provider.Memory.MergeCommit = landing;
            Provider.Memory.SetTarget("Example/widget", new("main", landing, Checks(landing)));
            Provider.Memory.Set("Example/widget", new(number, "work/change", "main", Head, "open", null, Checks(Head)));
            ChangeResponse merged = Signed(signatures, () => Fixture.Service.ChangesMerge(Fixture.Merge with { PullRequest = number }));
            Assert.True(merged.Ok, merged.Message);
            return merged;
        }

        internal ChangeResponse Observe(ChangeResponse merge, int? signatures) =>
            Signed(signatures, () => Fixture.Service.ChangesObserve(new(merge.Operation!.Id, By)));

        // With a count, the announced and the requested signatures must both be exactly that many.
        private ChangeResponse Signed(int? signatures, Func<ChangeResponse> action) =>
            signatures is int count ? WithPresence(Fixture, custody!, count, action) : action();

        internal void Interrupt(Func<RecordEnvelope, bool>? write) => Fixture.Service.BeforeValidatingRecords = write is null ? null : records =>
        {
            if (records.Any(record => write(record.Envelope))) throw new IOException("Interrupted write.");
        };

        internal RecordEnvelope Record(RecordWritten? written) => Fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(written).Id];
        internal string Question(RecordWritten? ask) => EstateModel.BodyString(Record(ask), "question")!;
        internal string? Fact(RecordWritten? written, string name) =>
            Record(written).Body.GetProperty("target").TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        internal RecordEnvelope[] Asks() => [.. Fixture.Service.Session.Load().Current("ask").OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        internal void Valid()
        {
            Assert.Equal(0, Fixture.Service.Validate().Errors);
            TargetAuditStarts.Compare(Fixture.Service.Session.Load(), Assert.True);
        }
        public void Dispose() => Fixture.Dispose();
    }
}
