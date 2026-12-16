// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    [Fact]
    public async Task ExactReviewRefusesADeviceRevokedDuringThePackRead()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action,
            new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood on the island.")).Operation);
        RecordEnvelope request = RequestFor(service, stop);
        using var writer = EstateService.Open(estate.Root);
        writer.KeyStores = service.KeyStores;
        pack.BeforeRead = () =>
        {
            pack.BeforeRead = null;
            WriteOutcome revocation = writer.DeviceRevoke(new(signer.Device, by, "Withdraw this device."));
            Assert.True(revocation.Ok, revocation.Problem?.Message);
        };

        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorActListResponse preview = await service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken);
        Assert.Equal("denied", preview.Problem?.Code);
        Assert.Null(preview.ExactReview);
        Assert.Equal(1, pack.Reads);
    }

    [Fact]
    public async Task AConsistentButDifferentFileSetCannotReplaceThePreparedInventory()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action,
            new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood on the island.")).Operation);
        RecordEnvelope request = RequestFor(service, stop);
        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.NotNull((await service.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);

        pack.ReadDifferentMaterial = true;
        Assert.Equal("custody-unavailable", Assert.Single(service.OperatorActItems(by, heldCommands: true).Held).Availability);
        Assert.Null((await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token)).ExactReview);
    }

    [Fact]
    public async Task DesktopOverflowAdvertisesAnExportOnlyAfterTheCompleteReadSucceeds()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        string manuscript = new('a', 512 * 1024 + 1);
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action,
            new PaperbackEdition(estate.Estate.Reference, manuscript)).Operation);
        RecordEnvelope request = RequestFor(service, stop);
        CancellationToken token = TestContext.Current.CancellationToken;

        using var local = service.ForLocalSocketRequest();
        OperatorHeldItem list;
        using (service.ForDeviceRequest(signer.Device, signer.PublicKey))
            list = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(1, pack.Reads);
        Assert.False(list.LocalPreviewAvailable);
        Assert.Contains("exceeds Workbench's preview limit", list.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("--review-request", list.Reason, StringComparison.Ordinal);
        Assert.Contains("--review-request " + request.Id, list.CompleteReviewCommand, StringComparison.Ordinal);
        Assert.Null((await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token)).ExactReview);
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorActListResponse preview = await service.OperatorHeldReviewAsync(by, request.Id, token);
        Assert.Null(preview.ExactReview);
        Assert.Contains("--review-request " + request.Id, preview.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal(2, pack.Reads);
        OperatorHeldReview export = Assert.IsType<OperatorHeldReview>(
            (await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token)).ExactReview);
        Assert.Equal(manuscript, Assert.Single(export.Rendering.GetProperty("files").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(3, pack.Reads);

        string hash = stop.Body.GetProperty("target").GetProperty("manuscript").GetString()!;
        string path = Path.Combine(service.Session.Home, "estates", estate.Estate.Id, "book-manuscripts", hash["sha256:".Length..]);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            file.SetLength(EffectReviewMaterialPins.MaximumCustodyBytes + 1);
        OperatorActListResponse oversized = await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token);
        Assert.Null(oversized.ExactReview);
        Assert.Contains("custody material could not be verified", oversized.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal(4, pack.Reads);
        OperatorHeldItem unavailable = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, unavailable.Hold);
        Assert.DoesNotContain("--review-request", unavailable.Reason, StringComparison.Ordinal);
        Assert.Null(unavailable.CompleteReviewCommand);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedExportRefusesOversizedInventoryOrEncodedDocumentWithoutAnAdvertisedCommand(bool encodedDocument)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        // JSON escapes each of these ASCII characters into six bytes.
        string manuscript = encodedDocument ? new('<', 6 * 1024 * 1024) : new('a', EffectReviewPolicy.MaximumCustodyBytes + 1);
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action,
            new PaperbackEdition(estate.Estate.Reference, manuscript)).Operation);
        RecordEnvelope request = RequestFor(service, stop);

        OperatorHeldItem item = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.Equal("export-too-large", item.Availability);
        Assert.Contains(stop.Id, item.Reason, StringComparison.Ordinal);
        Assert.Contains("signed export limit", item.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("--review-request", item.Reason, StringComparison.Ordinal);
        Assert.Null(item.CompleteReviewCommand);
        Assert.DoesNotContain("operator done", item.Clears, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(item.Clears));
        Assert.Equal(encodedDocument ? 1 : 0, pack.Reads);

        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorActListResponse export = await service.OperatorHeldReviewAsync(by, request.Id, complete: true, TestContext.Current.CancellationToken);
        Assert.Null(export.ExactReview);
        Assert.Contains("signed export limit", export.Problem?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--review-request", export.Problem?.Message, StringComparison.Ordinal);
    }
}
