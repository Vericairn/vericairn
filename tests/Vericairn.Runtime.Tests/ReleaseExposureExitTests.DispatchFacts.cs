// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void RetiringARefusedResumeKeepsProofThatThisRuntimeClaimedTheDispatch()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        string identity = ReleaseFlow.Identity(fixture.Provider.Provider, fixture.Provider.CanonicalDestination(Repository), Version);
        var journal = new ReleaseDispatchJournal(fixture.Service.Session);
        Assert.True(journal.Claim(identity, stop));
        // Any other record stands in for the attempt that the approved stop's claim belongs to.
        Assert.True(journal.SettleClaim(identity, stop, fixture.Product));

        Assert.False(journal.HasOpenClaim(identity));
        Assert.True(journal.HasDispatchClaim(identity));
    }

    [Fact]
    public void AnApprovedStopCannotResumeWithoutTheProvidersSignedAddressList()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        var host = new GitHubReleaseStandIn(_ => throw new InvalidOperationException("A stop without the dispatch facts must not reach the provider."));
        fixture.Service.Providers.Register(host.Provider());
        RecordReference[] before = [.. fixture.Service.Session.Load().Records.Select(record => record.Reference)];
        int signatures = 0;
        fixture.Service.BeforeSigningRecord = () => signatures++;

        ReleaseResponse refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.False(refused.Ok);
        Assert.Contains("release submit", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(before, fixture.Service.Session.Load().Records.Select(record => record.Reference));
        Assert.Equal(0, signatures);
        Assert.Equal(0, host.LoginReads);
    }
}
