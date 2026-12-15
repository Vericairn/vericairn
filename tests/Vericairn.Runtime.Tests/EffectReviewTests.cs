// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class EffectReviewTests
{
    [Fact]
    public async Task BookPublicationApprovalBindsThePacksRecordAndCustodyPins()
    {
        using var estate = new TestEstate(3);
        byte[] manuscript = "The lighthouse stood at the end of the road."u8.ToArray();
        string hash = ContentHash.Sha256(manuscript);
        var pins = new JsonObject
        {
            ["edition"] = "paperback",
            ["manuscript"] = hash,
            ["charter"] = estate.Estate.Id,
            ["charterHash"] = estate.Estate.ComputedHash,
        };
        (_, RecordEnvelope request) = WriteBookStop(estate, pins);
        var draft = new RecordDraft("operator-request-close", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);
        var model = estate.Load();
        var registry = new ProviderRegistry();

        CutRendering? Render(RecordDraft judgment) => CutRendering.Render(model, judgment, null, _ => null, _ => [],
            effectReviews: new(registry, estate.Root, estate.Estate.Id));

        Assert.Null(Render(draft));
        var provider = new BookEffectReview(manuscript);
        Assert.True(registry.RegisterIfAbsent(provider));

        JsonElement rendered = Assert.IsType<CutRendering>(Render(draft)).Document;
        Assert.Contains(rendered.GetProperty("records").EnumerateArray(), record =>
            record.GetProperty("id").ValueEquals(estate.Estate.Id) && record.GetProperty("hash").ValueEquals(estate.Estate.ComputedHash));
        JsonElement file = Assert.Single(rendered.GetProperty("files").EnumerateArray());
        Assert.Equal("Paperback manuscript", file.GetProperty("name").GetString());
        Assert.Equal(hash, file.GetProperty("hash").GetString());

        using var service = EstateService.Open(estate.Root);
        service.Providers = registry;
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        string by = estate.OperatorId;
        CancellationToken token = TestContext.Current.CancellationToken;
        OperatorHeldItem unavailable = Assert.Single(service.OperatorActItems(by).Held, item => item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, unavailable.Hold);
        Assert.Empty(unavailable.Clears);

        provider.Disposition = new("Paperback edition", "Publish the approved edition.", "Cancel the prepared edition.");
        Assert.Equal(OperatorHeldItem.EffectReview,
            Assert.Single(service.OperatorActItems(by).Held, item => item.Subject.Id == request.Id).Hold);
        using (service.ForLocalSocketRequest())
        using (service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorHeldReview preview = Assert.IsType<OperatorHeldReview>((await service.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);
            Assert.Equal(hash, Assert.Single(preview.Rendering.GetProperty("files").EnumerateArray()).GetProperty("hash").GetString());
        }

        const string reconcile = "Observe the original paperback distribution.";
        provider.Disposition = new("Paperback edition", null, null, Reconcile: reconcile);
        OperatorHeldItem unsettled = Assert.Single(service.OperatorActItems(by).Held, item => item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectReconcile, unsettled.Hold);
        Assert.Equal(reconcile, unsettled.Clears);
        Assert.Null(unsettled.LocalPreviewAvailable);
        using (service.ForLocalSocketRequest())
        using (service.ForDeviceRequest(signer.Device, signer.PublicKey))
            Assert.Null((await service.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);
        Assert.Contains(reconcile, service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)).Problem?.Message, StringComparison.Ordinal);

        Assert.Null(Render(draft with { By = estate.BuilderId }));
        manuscript[0] = (byte)'t';
        Assert.Null(Render(draft));
    }

    [Fact]
    public void BookPreparationDriftDurablyInvalidatesApprovalAndTheReplacementDispatchConsumesItsApproval()
    {
        using var estate = new TestEstate(3);
        string by = estate.OperatorId;
        var original = new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood at the end of the road.");
        PaperbackEdition revised = original with { Manuscript = "The lighthouse stood at the end of the island." };
        var providers = new ProviderRegistry();
        var pack = new BookEffectReview
        {
            Disposition = new("Paperback edition", "Publish the approved edition.", "Cancel the prepared edition."),
        };
        Assert.True(providers.RegisterIfAbsent(pack));
        using var before = EstateService.Open(estate.Root);
        before.Providers = providers;
        using var signer = new WritePresenceSigner(estate, before, "desktop", charterPresence: null);
        JsonObject firstPins = Assert.IsType<JsonObject>(before.PreparePackEffect(pack.Action, original).Pins);
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(original.Manuscript)), firstPins["manuscript"]!.GetValue<string>());
        (RecordEnvelope firstStop, RecordEnvelope firstRequest) = WriteBookStop(estate, firstPins);
        RecordEnvelope firstApproval = ApproveBook(before, firstRequest, signer, original);
        Assert.Equal(firstApproval.Reference, before.CurrentOutwardStopApproval(before.Session.Load(), firstStop, by)?.Reference);

        EffectReviewPreparation fresh = before.PreparePackEffect(pack.Action, revised);
        JsonObject revisedPins = Assert.IsType<JsonObject>(fresh.Pins);
        Assert.False(EstateService.EffectPinsMatch(firstStop, revisedPins));
        Assert.Throws<ProviderRefusedException>(() =>
            before.DispatchReviewedEffect(firstStop, firstApproval.Reference, by, fresh, authorize => authorize(),
                () => Assert.Fail("Changed preparation reached dispatch.")));
        before.Dispose();

        using var restarted = EstateService.Open(estate.Root);
        restarted.Providers = providers;
        restarted.KeyStores = before.KeyStores;
        EstateModel afterRestart = restarted.Session.Load();
        RecordEnvelope invalidated = afterRestart.Latest(firstStop);
        Assert.Equal("known-failure", EstateModel.BodyString(invalidated, "status"));
        Assert.True(EffectReviewPolicy.ApprovalInvalidated(invalidated));
        Assert.Null(EstateModel.BodyString(invalidated, "dispatchedAt"));
        EffectReviewPreparation restored = restarted.PreparePackEffect(pack.Action, original);
        Assert.True(EstateService.EffectPinsMatch(firstStop, restored.Pins));
        Assert.Null(restarted.CurrentOutwardStopApproval(afterRestart, firstStop, by));
        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() =>
            restarted.DispatchReviewedEffect(firstStop, firstApproval.Reference, by, restored, authorize => authorize(),
                () => Assert.Fail("The invalidated approval reached dispatch.")));
        Assert.Contains("invalidated", refusal.Message, StringComparison.Ordinal);

        (RecordEnvelope replacement, RecordEnvelope request) = WriteBookStop(estate, revisedPins, firstStop);
        EffectReviewPreparation prepared = restarted.PreparePackEffect(pack.Action, revised);
        Assert.True(EstateService.EffectPinsMatch(replacement, prepared.Pins));
        JsonObject incomplete = prepared.Pins!.DeepClone().AsObject();
        Assert.True(incomplete.Remove("manuscript"));
        Assert.False(EstateService.EffectPinsMatch(replacement, incomplete));
        RecordEnvelope approval = ApproveBook(restarted, request, signer, revised);
        Assert.NotEqual(firstApproval.Reference, approval.Reference);

        int published = 0;
        restarted.DispatchReviewedEffect(replacement, approval.Reference, by, prepared, authorize =>
        {
            authorize();
            Assert.Equal("dispatched", EstateModel.BodyString(restarted.Session.Load().Latest(replacement), "status"));
            published++;
        }, RecordDispatch);

        Assert.Throws<ProviderRefusedException>(() =>
            restarted.DispatchReviewedEffect(replacement, approval.Reference, by, prepared, authorize => authorize(), RecordDispatch));
        Assert.Equal(1, published);

        void RecordDispatch()
        {
            JsonObject body = JsonNode.Parse(replacement.Body.GetRawText())!.AsObject();
            body["status"] = "dispatched";
            body["dispatchedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
            WriteOutcome recorded = restarted.NewRecord(new("operation", by, JsonSerializer.SerializeToElement(body), Supersedes: replacement.Id));
            Assert.True(recorded.Ok, recorded.Problem?.Message);
        }
    }

    private static (RecordEnvelope Stop, RecordEnvelope Request) WriteBookStop(TestEstate estate, JsonObject pins, RecordEnvelope? earlier = null)
    {
        string by = estate.OperatorId;
        const string identity = "evening-at-the-lighthouse:paperback";
        const string action = "Review the exact paperback manuscript.";
        var target = new JsonObject();
        EstateService.PinEffectReview(target, new(pins));
        if (earlier is not null) EffectStopIdentity.PinPredecessor(earlier, target);
        RecordEnvelope operation = estate.Add("operation", by, JsonSerializer.Serialize(new
        {
            provider = "book-distribution",
            action = "publish-book-edition",
            identity = earlier is null ? identity : EffectStopIdentity.Replacement(identity, earlier.Id),
            intent = "Publish the paperback edition.",
            status = "not-started",
            target,
            evidence = Array.Empty<object>(),
            exposure = new
            {
                verdict = "stop", code = "operation.exposure",
                facts = new[] { new { kind = "holds", name = "manuscript", source = "Paperback edition", state = "present" } },
            },
        }));
        RecordEnvelope request = estate.Add("operator-request", by, JsonSerializer.Serialize(new
        {
            to = by,
            askedBy = by,
            action,
            why = "The edition awaits the publisher's approval.",
            recommendation = "Review the edition and decide whether to proceed.",
            consequence = "Publication waits.",
            kind = "action",
            destination = "Book distribution",
            content = new[] { new { kind = "text", text = action, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(action)) } },
        }), operation.Reference);
        return (operation, request);
    }

    private static RecordEnvelope ApproveBook(EstateService service, RecordEnvelope request, WritePresenceSigner signer, PaperbackEdition edition)
    {
        service.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(signer.Device, device);
            using JsonDocument review = JsonDocument.Parse(rendering);
            JsonElement file = Assert.Single(review.RootElement.GetProperty("files").EnumerateArray());
            Assert.Equal(edition.Manuscript, file.GetProperty("text").GetString());
            return true;
        };
        WriteOutcome closed = service.OperatorRequestDone(request.Id, new(request.By, Expected: request.ComputedHash));
        Assert.True(closed.Ok, closed.Problem?.Message);
        RecordEnvelope approval = service.Session.Load().ById[closed.Written!.Id];
        Assert.NotNull(EstateModel.BodyString(approval, "renderedHash"));
        return approval;
    }

    private sealed record PaperbackEdition(RecordReference Charter, string Manuscript);

    private sealed class BookEffectReview(byte[]? manuscript = null) : IEffectReviewProvider, IEffectReviewPreparer<PaperbackEdition>
    {
        public string Action => "publish-book-edition";

        internal EffectReviewStop? Disposition { get; set; }

        public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) => Disposition;

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => new(null, "Review the edition with verified presence.");

        public EffectReviewPreparation Prepare(string home, string estate, PaperbackEdition request)
        {
            using var custody = Custody(home, estate);
            return new(new JsonObject
            {
                ["edition"] = "paperback",
                ["manuscript"] = custody.Put(Encoding.UTF8.GetBytes(request.Manuscript)),
                ["charter"] = request.Charter.Id,
                ["charterHash"] = request.Charter.Hash,
            });
        }

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging)
        {
            if (!judging) return EffectReviewMaterial.Empty;
            JsonElement pins = operation.Body.GetProperty("target");
            string hash = pins.GetProperty("manuscript").GetString()!;
            using var custody = Custody(home, estate);
            byte[]? bytes = manuscript ?? custody.Read(hash);
            return bytes is null ? new([], [], "The exact paperback manuscript is unavailable.")
                : new([new("estate", pins.GetProperty("charter").GetString()!, pins.GetProperty("charterHash").GetString())],
                    [new("Paperback manuscript", hash, bytes)]);
        }

        private static FileObjectStore Custody(string home, string estate) => new(Path.Combine(home, "estates", estate, "book-manuscripts"));
    }
}
