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
        Assert.Equal("custody-unavailable", Assert.Single(service.OperatorActItems(by).Held).Availability);
        Assert.Null((await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token)).ExactReview);
    }

    [Fact]
    public async Task LargePreparedMaterialSkipsWorkbenchCustodyAndUsesTheBoundedSignedExport()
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

        OperatorHeldItem list = Assert.Single(service.OperatorActItems(by).Held);
        Assert.Equal(0, pack.Reads);
        Assert.False(list.LocalPreviewAvailable);
        using var local = service.ForLocalSocketRequest();
        Assert.Null((await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token)).ExactReview);
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        Assert.Null((await service.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);
        Assert.Equal(0, pack.Reads);
        OperatorHeldReview export = Assert.IsType<OperatorHeldReview>(
            (await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token)).ExactReview);
        Assert.Equal(manuscript, Assert.Single(export.Rendering.GetProperty("files").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(1, pack.Reads);

        string hash = stop.Body.GetProperty("target").GetProperty("manuscript").GetString()!;
        string path = Path.Combine(service.Session.Home, "estates", estate.Estate.Id, "book-manuscripts", hash["sha256:".Length..]);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            file.SetLength(EffectReviewMaterialPins.MaximumCustodyBytes + 1);
        OperatorActListResponse oversized = await service.OperatorHeldReviewAsync(by, request.Id, complete: true, token);
        Assert.Null(oversized.ExactReview);
        Assert.Contains("custody material could not be verified", oversized.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal(2, pack.Reads);
    }
}
