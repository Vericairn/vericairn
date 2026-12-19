// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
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

    [Theory]
    [InlineData(false, "provider-removed")]
    [InlineData(false, "declaration-changed")]
    [InlineData(true, "provider-removed")]
    [InlineData(true, "declaration-changed")]
    public void AnIdenticalRetryRepairsTheStoredRequestBeforeCheckingLivePreparationPrerequisites(bool replacing, string change)
    {
        using var fixture = new ChangesFlowTests.Fixture(renderAndHold: true);
        fixture.Grant();
        string by = fixture.Estate.BuilderId;
        var issuer = fixture.Estate.AdmitFileSigner();
        fixture.Estate.AdmitFileSigner(by, issuer);
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        ChangesPushRequest push = fixture.Push with { By = by };
        if (replacing)
        {
            Assert.NotNull(fixture.Service.ChangesPush(push).Operation);
            fixture.Adapter.Outgoing = $"commit {ChangesFlowTests.Head}\nThe replacement has a different retained patch.\n";
        }
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The operator request write was interrupted.");
        };
        RecordWritten pinned = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        fixture.Service.BeforeValidatingRecords = null;
        EstateModel interrupted = fixture.Service.Session.Load();
        RecordEnvelope stored = interrupted.ById[pinned.Id];
        Assert.Empty(interrupted.About(stored.Id, "operator-request"));
        int inspections = fixture.Adapter.Inspections;
        int operations = interrupted.OfType("operation").Count();

        using var retry = EstateService.Open(fixture.Service.Root);
        retry.KeyStores = fixture.Service.KeyStores;
        if (change == "provider-removed")
        {
            // The host keeps the push policy but no longer supplies the declared pull-request provider.
            retry.Providers = new ProviderRegistry { PushAdapter = fixture.Service.Providers.PushAdapter };
            SoftwareEffectReviews.Register(retry.Providers);
        }
        else
        {
            retry.Providers = fixture.Service.Providers;
            RecordEnvelope product = interrupted.ById[push.Product];
            JsonObject body = JsonNode.Parse(product.Body.GetRawText())!.AsObject();
            body["changes"]!["target"] = "new-target";
            WriteOutcome revised = retry.NewRecord(new("product", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(body),
                Supersedes: product.Id));
            Assert.True(revised.Ok, revised.Problem?.Message);
        }

        ChangeResponse repaired = retry.ChangesPush(push);
        Assert.Equal(pinned, repaired.Operation);
        EstateModel after = retry.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        RecordEnvelope request = Assert.Single(after.About(stored.Id, "operator-request"));
        Assert.Equal(stored.Reference, request.Subject);
        Assert.Equal(by, request.By);
        Assert.Equal(by, EstateModel.BodyString(request, "askedBy"));
        Assert.Equal(operations, after.OfType("operation").Count());
        Assert.Equal(inspections, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    private sealed class HistoricalPushDeclaration : IEffectReviewProvider
    {
        public string Action => "change-push";

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
            EffectReviewMaterial.Empty;
    }
}
