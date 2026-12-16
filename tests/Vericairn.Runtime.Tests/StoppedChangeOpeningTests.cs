// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class StoppedChangeOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOperatorCanRenderAndCloseAnOpeningWithItsExactRetainedTitleAndBody(bool embedded)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Grant();
        if (embedded) InstallHostProviders(fixture);
        var opening = fixture.Open with { By = fixture.Estate.BuilderId, Title = "Title with \"quotes\"", Body = "First line.\r\nSecond line with π.\n" };
        ChangeResponse stopped = fixture.Service.ChangesOpen(opening);
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);

        // Payload custody survives reopening the runtime and stays out of the repository's object store.
        fixture.Reopen();
        if (embedded) InstallHostProviders(fixture);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[stopped.Operation!.Id];
        string hash = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { opening.Title, opening.Body }));
        Assert.Equal(hash, operation.Body.GetProperty("target").GetProperty("contentHash").GetString());
        Assert.False(fixture.Service.Session.Objects.Has(hash));

        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Service.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(signer.Device, device);
            using JsonDocument view = JsonDocument.Parse(rendering);
            JsonElement file = Assert.Single(view.RootElement.GetProperty("files").EnumerateArray());
            Assert.Equal("Outward payload", file.GetProperty("name").GetString());
            Assert.Equal(hash, file.GetProperty("hash").GetString());
            using JsonDocument payload = JsonDocument.Parse(file.GetProperty("text").GetString()!);
            Assert.Equal(opening.Title, payload.RootElement.GetProperty("Title").GetString());
            Assert.Equal(opening.Body, payload.RootElement.GetProperty("Body").GetString());
            return true;
        };

        WriteOutcome closed = fixture.Service.OperatorRequestDone(request.Id, new(fixture.Estate.OperatorId, Expected: request.ComputedHash));

        Assert.True(closed.Ok, closed.Problem?.Message);
        RecordEnvelope closure = fixture.Service.Session.Load().ById[closed.Written!.Id];
        Assert.Equal(request.Reference, closure.Subject);
        Assert.NotNull(EstateModel.BodyString(closure, "renderedHash"));
        Assert.Empty(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public void AnEmbeddedRegistryVerifiesTheApprovalOfAnEarlierOpeningClosure()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Grant();
        ChangeResponse stopped = fixture.Service.ChangesOpen(fixture.Open with { By = fixture.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        RecordEnvelope request = Assert.Single(fixture.Service.Session.Load().Current("operator-request"));
        RecordEnvelope closure;
        using (var signer = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null))
        {
            fixture.Service.RenderedCutReview = (device, _) => device == signer.Device;
            WriteOutcome closed = fixture.Service.OperatorRequestDone(request.Id, new(fixture.Estate.OperatorId, Expected: request.ComputedHash));
            Assert.True(closed.Ok, closed.Problem?.Message);
            closure = fixture.Service.Session.Load().ById[closed.Written!.Id];
        }

        fixture.Reopen();
        InstallHostProviders(fixture);
        EstateModel model = fixture.Service.Session.Read();
        RecordEnvelope operation = model.ById[stopped.Operation!.Id];
        Assert.Equal(closure.Reference,
            fixture.Service.CurrentOutwardStopApproval(model, operation, fixture.Estate.OperatorId, requireUsableRoute: true)?.Reference);
        CutRendering rendering = Assert.IsType<CutRendering>(
            fixture.Service.RenderCut(model, CutRendering.DraftOf(closure)));
        Assert.Equal(EstateModel.BodyString(closure, "renderedHash"), rendering.Hash);
        JsonElement file = Assert.Single(rendering.Document.GetProperty("files").EnumerateArray());
        Assert.Equal("Outward payload", file.GetProperty("name").GetString());
    }

    [Fact]
    public void ConflictingOpeningDeclarationsCannotDropTheHistoricalPayloadFromAnApproval()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Grant();
        ChangeResponse stopped = fixture.Service.ChangesOpen(fixture.Open with { By = fixture.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        fixture.Service.Providers.RegisterIfAbsent(new OpeningEffectReview());
        Assert.False(fixture.Service.Providers.RegisterIfAbsent(new OpeningEffectReview()));

        string by = fixture.Estate.OperatorId;
        var draft = new RecordDraft("operator-request-close", by,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);
        Assert.Null(fixture.Service.RenderCut(model, draft));
        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, held.Hold);
        Assert.Contains("declarations conflict", held.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", held.Clears, StringComparison.Ordinal);
    }

    private static void InstallHostProviders(ChangesFlowTests.Fixture fixture)
    {
        var providers = new ProviderRegistry { PushAdapter = fixture.Adapter, SecretScanner = fixture.Scanner };
        providers.Register(fixture.Provider);
        providers.Register(new ChangesFlowTests.ChangeHistory());
        SoftwareEffectReviews.RegisterCheckedCompatibility(providers);
        fixture.Service.Providers = providers;
    }
}
