// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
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
        RecordEnvelope operation = estate.Add("operation", estate.OperatorId, JsonSerializer.Serialize(new
        {
            provider = "book-distribution",
            action = "publish-book-edition",
            identity = "evening-at-the-lighthouse:paperback",
            intent = "Publish the paperback edition.",
            status = "not-started",
            target = new { effectReview = "required", edition = "paperback", manuscript = hash, charter = estate.Estate.Id, charterHash = estate.Estate.ComputedHash },
            evidence = Array.Empty<object>(),
            exposure = new
            {
                verdict = "stop", code = "operation.exposure",
                facts = new[] { new { kind = "holds", name = "manuscript", source = "Paperback edition", state = "present" } },
            },
        }));

        const string action = "Review the exact paperback manuscript.";
        RecordEnvelope request = estate.Add("operator-request", estate.OperatorId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId,
            askedBy = estate.OperatorId,
            action,
            why = "The edition awaits the publisher's approval.",
            recommendation = "Review the edition and decide whether to proceed.",
            consequence = "Publication waits.",
            kind = "action",
            destination = "Book distribution",
            content = new[] { new { kind = "text", text = action, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(action)) } },
        }), operation.Reference);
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

    private sealed class BookEffectReview(byte[] manuscript) : IEffectReviewProvider
    {
        public string Action => "publish-book-edition";

        internal EffectReviewStop? Disposition { get; set; }

        public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) => Disposition;

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => new(null, "Review the edition with verified presence.");

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging)
        {
            if (!judging) return EffectReviewMaterial.Empty;
            JsonElement pins = operation.Body.GetProperty("target");
            return new([new("estate", pins.GetProperty("charter").GetString()!, pins.GetProperty("charterHash").GetString())],
                [new("Paperback manuscript", pins.GetProperty("manuscript").GetString()!, manuscript)]);
        }
    }
}
