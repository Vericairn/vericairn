// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class StandalonePushPolicyTests
{
    [Theory]
    [InlineData("missing")]
    [InlineData("review-only")]
    [InlineData("conflicting")]
    public void StandalonePushWithoutAnUnambiguousHoldNeverPreparesAnAdapter(string registration)
    {
        using var fixture = new Fixture(renderAndHold: registration == "conflicting");
        if (registration != "missing")
            Assert.Equal(registration == "review-only", fixture.Service.Providers.RegisterIfAbsent(new OtherPushReview()));

        ChangeResponse refused = fixture.Service.ChangesPush(fixture.Push);

        Assert.False(refused.Ok);
        Assert.Contains("effect-review policy", refused.Problem?.Message, StringComparison.Ordinal);
        Assert.Null(refused.Operation);
        Assert.Empty(fixture.Service.Session.Load().OfType("operation"));
        Assert.Equal(0, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public void LegacyStandaloneStopWithoutThePackHasNoApprovalOrResumeOffer()
    {
        using var fixture = new Fixture();
        fixture.Grant();
        string by = fixture.Estate.OperatorId;
        ChangeResponse legacy = fixture.Service.ExerciseCheckedPush(fixture.Push with { By = fixture.Estate.BuilderId });
        RecordWritten written = Assert.IsType<RecordWritten>(legacy.Operation);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[written.Id];
        Assert.False(operation.Body.GetProperty("target").TryGetProperty(EffectReviewPolicy.RequiredField, out _));
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), candidate => candidate.Subject == operation.Reference);

        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, by));

        Assert.False(observed.Ok);
        Assert.DoesNotContain("--resume", observed.Message, StringComparison.Ordinal);
        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(by).Held, item => item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, held.Hold);
        Assert.DoesNotContain("operator done", held.Clears, StringComparison.Ordinal);
        var draft = new RecordDraft("operator-request-close", by,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);
        Assert.Null(fixture.Service.RenderCut(model, draft));
        Assert.False(fixture.Service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)).Ok);
        Assert.False(fixture.Service.ChangesObserve(new ChangesObserveRequest(operation.Id, by) { Resume = true }).Ok);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public void CleanFormatTwoEstateGetsTheHeldEffectUpgradeRefusal()
    {
        using var fixture = new Fixture(renderAndHold: true, recordFormat: 2);
        Assert.Equal(0, fixture.Service.Validate().Errors);

        ChangeResponse refused = fixture.Service.ChangesPush(fixture.Push);

        Assert.False(refused.Ok);
        Assert.Contains("Upgrade the estate to record the held intent", refused.Problem?.Message, StringComparison.Ordinal);
        Assert.Null(refused.Operation);
        Assert.Empty(fixture.Service.Session.Load().OfType("operation"));
        Assert.Empty(fixture.Service.Session.Load().OfType("operator-request"));
        Assert.Equal(0, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    private sealed class OtherPushReview : IEffectReviewProvider
    {
        public string Action => "change-push";

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) => EffectReviewMaterial.Empty;
    }
}
