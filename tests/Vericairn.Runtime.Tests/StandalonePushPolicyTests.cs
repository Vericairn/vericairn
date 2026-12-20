// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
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
        using var fixture = new Fixture(renderAndHold: registration == "conflicting", checkedCompatibility: false);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BareRegistryShowsLegacyStopsWithoutOfferingCommands(bool opening)
    {
        using var fixture = new Fixture();
        fixture.Grant();
        var authority = fixture.Estate.AdmitFileSigner();
        fixture.Estate.AdmitFileSigner(fixture.Estate.BuilderId, authority);
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        string by = fixture.Estate.OperatorId;
        ChangeResponse legacy = opening
            ? fixture.Service.ChangesOpen(fixture.Open with { By = fixture.Estate.BuilderId })
            : fixture.Service.ExerciseCheckedPush(fixture.Push with { By = fixture.Estate.BuilderId });
        RecordWritten written = Assert.IsType<RecordWritten>(legacy.Operation);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[written.Id];
        Assert.False(operation.Body.GetProperty("target").TryGetProperty(EffectReviewPolicy.RequiredField, out _));
        Assert.False(new ProviderRegistry().UnclassifiedEffectStop(operation));
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), candidate => candidate.Subject == operation.Reference);
        Assert.True(SignatureChecks.IsAuthentic(model, operation));
        Assert.True(SignatureChecks.IsAuthentic(model, request));
        var draft = new RecordDraft("operator-request-close", by,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);

        fixture.Reopen(bareRegistry: true);
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, by));
        Assert.False(observed.Ok);
        Assert.Equal(operation.Id, observed.Operation?.Id);
        Assert.Contains("operation.exposure-unknown", observed.Message, StringComparison.Ordinal);
        Assert.Contains("command line on a host with the Domain Pack", observed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--", observed.Message, StringComparison.Ordinal);
        OperatorActListResponse act = fixture.Service.OperatorActItems(by, heldCommands: true);
        OperatorHeldItem held = Assert.Single(act.Held, item => item.Subject.Id == operation.Id || item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, held.Hold);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Contains("command line", held.Clears, StringComparison.Ordinal);
        Assert.Contains("operation.exposure-unknown", held.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(act.Items, item => item.Subject.Id == request.Id);
        JsonElement row = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(operation.Id, row.GetProperty("operation").GetProperty("id").GetString());
        Assert.Equal("guidance", row.GetProperty("nextStepKind").GetString());
        Assert.Contains("command line on a host with the Domain Pack", row.GetProperty("nextStep").GetString(), StringComparison.Ordinal);
        string? reason = row.GetProperty("reason").GetString();
        string? guidance = row.GetProperty("nextStep").GetString();
        JsonElement action = Assert.Single(fixture.Service.OperatorActions().Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "operator-request");
        OperatorRequestsResponse queue = fixture.Service.OperatorRequests(by);
        JsonElement delivered = Assert.Single(queue.Json.GetProperty("delivered").EnumerateArray());
        foreach (JsonElement item in new[] { action, delivered })
        {
            Assert.Equal(reason, item.GetProperty("reason").GetString());
            Assert.Equal(guidance, item.GetProperty("nextStep").GetString());
            Assert.Equal("guidance", item.GetProperty("nextStepKind").GetString());
        }
        Assert.DoesNotContain("operator done", queue.Text, StringComparison.Ordinal);
        AttentionNotice attention = Assert.Single(fixture.Service.AttentionGet(by).Items, item => item.SubjectId == request.Id);
        Assert.Equal(reason, attention.Why);
        Assert.Equal(guidance, attention.NextAction);
        Assert.Equal("guidance", attention.NextActionKind);

        Assert.Null(fixture.Service.RenderCut(fixture.Service.Session.Load(), draft));
        using (var signer = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null))
        {
            using (fixture.Service.ForLocalSocketRequest())
            using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
            {
                OperatorActListResponse preview = await fixture.Service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken);
                Assert.Null(preview.ExactReview);
                Assert.NotNull(preview.Problem);
            }
            fixture.Service.RenderedCutReview = (device, _) => device == signer.Device;
            Assert.False(fixture.Service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)).Ok);
            Assert.False(fixture.Service.ChangesObserve(new(operation.Id, by) { Resume = true }).Ok);
            Assert.False(fixture.Service.ChangesObserve(new(operation.Id, by) { Cancel = "Cancel the old stop." }).Ok);
        }
        Assert.Equal(operation.Reference, fixture.Service.Session.Load().Latest(operation).Reference);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Equal(0, fixture.Provider.Calls);

        if (opening)
        {
            SoftwareEffectReviews.RegisterCheckedCompatibility(fixture.Service.Providers);
            CutRendering rendering = Assert.IsType<CutRendering>(fixture.Service.RenderCut(fixture.Service.Session.Load(), draft));
            JsonElement file = Assert.Single(rendering.Document.GetProperty("files").EnumerateArray());
            Assert.Equal(ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { fixture.Open.Title, fixture.Open.Body })),
                file.GetProperty("hash").GetString());
            using JsonDocument text = JsonDocument.Parse(file.GetProperty("text").GetString()!);
            Assert.Equal(fixture.Open.Title, text.RootElement.GetProperty("Title").GetString());
            Assert.Equal(fixture.Open.Body, text.RootElement.GetProperty("Body").GetString());
        }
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
