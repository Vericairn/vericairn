// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    [Fact]
    public async Task AnUnrelatedRecordErrorKeepsTheVerifiedHoldVisibleWithoutReviewOrWrite()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = InstallActionableBookPack(service);
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(HoldBook(service, by, pack.Action,
            new PaperbackEdition(estate.Estate.Reference, "The night was clear.")).Operation);
        RecordEnvelope request = RequestFor(service, stop);
        estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = by, question = "Read the draft?", recommendation = "Read it.", consequence = "Work waits.", state = "open",
        }));
        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorActListResponse valid = service.OperatorActItems(by, heldCommands: true);
        OperatorActItem ready = Assert.Single(valid.Items);
        Assert.True(Assert.Single(valid.Held).LocalPreviewAvailable);
        int reads = pack.Reads;

        estate.Add("unknown-record", by, "{}");

        OperatorActListResponse listed = service.OperatorActItems(by, heldCommands: true);
        Assert.Equal("rejected", listed.Problem?.Code);
        Assert.Empty(listed.Items);
        OperatorHeldItem held = Assert.Single(listed.Held);
        Assert.Equal(new OperatorClosePin(request.Id, request.ComputedHash), held.Subject);
        Assert.Contains(stop.ComputedHash, held.Reason, StringComparison.Ordinal);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Equal("Resolve the estate's record errors and refresh the held items.", held.Clears);
        Assert.Null(held.LocalPreviewAvailable);
        Assert.Equal(reads, pack.Reads);

        OperatorActListResponse preview = await service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken);
        Assert.Equal("rejected", preview.Problem?.Code);
        Assert.Null(preview.ExactReview);
        Assert.Equal(reads, pack.Reads);
        OperatorActResponse written = service.OperatorAct(new(by, [ready.Choose()]), TestContext.Current.CancellationToken);
        Assert.NotNull(written.Problem);
        Assert.Empty(written.Written);
    }
}
