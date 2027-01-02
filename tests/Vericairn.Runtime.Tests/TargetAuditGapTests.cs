// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class TargetAuditGapTests
{
    private static readonly string DirectPush = new('d', 40);
    private const string Unreadable = "The endpoint could not be read.";

    [Theory]
    [InlineData("unreadable endpoint", Unreadable)]
    [InlineData("invalid side list", "side commit")]
    [InlineData("rewritten target", "rewritten")]
    public void EachObservationOfAMergeWithAGapAuditsItAgainAndAsks(string condition, string finding)
    {
        var provider = new TargetAuditTests.AuditProvider();
        using var fixture = new Fixture(provider: provider);
        fixture.SeedPull();
        int reads = 0;
        provider.TargetHistory = (baseline, through) =>
        {
            reads++;
            Assert.Equal(Head, baseline);
            Assert.Equal(Merged, through);
            return condition switch
            {
                "unreadable endpoint" => new(null, [], Complete: false, Reason: Unreadable) { CommitHistoryRead = false },
                "invalid side list" => new(Merged, [new(Merged, false, baseline)])
                {
                    CommitHistoryRead = true,
                    AdditionalCommits = [new(Merged, Merged, [baseline])],
                },
                "rewritten target" => new(Merged, [new(Merged, false, Basis)], Complete: false, BaselineMissing: true)
                {
                    CommitHistoryRead = true,
                },
                _ => throw new ArgumentOutOfRangeException(nameof(condition)),
            };
        };
        string device = fixture.Estate.AdmitFileSigner().DeviceId;
        RecordingCustody custody = UsePresence(fixture, device);
        ChangeResponse merge = WithPresence(fixture, custody, 13, () => fixture.Service.ChangesMerge(fixture.Merge));
        Assert.True(merge.Ok, merge.Message);
        AssertGap(fixture, merge.Audit, merge.AuditAsk, finding);
        var request = new ChangesObserveRequest(merge.Operation!.Id, fixture.Estate.OperatorId);

        // A new service has no in-memory knowledge of the previous observations.
        fixture.Reopen();
        custody = UsePresence(fixture, device);
        long cursor = fixture.Service.PresencePrompts(new()).Cursor;
        ChangeResponse[] observations = Enumerable.Range(0, 5)
            .Select(_ => fixture.Service.ChangesObserve(request)).ToArray();

        Assert.Equal(6, reads);
        Assert.Equal(6, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(6, AuditReceipts(fixture).Length);
        Assert.Equal(35, custody.Reasons.Count);
        Assert.Equal(Enumerable.Repeat((7, 7), 5), fixture.Service.PresencePrompts(new(cursor)).Notices
            .Where(notice => notice.Kind == "finished").Select(notice => (notice.Count, notice.Made)));
        Assert.All(observations, observed =>
        {
            Assert.True(observed.Ok, observed.Message);
            Assert.Equal(merge.Operation, observed.Operation);
            AssertGap(fixture, observed.Audit, observed.AuditAsk, finding);
        });
        Assert.Equal(6, observations.Append(merge).Select(observed => observed.AuditAsk).Distinct().Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnAuditOnDemandAsksAgainAboutTheGapThatAMergesAuditFound()
    {
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => new(Merged, [new(Merged, false, baseline)], Complete: false, Reason: Unreadable)
            {
                CommitHistoryRead = false,
            },
        };
        using var fixture = new Fixture(provider: provider);
        fixture.SeedPull();
        RecordingCustody custody = UsePresence(fixture, fixture.Estate.AdmitFileSigner().DeviceId);
        ChangeResponse merge = WithPresence(fixture, custody, 13, () => fixture.Service.ChangesMerge(fixture.Merge));
        Assert.True(merge.Ok, merge.Message);
        AssertGap(fixture, merge.Audit, merge.AuditAsk, Unreadable);
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId);

        ChangeResponse audit = WithPresence(fixture, custody, 4, () => fixture.Service.ChangesAudit(request));
        Assert.Equal("uncertain", audit.Status);
        AssertGap(fixture, audit.Observation, audit.Ask, Unreadable);
        Assert.NotEqual(merge.AuditAsk, audit.Ask);
        ChangeResponse observed = WithPresence(fixture, custody, 0,
            () => fixture.Service.ChangesObserve(new(audit.Observation!.Id, fixture.Estate.OperatorId)));
        Assert.Equal(audit.Observation, observed.Observation);
        Assert.Equal(audit.Ask, observed.Ask);
        Assert.Equal(2, AuditReceipts(fixture).Length);
        Assert.Equal(2, fixture.Service.Session.Load().Current("ask").Count());
    }

    [Fact]
    public void AMergeAsksInItsOwnAuditAboutAGapThatAnOnDemandAuditFoundFirst()
    {
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => new(Merged, [new(Merged, false, baseline)], Complete: false, Reason: Unreadable)
            {
                CommitHistoryRead = false,
            },
        };
        using var fixture = new Fixture(provider: provider);
        fixture.SeedPull();
        RecordingCustody custody = UsePresence(fixture, fixture.Estate.AdmitFileSigner().DeviceId);
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => IsAuditReceipt(record.Envelope))) throw new IOException("Interrupted merge audit receipt.");
        };
        ChangeResponse merge = WithPresence(fixture, custody, 12, () => fixture.Service.ChangesMerge(fixture.Merge));
        fixture.Service.BeforeValidatingRecords = null;
        Assert.True(merge.Ok, merge.Message);
        Assert.Null(merge.Audit);
        Assert.Empty(AuditReceipts(fixture));

        string by = fixture.Estate.OperatorId;
        ChangeResponse audit = WithPresence(fixture, custody, 4, () => fixture.Service.ChangesAudit(new(fixture.Product, by)));
        AssertGap(fixture, audit.Observation, audit.Ask, Unreadable);
        ChangeResponse observed = WithPresence(fixture, custody, 7,
            () => fixture.Service.ChangesObserve(new(merge.Operation!.Id, by)));

        Assert.True(observed.Ok, observed.Message);
        AssertGap(fixture, observed.Audit, observed.AuditAsk, Unreadable);
        Assert.NotEqual(audit.Ask, observed.AuditAsk);
        Assert.Equal(2, AuditReceipts(fixture).Length);
        Assert.Equal(2, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void EachAuditAsksAboutAllThatItFound()
    {
        string reason = Unreadable;
        bool readOlderLanding = false;
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => readOlderLanding
                ? new(Merged, [new(DirectPush, false, baseline), new(Merged, false, DirectPush)], Complete: false, Reason: reason)
                    { CommitHistoryRead = false }
                : new(Merged, [new(Merged, false)], Complete: false, Reason: reason)
                    { CommitHistoryRead = false },
        };
        using var fixture = new Fixture(provider: provider);
        RecordingCustody custody = UsePresence(fixture, fixture.Estate.AdmitFileSigner().DeviceId);
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId) { From = Basis };

        ChangeResponse Audit(int signatures) => WithPresence(fixture, custody, signatures, () => fixture.Service.ChangesAudit(request));
        ChangeResponse first = Audit(4);
        AssertGap(fixture, first.Observation, first.Ask, Unreadable);

        reason = "An older parent could not be read.";
        ChangeResponse changed = Audit(4);
        AssertGap(fixture, changed.Observation, changed.Ask, reason);
        Assert.NotEqual(first.Ask, changed.Ask);

        readOlderLanding = true;
        ChangeResponse unmatched = Audit(4);
        RecordEnvelope ask = AssertGap(fixture, unmatched.Observation, unmatched.Ask, $"Target commit `{DirectPush}` has no recorded checked merge.");
        // The gap has an ask already, and this one names it again.
        Assert.Contains(reason, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        Assert.NotEqual(changed.Ask, unmatched.Ask);
        ChangeResponse repeat = Audit(4);
        Assert.NotEqual(unmatched.Observation, repeat.Observation);
        Assert.NotEqual(unmatched.Ask, repeat.Ask);
        Assert.Equal(4, AuditReceipts(fixture).Length);
        Assert.Equal(4, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AGapThatClosesAndReturnsAsksAgain()
    {
        bool readable = false;
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => readable ? new(baseline, []) { CommitHistoryRead = true }
                : new(baseline, [], Complete: false, Reason: Unreadable) { CommitHistoryRead = false },
        };
        using var fixture = new Fixture(provider: provider);
        RecordingCustody custody = UsePresence(fixture, fixture.Estate.AdmitFileSigner().DeviceId);
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId) { From = Basis };
        ChangeResponse Audit(int signatures) => WithPresence(fixture, custody, signatures, () => fixture.Service.ChangesAudit(request));
        ChangeResponse first = Audit(4);
        RecordEnvelope originalAsk = AssertGap(fixture, first.Observation, first.Ask, Unreadable);

        readable = true;
        ChangeResponse clean = Audit(3);
        Assert.True(clean.Ok, clean.Message);
        Assert.Null(clean.Ask);

        readable = false;
        ChangeResponse reopened = Audit(4);
        RecordEnvelope newAsk = AssertGap(fixture, reopened.Observation, reopened.Ask, Unreadable);
        Assert.NotEqual(originalAsk.Id, newAsk.Id);
        Assert.Equal(EstateModel.BodyString(originalAsk, "question"), EstateModel.BodyString(newAsk, "question"));
        Assert.NotEqual(reopened.Ask, Audit(4).Ask);
        Assert.Equal(4, AuditReceipts(fixture).Length);
        Assert.Equal(3, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInterruptedGapAskIsRecoveredBeforeTheNextAudit(bool observeReceipt)
    {
        int reads = 0;
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (_, _) =>
            {
                reads++;
                return new(null, [], Complete: false, Reason: Unreadable) { CommitHistoryRead = false };
            },
        };
        using var fixture = new Fixture(provider: provider);
        string device = fixture.Estate.AdmitFileSigner().DeviceId;
        RecordingCustody custody = UsePresence(fixture, device);
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId) { From = Basis };
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted ask write.");
        };

        ChangeResponse interrupted = WithPresence(fixture, custody, 4, () => fixture.Service.ChangesAudit(request));
        Assert.Null(interrupted.Ask);
        Assert.NotNull(interrupted.Observation);
        Assert.Single(AuditReceipts(fixture));
        Assert.Empty(fixture.Service.Session.Load().Current("ask"));

        fixture.Reopen();
        custody = UsePresence(fixture, device);
        ChangeResponse recovered = WithPresence(fixture, custody, 1, () => observeReceipt
            ? fixture.Service.ChangesObserve(new(interrupted.Observation.Id, fixture.Estate.OperatorId))
            : fixture.Service.ChangesAudit(request));
        Assert.Equal(1, reads);
        Assert.Equal(interrupted.Observation, recovered.Observation);
        AssertGap(fixture, recovered.Observation, recovered.Ask, Unreadable);
        ChangeResponse repeated = WithPresence(fixture, custody, 4, () => fixture.Service.ChangesAudit(request));
        Assert.NotEqual(recovered.Observation, repeated.Observation);
        Assert.NotEqual(recovered.Ask, repeated.Ask);
        Assert.Equal(2, AuditReceipts(fixture).Length);
        Assert.Equal(2, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AMergeObservationRecoversAnInterruptedGapAskAndThenAuditsAgain()
    {
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (_, _) => new(null, [], Complete: false, Reason: Unreadable) { CommitHistoryRead = false },
        };
        using var fixture = new Fixture(provider: provider);
        fixture.SeedPull();
        string device = fixture.Estate.AdmitFileSigner().DeviceId;
        RecordingCustody custody = UsePresence(fixture, device);
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted ask write.");
        };
        ChangeResponse merge = WithPresence(fixture, custody, 13, () => fixture.Service.ChangesMerge(fixture.Merge));
        Assert.True(merge.Ok, merge.Message);
        Assert.NotNull(merge.Audit);
        Assert.Null(merge.AuditAsk);
        Assert.Empty(fixture.Service.Session.Load().Current("ask"));

        fixture.Reopen();
        custody = UsePresence(fixture, device);
        var request = new ChangesObserveRequest(merge.Operation!.Id, fixture.Estate.OperatorId);
        ChangeResponse recovered = WithPresence(fixture, custody, 8, () => fixture.Service.ChangesObserve(request));

        // The lost ask comes first, and it is about the first audit.
        Assert.True(recovered.Ok, recovered.Message);
        AssertGap(fixture, recovered.Audit, recovered.AuditAsk, Unreadable);
        RecordEnvelope[] asks = [.. fixture.Service.Session.Load().Current("ask").OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        Assert.Equal(new[] { merge.Audit.Id, recovered.Audit!.Id }, asks.Select(ask => ask.Subject!.Id));
        ChangeResponse repeated = WithPresence(fixture, custody, 7, () => fixture.Service.ChangesObserve(request));
        Assert.NotEqual(recovered.AuditAsk, repeated.AuditAsk);
        Assert.Equal(3, AuditReceipts(fixture).Length);
        Assert.Equal(3, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnchangedGapIsAskedAboutAgainAfterItsAskWasAnsweredOrWithdrawn(bool withdraw)
    {
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (_, _) => new(null, [], Complete: false, Reason: Unreadable) { CommitHistoryRead = false },
        };
        using var fixture = new Fixture(provider: provider);
        RecordingCustody custody = UsePresence(fixture, fixture.Estate.AdmitFileSigner().DeviceId);
        string by = fixture.Estate.OperatorId;
        var request = new ChangesAuditRequest(fixture.Product, by) { From = Basis };
        ChangeResponse first = WithPresence(fixture, custody, 4, () => fixture.Service.ChangesAudit(request));
        RecordEnvelope ask = AssertGap(fixture, first.Observation, first.Ask, Unreadable);
        if (withdraw)
        {
            JsonObject body = JsonNode.Parse(ask.Body.GetRawText())!.AsObject();
            body["state"] = "withdrawn";
            WriteOutcome closed = fixture.Service.NewRecord(new("ask", by, JsonSerializer.SerializeToElement(body),
                $"operation:{ask.Subject!.Id}:{ask.Subject.Hash}", ask.Id));
            Assert.True(closed.Ok, closed.Problem?.Message);
        }
        else
        {
            OperatorAnswerItem item = Assert.Single(fixture.Service.OperatorAnswerCandidates(by).Items);
            OperatorAnswerResponse answered = fixture.Service.OperatorAnswer(new(by, [item.ToSelection()]), TestContext.Current.CancellationToken);
            Assert.True(answered.Ok, answered.Problem?.Message);
        }
        Assert.Equal(withdraw ? "withdrawn" : "answered", Asks.State(fixture.Service.Session.Load(), ask).State);

        ChangeResponse repeated = WithPresence(fixture, custody, 4, () => fixture.Service.ChangesAudit(request));

        AssertGap(fixture, repeated.Observation, repeated.Ask, Unreadable);
        Assert.NotEqual(first.Ask, repeated.Ask);
        Assert.Equal(2, AuditReceipts(fixture).Length);
        Assert.Equal(2, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Single(fixture.Service.OperatorAnswerCandidates(by).Items);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    internal static RecordEnvelope[] AuditReceipts(Fixture fixture) =>
        [.. fixture.Service.Session.Load().Current("operation").Where(IsAuditReceipt)];

    internal static bool IsAuditReceipt(RecordEnvelope record) =>
        record.Type == "operation" && record.Body.TryGetProperty("target", out var target)
        && target.TryGetProperty("observation", out var kind) && kind.ValueEquals("target-history")
        && target.TryGetProperty("complete", out _);

    internal static RecordEnvelope AssertGap(Fixture fixture, RecordWritten? receipt, RecordWritten? ask, string finding)
    {
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope audit = model.ById[Assert.IsType<RecordWritten>(receipt).Id];
        Assert.Equal("false", audit.Body.GetProperty("target").GetProperty("complete").GetString());
        RecordEnvelope question = model.ById[Assert.IsType<RecordWritten>(ask).Id];
        Assert.Equal(audit.Reference, question.Subject);
        Assert.Contains(finding, EstateModel.BodyString(question, "question"), StringComparison.Ordinal);
        return question;
    }

    internal static RecordingCustody UsePresence(Fixture fixture, string device)
    {
        var custody = new RecordingCustody(VericairnHome.Path());
        fixture.Service.KeyStores = [custody];
        fixture.Service.PresenceRequired = id => id == device;
        return custody;
    }

    internal static ChangeResponse WithPresence(Fixture fixture, RecordingCustody custody, int signatures, Func<ChangeResponse> action)
    {
        long cursor = fixture.Service.PresencePrompts(new()).Cursor;
        int before = custody.Reasons.Count;
        ChangeResponse result = action();
        IReadOnlyList<PresenceNotice> notices = fixture.Service.PresencePrompts(new(cursor)).Notices;
        Assert.Equal(signatures, custody.Reasons.Count - before);
        if (signatures == 0)
        {
            Assert.Empty(notices);
        }
        else
        {
            Assert.Equal(Enumerable.Range(1, signatures), notices.Where(notice => notice.Kind == "prompt").Select(notice => notice.Index!.Value));
            Assert.Equal("announced", notices[0].Kind);
            Assert.Equal("finished", notices[^1].Kind);
            Assert.Equal(signatures, notices.Last(notice => notice.Kind is "announced" or "added" or "revised").Count);
            Assert.Equal(signatures, notices[^1].Count);
        }
        return result;
    }
}
