// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void DispatchedReleaseKeepsExactReconciliationVisibleWhileProviderProofIsPending()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        RecordEnvelope request = fixture.RequestFor(stop);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        ReleaseResponse dispatched = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        Assert.True(dispatched.Ok, dispatched.Message);
        Assert.Equal("dispatched", dispatched.Status);

        ReleaseResponse pending = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.NotNull(pending.Pending);
        Assert.Null(pending.Candidate);
        AssertRecoveryRemainsVisible(fixture, stop, request, pending);

        fixture.Provider.Complete(dispatched.Run!);
        fixture.AssertCandidate(fixture.Service.ReleaseObserve(fixture.Observe));
        AssertRecoverySettled(fixture, stop);
    }

    [Fact]
    public void ObservedReleaseKeepsExactReconciliationVisibleUntilCandidateIsRecorded()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        RecordEnvelope request = fixture.RequestFor(stop);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        ReleaseResponse dispatched = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        Assert.True(dispatched.Ok, dispatched.Message);
        fixture.Provider.Complete(dispatched.Run!);

        // Give candidate validation an overlong value after the provider's success has been recorded.
        ReleaseResponse incomplete = fixture.Service.ReleaseObserve(fixture.Observe with { Signing = new string('x', 201) });

        Assert.False(incomplete.Ok);
        Assert.Equal("observed-success", incomplete.Status);
        Assert.Null(incomplete.Candidate);
        Assert.Contains(incomplete.Problem!.Findings, finding => finding.Code == "body.length");
        EstateModel model = fixture.Service.Session.Load();
        Assert.Equal("observed-success", EstateModel.BodyString(model.Latest(stop), "status"));
        Assert.Empty(model.Current("release"));
        AssertRecoveryRemainsVisible(fixture, stop, request, incomplete);

        fixture.AssertCandidate(fixture.Service.ReleaseObserve(fixture.Observe));
        AssertRecoverySettled(fixture, stop);
    }

    private static void AssertRecoveryRemainsVisible(Fixture fixture, RecordEnvelope stop, RecordEnvelope request, ReleaseResponse observed)
    {
        ExposureStopRow row = Assert.Single(RecoveryStatusRows(fixture), entry => entry.Operation.Id == stop.Id);
        ExposureStopRow runsRow = Assert.Single(fixture.Service.Runs().ExposureStops, entry => entry.Operation.Id == stop.Id);
        Assert.Equal(stop.ComputedHash, row.Operation.Hash);
        Assert.Equal(new AttentionReference("operator-request", request.Id, request.ComputedHash), row.Request);
        Assert.Equal(row.Operation, runsRow.Operation);
        Assert.Equal(row.Request, runsRow.Request);
        ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(row.Recovery);
        Assert.Equal(recovery, runsRow.Recovery);
        Assert.Equal(stop.Id, recovery.StopOperation);
        Assert.Equal(request.Id, recovery.Request);
        Assert.Equal("reconcile", recovery.NextAction);
        Assert.Equal(recovery.NextAction, observed.Recovery?.NextAction);
        Assert.Equal(recovery.StopOperation, observed.Recovery?.StopOperation);
    }

    private static void AssertRecoverySettled(Fixture fixture, RecordEnvelope stop)
    {
        Assert.DoesNotContain(RecoveryStatusRows(fixture), entry => entry.Operation.Id == stop.Id);
        Assert.DoesNotContain(fixture.Service.Runs().ExposureStops, entry => entry.Operation.Id == stop.Id);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    private static ExposureStopRow[] RecoveryStatusRows(Fixture fixture) =>
        fixture.Service.Status().Json.GetProperty("exposureStops").Deserialize<ExposureStopRow[]>(ProtocolJson.Options)!;
}
