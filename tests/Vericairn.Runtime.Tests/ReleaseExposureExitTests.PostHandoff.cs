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
    public void AProviderRefusalAfterHandoffCannotAuthorizeAnotherDispatch(bool resume)
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        fixture.Service.Providers.Register(new HandoffProbeProvider(fixture.Provider, static () => { },
            () => throw new ProviderRefusedException("The provider could not return a dispatch receipt.")));

        ReleaseResponse refused;
        if (resume)
        {
            fixture.PrepareNotes();
            RecordEnvelope stop = fixture.Stop();
            using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
            fixture.Approve(stop, signer);
            refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        }
        else
        {
            refused = fixture.Service.ReleaseSubmit(fixture.Submit);
        }

        fixture.Run.Reopen();
        fixture.Service.Providers.Register(fixture.Provider);
        ReleaseResponse retried = fixture.Service.ReleaseSubmit(fixture.Submit with
        {
            Reconciliation = "The handoff response could not be read.",
        });

        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.False(retried.Ok);
        Assert.Equal("uncertain", refused.Status);
        Assert.Contains("reconcile", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Nothing was dispatched", refused.Message, StringComparison.OrdinalIgnoreCase);
        RecordEnvelope recorded = fixture.Service.Session.Load().ById[refused.Operation!.Id];
        Assert.Equal("uncertain", EstateModel.BodyString(recorded, "status"));
        Assert.True(recorded.HasSignatures);
    }
}
