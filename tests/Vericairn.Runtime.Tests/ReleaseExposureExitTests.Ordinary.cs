// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APreHandoffRefusalSurvivesADeclinedRecordSignature(bool resume)
    {
        using var fixture = new Fixture();
        RecordEnvelope? stop = null;
        if (resume) stop = fixture.Stop();
        else ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);

        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        if (stop is not null) fixture.Approve(stop, signer);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        fixture.Provider.AtDispatch = () =>
        {
            fixture.Provider.AtDispatch = null;
            signer.BeforeSign = () => throw new UnauthorizedAccessException("Declined the refusal record signature.");
        };

        ReleaseResponse refusal = stop is null ? fixture.Service.ReleaseSubmit(fixture.Submit)
            : fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        Assert.False(refusal.Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        signer.BeforeSign = null;
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.Normal;

        if (stop is null)
        {
            ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "The provider refused before handoff." });
            Assert.True(canceled.Ok, canceled.Message);
            ReleaseResponse retry = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider login is ready." });
            Assert.True(retry.Ok, retry.Message);
            Assert.Single(fixture.Provider.Builds.Dispatches);
        }
        else
        {
            ReleaseResponse recovered = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
            ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(recovered.Recovery);
            Assert.True(recovery.Evidence == "verified-non-dispatch", recovered.Message);
            Assert.NotEqual(stop.Id, recovery.StopOperation);
            Assert.Empty(fixture.Provider.Builds.Dispatches);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOrdinaryRefusalBeforeHandoffCanLeadToOneApprovedRelease(bool exposureAtHandoff)
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        ReleaseResponse refusal = fixture.Service.ReleaseSubmit(fixture.Submit);
        Assert.Equal("known-failure", refusal.Status);
        Assert.Empty(fixture.Provider.Builds.Dispatches);

        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.Normal;
        if (exposureAtHandoff)
        {
            fixture.Service.ReleaseBoundary = stage =>
            {
                if (stage == "before-dispatch") fixture.PrepareNotes();
            };
        }
        else
        {
            fixture.PrepareNotes();
        }

        ReleaseResponse held = fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider login is ready." });
        fixture.Service.ReleaseBoundary = null;
        Assert.False(held.Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(held.Recovery);
        Assert.Equal("verified-non-dispatch", recovery.Evidence);
        RecordEnvelope stop = fixture.Service.Session.Load().ById[recovery.StopOperation];

        fixture.Run.Reopen();
        fixture.Service.Providers.Register(fixture.Provider);
        fixture.PrepareNotes();
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        ReleaseResponse resumed = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        Assert.True(resumed.Ok, resumed.Message);
        Assert.Equal("dispatched", resumed.Status);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.Reference, fixture.Service.Session.Load().ById[stop.Id].Reference);
        Assert.Equal(refusal.Operation!.Hash, fixture.Service.Session.Load().ById[refusal.Operation.Id].ComputedHash);
    }
}
