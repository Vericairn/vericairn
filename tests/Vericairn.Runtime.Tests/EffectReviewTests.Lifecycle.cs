// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedRequestWriteLeavesAPendingHoldThatThePublicProducerRepairs(bool replacement)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        var original = new PaperbackEdition(estate.Estate.Reference, "The light was dark.");
        var updated = original with { Manuscript = "The light shone across the water." };
        RecordEnvelope? predecessor = replacement
            ? Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action, original).Operation) : null;
        service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The request write was interrupted.");
        };

        var (operation, failure) = HoldBook(service, by, pack.Action, updated, predecessor);
        RecordEnvelope pending = Assert.IsType<RecordEnvelope>(operation);
        Assert.Contains("request is pending", failure.Message, StringComparison.Ordinal);
        EstateModel during = service.Session.Load();
        Assert.DoesNotContain(during.OfType("operator-request"), request => request.Subject == pending.Reference);
        if (predecessor is not null)
            Assert.Equal("known-failure", EstateModel.BodyString(during.Latest(predecessor), "status"));
        var (prematureReplacement, blocked) = HoldBook(service, by, pack.Action, original, pending);
        Assert.Null(prematureReplacement);
        Assert.Contains("request is pending", blocked.Message, StringComparison.Ordinal);

        using var reopened = EstateService.Open(estate.Root);
        reopened.Providers = service.Providers;
        reopened.KeyStores = service.KeyStores;
        OperatorHeldItem held = Assert.Single(reopened.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(pending.Id, held.Subject.Id);
        Assert.Equal("request-pending", held.Availability);
        Assert.Equal("guidance", held.NextStepKind);
        JsonElement exposure = Assert.Single(reopened.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(pending.Id, exposure.GetProperty("operation").GetProperty("id").GetString());
        Assert.Equal("request-pending", exposure.GetProperty("state").GetString());

        pack.BeforePrepare = () => throw new InvalidOperationException("A retry should repair the recorded request before preparing again.");
        var (same, stopped) = BookEffectReview.Hold(reopened, by, pack.Action, updated, predecessor, "Different distribution");
        Assert.Equal(pending.Reference, same?.Reference);
        Assert.Equal("operation.exposure", stopped.Code);
        RecordEnvelope repaired = RequestFor(reopened, pending);
        Assert.Equal("Book distribution", EstateModel.BodyString(repaired, "destination"));
        Assert.Equal(repaired.Id, Assert.Single(reopened.OperatorActItems(by, heldCommands: true).Held).Subject.Id);
        JsonElement repairedExposure = Assert.Single(reopened.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(repaired.Id, repairedExposure.GetProperty("request").GetProperty("id").GetString());
        Assert.Equal(replacement ? 2 : 1, reopened.Session.Load().OfType("operation").Count(item => item.Supersedes is null));
    }

    [Fact]
    public async Task CorruptBookCustodyIsBoundedAndReadOncePerPublicResponse()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        var edition = new PaperbackEdition(estate.Estate.Reference, "The night was clear.");
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action, edition).Operation);
        RecordEnvelope request = RequestFor(service, stop);
        string hash = stop.Body.GetProperty("target").GetProperty("manuscript").GetString()!;
        string path = Path.Combine(service.Session.Home, "estates", estate.Estate.Id, "book-manuscripts", hash["sha256:".Length..]);
        File.WriteAllText(path, "Corrupted fixture.");

        int reads = pack.Reads;
        OperatorHeldItem item = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(reads + 1, pack.Reads);
        Assert.Equal("custody-unavailable", item.Availability);
        Assert.Contains("custody material could not be verified", item.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(path, item.Reason, StringComparison.Ordinal);

        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        reads = pack.Reads;
        OperatorActListResponse preview = await service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken);
        Assert.Equal(reads + 1, pack.Reads);
        Assert.Null(preview.ExactReview);
        Assert.Contains("custody material could not be verified", preview.Problem?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(path, preview.Problem!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQualifiedPhoneCanPrepareAnExactBookJudgmentAndMustSubmitItsCurrentPins(bool replace)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var desktop = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        using var phone = new WritePresenceSigner(estate, service, "required", charterPresence: null, holdKey: false, standInAndroidTrust: true);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        var edition = new PaperbackEdition(estate.Estate.Reference, "The window faced the sea.");
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action, edition).Operation);
        RecordEnvelope request = RequestFor(service, stop);
        RecordPrepareResponse result;
        using (service.ForDeviceRequest(phone.Device, phone.PublicKey))
            result = service.PrepareRecord(new("operator-request-close", by,
                JsonSerializer.SerializeToElement(new { outcome = "done" }), $"{request.Type}:{request.Id}:{request.ComputedHash}"));
        Assert.True(result.Ok, result.Problem?.Message);
        RecordPrepared plan = Assert.IsType<RecordPrepared>(result.Prepared);
        Assert.Equal(phone.Device, plan.SigningDevice);
        Assert.Contains(edition.Manuscript, plan.CutRendering?.GetRawText(), StringComparison.Ordinal);
        string renderedHash = plan.Record.GetProperty("body").GetProperty("renderedHash").GetString()!;
        if (replace)
            Assert.NotNull(HoldBook(service, by, pack.Action, edition with { Manuscript = "The window faced the cliffs." }, stop).Operation);

        using var paired = service.ForDeviceRequest(phone.Device, phone.PublicKey);
        WriteOutcome judgment = service.NewSignedRecord(new(plan.Plan, phone.Sign(RecordSigning.Digest(plan.Hash))) { RenderedHash = renderedHash });
        if (replace)
        {
            Assert.Null(judgment.Written);
            Assert.Contains("replaced", judgment.Problem?.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.True(judgment.Ok, judgment.Problem?.Message);
            EstateModel model = service.Session.Load();
            Assert.Equal(renderedHash, EstateModel.BodyString(model.ById[judgment.Written!.Id], "renderedHash"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompetingRuntimeInvalidatesTheJudgmentBeforeItCanBeStored(bool interruptReplacement)
    {
        using var estate = new TestEstate(3);
        using var author = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, author, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(author);
        string by = estate.OperatorId;
        var edition = new PaperbackEdition(estate.Estate.Reference, "The door was blue.");
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(author, by, pack.Action, edition).Operation);
        RecordEnvelope request = RequestFor(author, stop);
        string otherHome = Path.Combine(Path.GetTempPath(), "book-replacement-" + Ulid.NewUlid().Value);
        try
        {
            using var replacement = EstateService.Open(estate.Root, null, otherHome);
            replacement.Providers = author.Providers;
            replacement.KeyStores = author.KeyStores;
            author.RenderedCutReview = (_, _) =>
            {
                if (interruptReplacement)
                {
                    replacement.BeforeValidatingRecords = records =>
                    {
                        if (records.Any(record => record.Envelope.Type == "operation" && record.Envelope.Supersedes is null))
                            throw new IOException("The replacement write was interrupted after invalidation.");
                    };
                    var interrupted = HoldBook(replacement, by, pack.Action, edition, stop);
                    Assert.Null(interrupted.Operation);
                    Assert.Equal("refused", interrupted.Problem.Code);
                    Assert.True(EffectReviewPolicy.ApprovalInvalidated(replacement.Session.Load().Latest(stop)));
                }
                else
                {
                    RecordEnvelope updated = Assert.IsType<RecordEnvelope>(
                        HoldBook(replacement, by, pack.Action, edition with { Manuscript = "The door was red." }, stop).Operation);
                    Assert.NotEqual(stop.Reference, updated.Reference);
                }
                return true;
            };

            WriteOutcome judgment = author.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash));
            Assert.Null(judgment.Written);
            Assert.Contains(interruptReplacement ? "invalidated" : "replaced", judgment.Problem?.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(author.Session.Load().OfType("operator-request-close"), close => close.Subject == request.Reference);
        }
        finally
        {
            if (Directory.Exists(otherHome)) Directory.Delete(otherHome, recursive: true);
        }
    }

    private static BookEffectReview InstallActionableBookPack(EstateService service)
    {
        service.Providers = new();
        var pack = new BookEffectReview { Disposition = new("Paperback edition", "Publish the edition.", "Cancel the edition.") };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        return pack;
    }
}
