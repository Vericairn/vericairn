// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>Recovery discovery and the locked recovery writers share one declaration preflight.</summary>
public sealed class HeldRecoveryPreflightTests
{
    [Theory]
    [InlineData("first-request")]
    [InlineData("marker-only")]
    public void ConflictingHistoricalDeclarationsWithholdRecoveryAndNameTheConflict(string boundary)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: boundary == "first-request");
        if (boundary == "marker-only") fixture.InterruptReplacement(afterSignedInvalidation: false);
        fixture.EndRepositoryWriteAuthority();

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        string by = fixture.Resume.By;
        Assert.NotNull(Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held).RecoveryCommand);

        // The host keeps the active Software policy while two distinct historical declarations claim the same action.
        runtime.Providers.RegisterHistoricalEffectReview(new HistoricalPushDeclaration());
        runtime.Providers.RegisterHistoricalEffectReview(new HistoricalPushDeclaration());
        Assert.NotNull(runtime.Providers.EffectHold("change-push"));
        Assert.True(runtime.Providers.HasEffectReviewConflict(fixture.Operation));

        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Null(held.RecoveryCommand);
        Assert.Contains(EffectReviewPolicy.ConflictingDeclarationsMessage, held.Reason, StringComparison.Ordinal);
        Assert.Contains(EffectReviewPolicy.ConflictingDeclarationsMessage, Assert.Single(runtime.OperatorActItems(by).Held).Reason,
            StringComparison.Ordinal);

        EstateModel before = runtime.Session.Load();
        int inspections = fixture.Inspections;
        ChangeResponse refused = runtime.ChangesPush(new("", "", "", by) { Recover = fixture.Operation.Id });
        Assert.False(refused.Ok);
        Assert.Contains(EffectReviewPolicy.ConflictingDeclarationsMessage, refused.Message, StringComparison.Ordinal);
        Assert.Equal(inspections, fixture.Inspections);
        EstateModel after = runtime.Session.Load();
        Assert.Equal(before.Records.Count, after.Records.Count);
        Assert.Equal(0, fixture.Pushes);
    }

    private sealed class HistoricalPushDeclaration : IEffectReviewProvider
    {
        public string Action => "change-push";

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
            EffectReviewMaterial.Empty;
    }
}
