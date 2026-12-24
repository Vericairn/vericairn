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
