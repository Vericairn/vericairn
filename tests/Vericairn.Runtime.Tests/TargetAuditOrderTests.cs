// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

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
    [InlineData("a checked merge that lands later", true)]
    [InlineData("an audit from the same start to a later tip", true)]
    [InlineData("an audit from an earlier start to a later tip", true)]
    [InlineData("two audits that meet inside the interval", true)]
    [InlineData("an audit whose queue workflow could not be read", true)]
    [InlineData("an audit of a part of the interval", false)]
    [InlineData("an audit with a gap at a later tip", false)]
    [InlineData("nothing", false)]
    public void AGapAsksAgainOnlyWhenLaterEvidenceClosedItsInterval(string evidence, bool closes)
    {
        using var host = new Host();
        host.Unreadable.Add((Head, OutsideMerge));
        host.Tip = OutsideMerge;
        ChangeResponse first = host.Audit(Head, 4);
        RecordEnvelope firstAsk = AssertGap(host.Fixture, first.Observation, first.Ask, Unread);

        host.Tip = LaterMerge;
        switch (evidence)
        {
            case "a checked merge that lands later":
                ChangeResponse merge = host.Merge("1", LaterMerge);
                RecordEnvelope named = host.Record(merge.AuditAsk);
                Assert.Contains(OutsideMerge, EstateModel.BodyString(named, "question"), StringComparison.Ordinal);
                Assert.Equal("true", host.Fact(merge.Audit, "complete"));
                break;
            case "an audit from the same start to a later tip":
                Assert.True(host.Audit(Head, 4).Ok);
                break;
            case "an audit from an earlier start to a later tip":
                Assert.True(host.Audit(Basis, 4).Ok);
                break;
            case "two audits that meet inside the interval":
                host.Tip = DirectPush;
                Assert.True(host.Audit(Head, 4).Ok);
                host.Tip = LaterMerge;
                Assert.True(host.Audit(DirectPush, 4).Ok);
                break;
            case "an audit whose queue workflow could not be read":
                host.WorkflowUnread = true;
                Assert.False(host.Audit(Head, 4).Ok);
                host.WorkflowUnread = false;
                break;
            case "an audit of a part of the interval":
                Assert.True(host.Audit(DirectPush, 4).Ok);
                break;
            case "an audit with a gap at a later tip":
                host.Unreadable.Add((Head, LaterMerge));
                ChangeResponse other = host.Audit(Head, 4);
                Assert.NotEqual(first.Ask, other.Ask);
                break;
        }

        host.Tip = OutsideMerge;
        ChangeResponse returned = host.Audit(Head, closes ? 4 : 0);
        if (closes)
        {
            RecordEnvelope secondAsk = AssertGap(host.Fixture, returned.Observation, returned.Ask, Unread);
            Assert.NotEqual(firstAsk.Id, secondAsk.Id);
            Assert.Equal(EstateModel.BodyString(firstAsk, "question"), EstateModel.BodyString(secondAsk, "question"));
        }
        else
        {
            Assert.Equal(first.Observation, returned.Observation);
            Assert.Equal(first.Ask, returned.Ask);
        }
        ChangeResponse repeated = host.Audit(Head, 0);
        Assert.Equal(returned.Observation, repeated.Observation);
        Assert.Equal(returned.Ask, repeated.Ask);
        host.Valid();
    }

    [Fact]
    public void OnlyTheEvidenceThatAGapLackedClosesIt()
    {
        using var host = new Host();
        host.Tip = DirectPush;
        Assert.True(host.Audit(Head, 4).Ok);
        host.Unreadable.Add((Head, OutsideMerge));
        host.Tip = OutsideMerge;
        ChangeResponse first = host.Audit(Head, 4);

        // The start of the interval was read before the gap. The rest of it is read now.
        Assert.True(host.Audit(DirectPush, 4).Ok);
        ChangeResponse second = host.Audit(Head, 4);
        Assert.NotEqual(first.Ask, second.Ask);

        // Everything was proven before this gap, so reading a part of it again shows nothing about the rest.
        Assert.True(host.Audit(DirectPush, 4).Ok);
        ChangeResponse third = host.Audit(Head, 0);
        Assert.Equal(second.Observation, third.Observation);
        Assert.Equal(second.Ask, third.Ask);
        host.Valid();
    }

    [Fact]
    public void AGapWithoutAnEndpointAsksAgainAfterAReadingFromItsStartReachedOne()
    {
        using var host = new Host();
        host.Tip = null;
        ChangeResponse first = host.Audit(Head, 4);
        AssertGap(host.Fixture, first.Observation, first.Ask, Unread);
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        host.Tip = OutsideMerge;
        Assert.True(host.Audit(DirectPush, 4).Ok);
        host.Tip = null;
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        host.Tip = OutsideMerge;
        host.Unreadable.Add((Head, OutsideMerge));
        ChangeResponse known = host.Audit(Head, 4);
        host.Tip = null;
        ChangeResponse second = host.Audit(Head, 4);
        Assert.Equal(3, new[] { first.Ask, known.Ask, second.Ask }.Distinct().Count());

        host.Tip = OutsideMerge;
        Assert.Equal(known.Ask, host.Audit(Head, 0).Ask);
        host.Unreadable.Clear();
        Assert.True(host.Audit(Head, 4).Ok);
        host.Tip = null;
        ChangeResponse third = host.Audit(Head, 4);
        Assert.NotEqual(second.Ask, third.Ask);
        host.Valid();
    }

    [Fact]
    public void AGapOfAMergeThatAnOnDemandAuditClosedAsksAgainAtTheNextLook()
    {
        using var host = new Host();
        host.Unreadable.Add((Head, OutsideMerge));
        ChangeResponse merge = host.Merge("1", OutsideMerge);
        AssertGap(host.Fixture, merge.Audit, merge.AuditAsk, Unread);
        Assert.Equal(merge.AuditAsk, host.Observe(merge, 3).AuditAsk);

        host.Tip = LaterMerge;
        Assert.True(host.Audit(Head, 4).Ok);

        ChangeResponse returned = host.Observe(merge, 7);
        AssertGap(host.Fixture, returned.Audit, returned.AuditAsk, Unread);
        Assert.NotEqual(merge.AuditAsk, returned.AuditAsk);
        Assert.Equal(returned.AuditAsk, host.Observe(merge, 3).AuditAsk);
        host.Valid();
    }

    [Theory]
    [InlineData("visibility")]
    [InlineData("unread visibility")]
    [InlineData("rules")]
    [InlineData("unread rules")]
    public void AHostFindingThatClearedAtAnotherEndpointAsksAgainWhenItReturns(string finding)
    {
        using var host = new Host(queue: true);
        host.Unreadable.Add((Head, DirectPush));
        host.Unreadable.Add((Head, OutsideMerge));
        void Set(bool clear)
        {
            host.Provider.TargetAuditVisibility = clear ? "private" : finding switch { "visibility" => "public", "unread visibility" => null, _ => "private" };
            host.Provider.CheckedPushRules = clear ? Rules(CheckedPushStatus.QueueCheck, queue: true) : finding switch
            {
                "rules" => Rules("tests", queue: true),
                "unread rules" => new(false, [], false),
                _ => Rules(CheckedPushStatus.QueueCheck, queue: true),
            };
        }

        Set(clear: false);
        host.Tip = DirectPush;
        ChangeResponse first = host.Audit(Head, 4);
        host.Tip = OutsideMerge;
        ChangeResponse elsewhere = host.Audit(Head, 4);
        host.Tip = DirectPush;
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        host.Tip = OutsideMerge;
        Set(clear: true);
        ChangeResponse cleared = host.Audit(Head, 4);
        Assert.NotEqual(elsewhere.Ask, cleared.Ask);

        Set(clear: false);
        host.Tip = DirectPush;
        ChangeResponse returned = host.Audit(Head, 4);
        Assert.NotEqual(first.Ask, returned.Ask);
        Assert.Equal(EstateModel.BodyString(host.Record(first.Ask), "question"), EstateModel.BodyString(host.Record(returned.Ask), "question"));
        Assert.Equal(returned.Ask, host.Audit(Head, 0).Ask);
        host.Valid();
    }

    [Fact]
    public void AReadingThatPlacesFewerCommitsRepeatsTheAskThatNamesThem()
    {
        using var host = new Host();
        string[] placed = [];
        host.Tip = LaterMerge;
        host.Provider.TargetHistory = (_, _) => new(LaterMerge,
            [.. placed.Select((commit, index) => new TargetHistoryCommit(commit, false, index == 0 ? null : placed[index - 1]))],
            Complete: false, Reason: Unread) { CommitHistoryRead = false };
        ChangeResponse Place(int signatures, params string[] commits)
        {
            placed = commits;
            return host.Audit(Head, signatures);
        }

        ChangeResponse first = Place(4, OutsideMerge, LaterMerge);
        Assert.Equal(first.Ask, Place(0, LaterMerge).Ask);
        Assert.Equal(first.Ask, Place(0).Ask);
        ChangeResponse more = Place(4, DirectPush, OutsideMerge, LaterMerge);
        Assert.NotEqual(first.Ask, more.Ask);
        Assert.Contains(DirectPush, EstateModel.BodyString(host.Record(more.Ask), "question"), StringComparison.Ordinal);
        Assert.Equal(more.Ask, Place(0, OutsideMerge, LaterMerge).Ask);
        Assert.Equal(more.Observation, Place(0, DirectPush, OutsideMerge, LaterMerge).Observation);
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
        Assert.Equal(check.Ask, host.Audit(Head, 0).Ask);

        host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
        Assert.NotEqual(route.Ask, host.Audit(Head, 4).Ask);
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
    public void AMergeRecoversTheLostAskOfTheOnDemandAuditThatItAnsweredWith()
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
        Assert.Equal(onDemand.Observation, pending.Audit);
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
        Assert.Equal(changed.AuditAsk, host.Observe(merge, 3).AuditAsk);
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
        Assert.Equal(first.AuditAsk, host.Observe(first, 3).AuditAsk);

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

    [Fact]
    public void AMergeWhoseRangeALaterMergeCoveredIsStillAuditedUpToItsOwnLanding()
    {
        using var host = new Host();
        host.Unreadable.Add((Head, DirectPush));
        ChangeResponse first = host.Merge("1", DirectPush);
        AssertGap(host.Fixture, first.Audit, first.AuditAsk, Unread);
        ChangeResponse second = host.Merge("2", OutsideMerge);
        Assert.Equal((Head, "true"), (host.Fact(second.Audit, "baseline"), host.Fact(second.Audit, "complete")));

        host.Unreadable.Clear();
        ChangeResponse again = host.Observe(first, null);
        Assert.Equal((Head, "true"), (host.Fact(again.Audit, "baseline"), host.Fact(again.Audit, "complete")));
        Assert.Equal(DirectPush, host.Fact(again.Audit, "through"));
        Assert.Null(again.AuditAsk);
        Assert.Equal(first.AuditAsk!.Id, Assert.Single(host.Asks()).Id);
        host.Valid();
    }

    private static CheckedPushRulesObservation Rules(string check, bool queue) => new(true, [check], queue);

    private static bool IsAsk(RecordEnvelope record) => record.Type == "ask";

    /// <summary>A checked merge fixture on one line of commits whose readings a test closes and opens.</summary>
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
        internal bool WorkflowUnread { get; set; }
        internal HashSet<(string Start, string End)> Unreadable { get; } = [];

        private TargetHistoryObservation Read(string baseline, string? through)
        {
            string? end = through ?? Tip;
            if (end is null) return new(null, [], Complete: false, Reason: Reason) { CommitHistoryRead = false };
            if (Unreadable.Contains((baseline, end))) return new(end, [new(end, false)], Complete: false, Reason: Reason) { CommitHistoryRead = false };
            int start = Array.IndexOf(Line, baseline);
            int last = Array.IndexOf(Line, end);
            if (last < start) return new(null, [], Complete: false, Reason: "The selected landing was not found.") { CommitHistoryRead = false };
            return new(end, [.. Enumerable.Range(start + 1, last - start).Select(index => new TargetHistoryCommit(Line[index], false, Line[index - 1]))],
                Complete: !WorkflowUnread, Reason: WorkflowUnread ? "The queue workflow could not be read." : null) { CommitHistoryRead = true };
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
        internal string? Fact(RecordWritten? written, string name) =>
            Record(written).Body.GetProperty("target").TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        internal RecordEnvelope[] Asks() => [.. Fixture.Service.Session.Load().Current("ask").OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        internal void Valid() => Assert.Equal(0, Fixture.Service.Validate().Errors);
        public void Dispose() => Fixture.Dispose();
    }
}
