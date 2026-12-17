// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using static Vericairn.BookFixture.BookEffectReview;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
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
        (RecordEnvelope operation, RecordEnvelope request) = WriteBookStop(estate, pins,
            new([estate.Estate.Reference], [new(ManuscriptLabel, hash, manuscript.Length)]));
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
        using (service.Session.HoldWriteLock())
            Assert.True(new EffectDispatchJournal(service.Session).RecordNeverDispatched(operation));
        string by = estate.OperatorId;
        CancellationToken token = TestContext.Current.CancellationToken;
        OperatorHeldItem unavailable = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, unavailable.Hold);
        Assert.Empty(unavailable.Clears);

        provider.Disposition = new("Paperback edition", "Publish the approved edition.", "Cancel the prepared edition.");
        Assert.Equal(OperatorHeldItem.EffectReview,
            Assert.Single(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == request.Id).Hold);
        using (service.ForLocalSocketRequest())
        using (service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorHeldReview preview = Assert.IsType<OperatorHeldReview>((await service.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);
            Assert.Equal(hash, Assert.Single(preview.Rendering.GetProperty("files").EnumerateArray()).GetProperty("hash").GetString());
        }

        const string reconcile = "Observe the original paperback distribution.";
        provider.Disposition = new("Paperback edition", null, null, Reconcile: reconcile);
        JsonObject dispatched = JsonNode.Parse(operation.Body.GetRawText())!.AsObject();
        dispatched["status"] = "dispatched";
        dispatched["dispatchedAt"] = RecordParser.FormatTimestamp(estate.Clock);
        estate.Add("operation", by, dispatched.ToJsonString(), operation.Subject, operation.Id);
        OperatorHeldItem unsettled = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == request.Id);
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InterruptedBookReplacementHidesTheOldRenderingUntilTheSharedLifecycleRecordsNewPins(bool approved, bool blockReplacement)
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
        CancellationToken token = TestContext.Current.CancellationToken;

        (RecordEnvelope? operation, Problem held) = HoldBook(before, by, pack.Action, original);
        Assert.Equal("operation.exposure", held.Code);
        RecordEnvelope firstStop = Assert.IsType<RecordEnvelope>(operation);
        RecordEnvelope firstRequest = RequestFor(before, firstStop);
        Assert.Equal(PaperbackIdentity, EffectStopIdentity.Base(firstStop));
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(original.Manuscript)),
            firstStop.Body.GetProperty("target").GetProperty("manuscript").GetString());
        OperatorActListResponse first = await Preview(before, firstRequest);
        Assert.Contains(original.Manuscript, Assert.IsType<OperatorHeldReview>(first.ExactReview).Rendering.GetRawText(), StringComparison.Ordinal);
        RecordEnvelope? approval = approved ? ApproveBook(before, firstRequest, signer, original) : null;
        Assert.Equal(approval?.Reference, before.CurrentOutwardStopApproval(before.Session.Load(), firstStop, by)?.Reference);
        Assert.Equal(approved ? OperatorHeldItem.EffectResume : OperatorHeldItem.EffectReview, Held(before, firstRequest).Hold);

        int interruptions = 0;
        before.BeforeValidatingRecords = records =>
        {
            if (!records.Any(record => record.Envelope is { Type: "operation" } candidate
                && (blockReplacement ? candidate.Supersedes is null
                    && EstateModel.BodyString(candidate, "identity") == EffectStopIdentity.Replacement(EffectStopIdentity.Base(firstStop), firstStop.Id)
                    : candidate.Supersedes == firstStop.Id))) return;

            interruptions++;
            throw new IOException("The signed effect record could not be stored.");
        };
        (RecordEnvelope? interrupted, Problem failed) = HoldBook(before, by, pack.Action, revised, firstStop);
        Assert.Null(interrupted);
        Assert.Equal("refused", failed.Code);
        Assert.Equal(1, interruptions);
        RecordEnvelope duringInterruption = before.Session.Load().Latest(firstStop);
        if (blockReplacement)
        {
            Assert.Equal("known-failure", EstateModel.BodyString(duringInterruption, "status"));
            Assert.True(EffectReviewPolicy.ApprovalInvalidated(duringInterruption));
        }
        else Assert.Equal(firstStop.Reference, duringInterruption.Reference);
        before.Dispose();

        using var restarted = EstateService.Open(estate.Root);
        restarted.Providers = providers;
        restarted.KeyStores = before.KeyStores;
        OperatorHeldItem blocked = Held(restarted, firstRequest);
        Assert.Equal(blockReplacement ? OperatorHeldItem.EffectReconcile : OperatorHeldItem.EffectUnavailable, blocked.Hold);
        Assert.Contains("invalidated", blocked.Reason, StringComparison.Ordinal);
        Assert.False(blocked.LocalPreviewAvailable ?? false);
        Assert.Null((await Preview(restarted, firstRequest)).ExactReview);
        Assert.Null(restarted.CurrentOutwardStopApproval(restarted.Session.Load(), firstStop, by));
        if (!approved)
            Assert.Contains("invalidated", restarted.OperatorRequestDone(firstRequest.Id, new(by, Expected: firstRequest.ComputedHash)).Problem!.Message,
                StringComparison.Ordinal);

        (RecordEnvelope? replacementRecord, Problem stillHeld) = HoldBook(restarted, by, pack.Action, revised, firstStop);
        Assert.Equal("operation.exposure", stillHeld.Code);
        RecordEnvelope replacement = Assert.IsType<RecordEnvelope>(replacementRecord);
        RecordEnvelope request = RequestFor(restarted, replacement);
        EstateModel model = restarted.Session.Load();
        RecordEnvelope invalidated = model.Latest(firstStop);
        Assert.Equal("known-failure", EstateModel.BodyString(invalidated, "status"));
        Assert.True(EffectReviewPolicy.ApprovalInvalidated(invalidated));
        Assert.Null(EstateModel.BodyString(invalidated, "dispatchedAt"));
        Assert.Equal(firstStop.Id, replacement.Body.GetProperty("target").GetProperty("effectPredecessor").GetString());
        Assert.Equal(firstStop.ComputedHash, replacement.Body.GetProperty("target").GetProperty("effectPredecessorHash").GetString());
        Assert.Equal(replacement.Reference, EffectStopIdentity.Latest(model, EffectStopIdentity.Base(firstStop), firstStop).Reference);
        Assert.Null((await Preview(restarted, firstRequest)).ExactReview);

        OperatorActListResponse fresh = await Preview(restarted, request);
        OperatorHeldReview latest = Assert.IsType<OperatorHeldReview>(fresh.ExactReview);
        Assert.Equal(replacement.ComputedHash, latest.Effect.Hash);
        Assert.Contains(revised.Manuscript, latest.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(original.Manuscript, latest.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.Null(restarted.CurrentOutwardStopApproval(model, replacement, by));
        RecordEnvelope replacementApproval = ApproveBook(restarted, request, signer, revised);
        Assert.NotEqual(approval?.Reference, replacementApproval.Reference);

        OperatorHeldItem Held(EstateService service, RecordEnvelope request) =>
            Assert.Single(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == request.Id);

        async Task<OperatorActListResponse> Preview(EstateService service, RecordEnvelope request)
        {
            using var local = service.ForLocalSocketRequest();
            using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
            return await service.OperatorHeldReviewAsync(by, request.Id, token);
        }
    }

    [Fact]
    public async Task PreparationRefusalBlocksAnOtherwiseActionableBookReview()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        service.Providers = new();
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        const string reason = "The publisher's exact edition is unavailable.";
        var pack = new BookEffectReview
        {
            Preparation = new(null, reason),
            ReadEmptyMaterial = true,
            Disposition = new("Paperback edition", "Publish the approved edition.", "Cancel the prepared edition."),
        };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        var edition = new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood at the end of the road.");
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(HoldBook(service, estate.OperatorId, pack.Action, edition).Operation);
        RecordEnvelope request = RequestFor(service, operation);
        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorActListResponse preview = await service.OperatorHeldReviewAsync(estate.OperatorId, request.Id,
            TestContext.Current.CancellationToken);
        Assert.Null(preview.ExactReview);
        OperatorHeldItem held = Assert.Single(service.OperatorActItems(estate.OperatorId, heldCommands: true).Held, item => item.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, held.Hold);
        Assert.Contains(reason, held.Reason, StringComparison.Ordinal);
        WriteOutcome close = service.OperatorRequestDone(request.Id, new(estate.OperatorId, Expected: request.ComputedHash));
        Assert.Contains(reason, close.Problem?.Message, StringComparison.Ordinal);

        var draft = new RecordDraft("operator-request-close", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);
        Assert.Null(CutRendering.Render(service.Session.Load(), draft, null, _ => null, _ => [],
            effectReviews: new(service.Providers, estate.Root, estate.Estate.Id)));
    }

    [Fact]
    public void InstalledPacksHaveAPublicHeldEffectProducer() =>
        Assert.Contains(typeof(EstateService).GetMethods(), method => method.IsPublic && method.IsGenericMethod
            && method.Name == nameof(EstateService.RecordHeldEffect));
    [Fact]
    public void PackPinsCannotOverwriteIntentAndLifecycleFields()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        service.Providers = new();
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var pack = new BookEffectReview
        {
            Preparation = new(new JsonObject
            {
                ["edition"] = "paperback",
                ["destination"] = "Unapproved destination",
                ["effectReview"] = "override",
                ["effectReviewProblem"] = "override",
                ["effectLineage"] = "replacement",
                ["operatorRecord"] = "override",
                ["identity"] = "override",
            }),
        };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        JsonObject intent = BookIntent(pack.Action);
        intent["target"]!["destination"] = "Book distribution";
        var edition = new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood at the end of the road.");
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(service.RecordHeldEffect(estate.OperatorId, null, intent,
            "Book distribution", edition).Operation);
        JsonElement target = operation.Body.GetProperty("target");
        Assert.Equal("paperback", target.GetProperty("edition").GetString());
        Assert.Equal("Book distribution", target.GetProperty("destination").GetString());
        Assert.Equal("required", target.GetProperty("effectReview").GetString());
        Assert.Equal("original", target.GetProperty("effectLineage").GetString());
        foreach (string field in new[] { "effectReviewProblem", "operatorRecord", "identity" })
            Assert.False(target.TryGetProperty(field, out _));
        Assert.Equal(PaperbackIdentity, EstateModel.BodyString(operation, "identity"));
    }

    private static (RecordEnvelope? Operation, Problem Problem) HoldBook(EstateService service, string by, string action,
        PaperbackEdition edition, RecordEnvelope? replacing = null) =>
        BookEffectReview.Hold(service, by, action, edition, replacing);

    private static RecordEnvelope RequestFor(EstateService service, RecordEnvelope operation) =>
        Assert.Single(service.Session.Load().Current("operator-request"), current => current.Subject == operation.Reference);

    [Fact]
    public void AHistoricalPackIdentityWithASeparatorNeedsSignedLinkEvidenceToBeAReplacement()
    {
        using var estate = new TestEstate(3);
        string by = estate.OperatorId;
        RecordEnvelope original = estate.Add("operation", by, BookIntent("publish-book-edition").ToJsonString());
        Assert.Equal(PaperbackIdentity, EffectStopIdentity.Base(original));
        using var service = EstateService.Open(estate.Root);
        Assert.True(service.CurrentUndispatchedEffect(service.Session.Load(), original));
    }

    private static (RecordEnvelope Stop, RecordEnvelope Request) WriteBookStop(TestEstate estate, JsonObject pins, EffectReviewInventory inventory)
    {
        string by = estate.OperatorId;
        const string action = "Review the exact paperback manuscript.";
        JsonObject intent = BookIntent("publish-book-edition");
        EstateService.PinEffectReview(intent["target"]!.AsObject(), new(pins) { Material = inventory },
            reviewedExit: "publish-paperback-edition");
        RecordEnvelope operation = estate.Add("operation", by, intent.ToJsonString());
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
}
