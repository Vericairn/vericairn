// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void AStopReconciledWhileAnotherDestinationHasTheReleaseIsSettledWithoutASecondOne()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        JsonObject elsewhere = ReleaseLineFixture.Body(Version);
        elsewhere["repository"] = "Example/store";
        RecordWritten other = RunEstate.Ok(fixture.Service.NewRecord(new("release", fixture.Operator, PolicyFixture.Element(elsewhere),
            $"product:{fixture.Product.Id}")));
        DispatchReceipt external = fixture.Provider.SimulateOutsideDispatch();
        fixture.Provider.Complete(external.RunId!);

        ReleaseResponse reconciled = fixture.Service.ReleaseObserve(fixture.Observe with { Reconcile = true });

        Assert.True(reconciled.Ok, reconciled.Message);
        Assert.Equal("observed-success", reconciled.Status);
        Assert.Contains("no matching release record", reconciled.Message, StringComparison.Ordinal);
        Assert.True(reconciled is { Candidate: null, ReleaseId: null, Publish: null });
        EstateModel model = fixture.Service.Session.Load();
        Assert.Equal(other.Id, Assert.Single(model.Current("release")).Id);
        Assert.Equal("observed-success", EstateModel.BodyString(model.Latest(stop), "status"));
        Assert.Equal(("settled", "none"), PreviewOf(fixture));
        AssertRecoverySettled(fixture, stop);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ARetiredEditionsApprovedStopIsNeitherOfferedNorResumed()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        Assert.Equal("resume", Assert.Single(RecoveryStatusRows(fixture)).Recovery?.NextAction);

        ReleaseDestinationProofTests.RetireEdition(fixture.Service, fixture.Operator, fixture.Product.Id, Version);

        ExposureStopRow row = Assert.Single(RecoveryStatusRows(fixture));
        Assert.Equal((stop.Id, "none"), (row.Operation.Id, row.Recovery?.NextAction));
        Assert.Null(row.NextStep);
        foreach (ReleaseObserveRequest request in new[]
        {
            Resume(fixture.Observe, stop), fixture.Observe with { PreviewRecovery = true }, fixture.Observe with { Reconcile = true }, fixture.Observe,
        })
        {
            ReleaseResponse refused = fixture.Service.ReleaseObserve(request);
            Assert.Equal("retired", refused.Status);
            Assert.False(refused.Ok, refused.Message);
        }
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().Latest(stop).ComputedHash);
    }

    [Theory]
    [InlineData("current", "settled")]
    [InlineData("earlier", "settled")]
    [InlineData("both", "settled")]
    [InlineData("disagree", "claimed")]
    public void ARecoveredCandidateIsReadFromEitherFormOfItsPin(string form, string evidence)
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        DispatchReceipt external = fixture.Provider.SimulateOutsideDispatch();
        fixture.Provider.Complete(external.RunId!);
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe with { Reconcile = true });
        RecordWritten candidate = Assert.IsType<RecordWritten>(observed.Candidate);
        JsonObject body = PolicyFixture.Body(fixture.Service.Session.Load().ById[candidate.Id]);
        ReleaseDestinationProofTests.Pin(body, form == "disagree" ? "earlier" : form);
        if (form == "disagree")
            body["evidence"]!.AsArray().Add(new JsonObject
            {
                ["summary"] = "Another build.", ["location"] = ReleaseDestinationBinding.EarlierEvidenceLocation + stop.Id, ["hash"] = stop.ComputedHash,
            });
        RecordWritten revised = RunEstate.Ok(fixture.Service.NewRecord(new("release", fixture.Operator, PolicyFixture.Element(body),
            $"product:{fixture.Product.Id}", candidate.Id, Expected: candidate.Hash)));
        if (form != "disagree")
            RunEstate.Ok(fixture.Service.NewRecord(new("acceptance", fixture.Operator,
                RunEstate.Json("""{"statement":"Accept the recovered candidate.","basis":[],"self":true}"""),
                $"release:{revised.Id}:{revised.Hash}")));

        Assert.Equal(evidence, PreviewOf(fixture).Evidence);
        Assert.Equal(form == "disagree", fixture.Service.ReleaseObserve(fixture.Observe).Publish is null);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    private static (string? Evidence, string? NextAction) PreviewOf(Fixture fixture)
    {
        ReleaseRecovery? recovery = fixture.Service.ReleaseObserve(fixture.Observe with { PreviewRecovery = true }).Recovery;
        return (recovery?.Evidence, recovery?.NextAction);
    }
}
