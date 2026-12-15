// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

[Collection("stopped change session")]
public sealed class HeldPushReplacementTests
{
    [Fact]
    public async Task RetryingTheSamePushHeadHidesAnInterruptedRenderingAndBindsTheNewRange()
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        string by = fixture.Estate.OperatorId;
        ChangesPushRequest push = fixture.Push with { By = fixture.Estate.BuilderId };
        var service = fixture.Service;

        ChangeResponse first = service.ChangesPush(push);
        Assert.Equal("operation.exposure-unknown", first.Problem?.Code);
        RecordWritten original = Assert.IsType<RecordWritten>(first.Operation);
        RecordEnvelope originalRequest = RequestFor(original);
        using var signer = new WritePresenceSigner(fixture.Estate, service, "desktop", charterPresence: null);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Contains("Exact test push payload.", Assert.IsType<OperatorHeldReview>((await Preview(originalRequest)).ExactReview)
            .Rendering.GetRawText(), StringComparison.Ordinal);

        fixture.Adapter.TargetHead = Merged;
        fixture.Adapter.PreparedRemoteHead = Basis;
        fixture.Adapter.Outgoing = $"commit {Head}\nReplacement push material.\n";
        int interrupted = 0;
        service.BeforeValidatingRecords = records =>
        {
            if (!records.Any(record => record.Envelope.Type == "operation" && record.Envelope.Supersedes == original.Id)) return;

            interrupted++;
            throw new IOException("The signed invalidation could not be written.");
        };

        Assert.False(service.ChangesPush(push).Ok);
        Assert.Equal(1, interrupted);
        service.BeforeValidatingRecords = null;
        OperatorHeldItem invalidated = Assert.Single(service.OperatorActItems(by).Held, item => item.Subject.Id == originalRequest.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, invalidated.Hold);
        Assert.Contains("invalidated", invalidated.Reason, StringComparison.Ordinal);
        Assert.Null((await Preview(originalRequest)).ExactReview);

        ChangeResponse held = service.ChangesPush(push);
        Assert.Equal("operation.exposure-unknown", held.Problem?.Code);
        RecordWritten replacement = Assert.IsType<RecordWritten>(held.Operation);
        Assert.NotEqual(original.Id, replacement.Id);
        RecordEnvelope request = RequestFor(replacement);
        OperatorHeldReview preview = Assert.IsType<OperatorHeldReview>((await Preview(request)).ExactReview);
        Assert.Equal(replacement.Hash, preview.Effect.Hash);
        Assert.Contains("Replacement push material.", preview.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Exact test push payload.", preview.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(service.OperatorActItems(by).Held, item => item.Subject.Id == originalRequest.Id);
        Assert.Null((await Preview(originalRequest)).ExactReview);

        EstateModel model = service.Session.Load();
        RecordEnvelope prior = model.ById[original.Id];
        RecordEnvelope next = model.ById[replacement.Id];
        Assert.Equal(next.Reference, EffectStopIdentity.Latest(model, EffectStopIdentity.Base(prior), prior).Reference);
        Assert.Equal(Merged, next.Body.GetProperty("target").GetProperty("targetHead").GetString());
        Assert.Equal(Basis, next.Body.GetProperty("target").GetProperty("remoteHead").GetString());
        Assert.False(service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)).Ok);
        Assert.False(service.ChangesObserve(new(replacement.Id, by) { Resume = true }).Ok);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);

        RecordEnvelope RequestFor(RecordWritten operation) => Assert.Single(service.Session.Load().Current("operator-request"),
            request => request.Subject?.Id == operation.Id);

        async Task<OperatorActListResponse> Preview(RecordEnvelope request)
        {
            using var local = service.ForLocalSocketRequest();
            using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
            return await service.OperatorHeldReviewAsync(by, request.Id, token);
        }
    }
}
