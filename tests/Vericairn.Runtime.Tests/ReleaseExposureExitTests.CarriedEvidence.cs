// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedCarriedEvidenceRequiresFreshReviewAtClaimAndAtHandoff(bool changeAfterClaim)
    {
        const string path = "docs/evidence.md";
        const string reviewed = "# Evidence\n\nThe original contents.\n";
        const string changed = "# Evidence\n\nThe revised contents.\n";
        using var fixture = new Fixture();
        fixture.Run.Estate.WriteFile(path, reviewed);
        RecordEnvelope stop = fixture.Stop();
        string evidence = Assert.Single(stop.Body.GetProperty("evidence").EnumerateArray(),
            item => item.TryGetProperty("hash", out _)).GetProperty("hash").GetString()!;
        ReleaseBasisEvidence basis = Assert.IsType<ReleaseBasisEvidence>(fixture.Service.ReleaseBasis(evidence)?.Evidence);
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(reviewed)),
            Assert.Single(basis.Repositories.SelectMany(repository => repository.Files), file => file.Path == path).Hash);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        RecordEnvelope approval = fixture.Approve(stop, signer);

        bool updated = false;
        bool reachedHandoff = false;
        fixture.Service.ReleaseBoundary = stage =>
        {
            if (stage != "before-dispatch") return;
            reachedHandoff = true;
            if (changeAfterClaim) ChangeEvidence();
        };
        if (!changeAfterClaim) ChangeEvidence();

        ReleaseResponse refusal = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.True(updated, "The fixture must change the retained source at the selected boundary.");
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.False(refusal.Ok);
        Assert.Contains("evidence", refusal.Message, StringComparison.OrdinalIgnoreCase);
        EstateModel current = fixture.Service.Session.Read();
        Assert.Equal(stop.Reference, current.ById[stop.Id].Reference);
        Assert.Equal(approval.Reference, current.ById[approval.Id].Reference);
        if (!changeAfterClaim)
        {
            string identity = ReleaseFlow.Identity(fixture.Provider.Provider, fixture.Provider.CanonicalDestination(Repository), Version);
            Assert.False(new ReleaseDispatchJournal(fixture.Service.Session).HasOpenClaim(identity));
            Assert.DoesNotContain(current.OfType("operation"), operation => operation.Signatures.Count > 0
                && EstateModel.BodyString(operation, "status") == "uncertain"
                && operation.Body.TryGetProperty("target", out var target)
                && target.TryGetProperty("releaseStop", out var claimedStop)
                && claimedStop.ValueEquals(stop.Id));
            Assert.False(reachedHandoff);
        }

        void ChangeEvidence()
        {
            fixture.Run.Estate.WriteFile(path, changed);
            updated = true;
        }
    }
}
