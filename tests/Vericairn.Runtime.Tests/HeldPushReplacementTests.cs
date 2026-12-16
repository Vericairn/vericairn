// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class HeldPushReplacementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACheckedRetryRepairsOnlyTheCurrentOperationAfterTheRequestWriteWasInterrupted(bool replacing)
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        string by = fixture.Estate.BuilderId;
        var issuer = fixture.Estate.AdmitFileSigner();
        fixture.Estate.AdmitFileSigner(by, issuer);
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        ChangesPushRequest push = fixture.Push with { By = by };
        if (replacing)
        {
            Assert.NotNull(fixture.Service.ChangesPush(push).Operation);
            fixture.Adapter.Outgoing = $"commit {Head}\nThe replacement has a different retained patch.\n";
        }

        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The operator request write was interrupted.");
        };
        RecordWritten pinned = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        EstateModel interrupted = fixture.Service.Session.Load();
        RecordEnvelope original = interrupted.ById[pinned.Id];
        string? material = RunExposure.Text(original.Body.GetProperty("target"), EffectReviewPolicy.MaterialHashField);
        Assert.NotNull(material);
        Assert.Empty(interrupted.About(original.Id, "operator-request"));
        int inspections = fixture.Adapter.Inspections;

        using var retry = EstateService.Open(fixture.Service.Root);
        retry.Providers = fixture.Service.Providers;
        retry.KeyStores = fixture.Service.KeyStores;
        Assert.Equal(pinned, retry.ChangesPush(push).Operation);
        EstateModel repaired = retry.Session.Load();
        RecordEnvelope request = Assert.Single(repaired.About(original.Id, "operator-request"));
        Assert.Equal(original.Reference, request.Subject);
        Assert.Equal(material, RunExposure.Text(repaired.ById[pinned.Id].Body.GetProperty("target"), EffectReviewPolicy.MaterialHashField));
        Assert.Equal(replacing ? 2 : 1, repaired.OfType("operation").Count(operation => operation.Supersedes is null));
        Assert.Equal(inspections, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public async Task TheCurrentOperatorCanCancelWhenTheOriginalProducerHasLostAuthority()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        string by = fixture.RotateOperator();
        fixture.EndRepositoryWriteAuthority();
        ChangeResponse refused = fixture.Service.ChangesPush(fixture.Push);
        Assert.False(refused.Ok);
        Assert.Contains("repository-write authority", refused.Message, StringComparison.Ordinal);

        using var signer = fixture.DesktopSigner();
        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        string command = $"vericairn changes observe --operation {fixture.Operation.Id} --by {by} --cancel <reason>";
        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(fixture.Operation.Id, held.Subject.Id);
        Assert.Equal("command", held.NextStepKind);
        Assert.Equal(command, held.Clears);
        Assert.DoesNotContain(fixture.Request.Id, fixture.Service.Status().Json.GetRawText(), StringComparison.Ordinal);
        OperatorActListResponse preview = await fixture.Service.OperatorHeldReviewAsync(by, fixture.Request.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(preview.Problem);
        Assert.Null(preview.ExactReview);

        ChangeResponse canceled = fixture.Service.ChangesObserve(new(fixture.Operation.Id, by, "The request's author no longer has authority."));
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        Assert.Empty(fixture.Service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData("canceled", "canceled")]
    [InlineData("replacement", "not-started")]
    [InlineData("invalidation", "uncertain")]
    public void PushResponseUsesTheDispositionAfterAnotherRuntimeChangesItsHold(string transition, string status)
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        var service = fixture.Service;
        ChangesPushRequest push = fixture.Push with { By = fixture.Estate.BuilderId };
        var issuer = fixture.Estate.AdmitFileSigner();
        fixture.Estate.AdmitFileSigner(push.By, issuer);
        using var writer = EstateService.Open(service.Root);
        writer.Providers = service.Providers;
        writer.KeyStores = service.KeyStores;
        RecordEnvelope? current = null;

        service.BeforeHeldChangeResponse = original =>
        {
            if (transition == "canceled")
            {
                using var signer = new WritePresenceSigner(fixture.Estate, writer, "desktop", charterPresence: null);
                using var local = writer.ForLocalSocketRequest();
                using var device = writer.ForDeviceRequest(signer.Device, signer.PublicKey);
                ChangeResponse canceled = writer.ChangesObserve(new(original.Id, fixture.Estate.OperatorId, "Cancel the recorded hold."));
                Assert.True(canceled.Ok, canceled.Message);
                current = writer.Session.Load().ById[Assert.IsType<RecordWritten>(canceled.Operation).Id];
                return;
            }

            fixture.Adapter.Outgoing = $"commit {Head}\nA newer rendering.\n";
            if (transition == "invalidation")
                writer.BeforeValidatingRecords = records =>
                {
                    if (records.Any(record => record.Envelope is { Type: "operation", Supersedes: null }))
                        throw new IOException("The replacement operation could not be recorded.");
                };
            ChangeResponse replacement = writer.ChangesPush(push);
            EstateModel model = writer.Session.Load();
            current = transition == "replacement" ? model.ById[Assert.IsType<RecordWritten>(replacement.Operation).Id] : model.Latest(original);
            Assert.NotEqual(original.Id, current.Id);
        };

        ChangeResponse response = service.ChangesPush(push);
        RecordEnvelope verified = Assert.IsType<RecordEnvelope>(current);
        Assert.False(response.Ok);
        Assert.Equal(status, response.Status);
        Assert.Equal(verified.Id, response.Operation?.Id);
        Assert.Equal(verified.ComputedHash, response.Operation?.Hash);
        if (transition == "invalidation")
        {
            Assert.Contains("invalidated", response.Message, StringComparison.Ordinal);
            Assert.Contains("Retry the original preparation", response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Run Retry", response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", response.Message, StringComparison.Ordinal);
        }
        else
            Assert.Contains(transition == "canceled" ? "was canceled" : "Standalone pushes are held", response.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public void SoftwareChecksTheCompleteCustodyBudgetBeforeRetainingTheOutgoingPayload()
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        // The material fits by character count. Its UTF-8 bytes plus the receiving repository heading exceed the budget.
        fixture.Adapter.Outgoing = new('é', EffectReviewPolicy.MaximumCustodyBytes / 2);
        ChangeResponse held = fixture.Service.ChangesPush(fixture.Push);
        RecordEnvelope operation = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(held.Operation).Id];
        Assert.Contains("signed export limit", held.Message, StringComparison.Ordinal);
        Assert.False(operation.Body.GetProperty("target").TryGetProperty("effectReviewMaterialHash", out _));
        Assert.DoesNotContain("--review-request", held.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHistoricalStopKeepsThePossibleDispatchOfItsUnpinnedPredecessor(bool installedPack)
    {
        using var fixture = new Fixture(renderAndHold: true);
        var service = fixture.Service;
        service.Providers.Register(new ChangeHistory());
        string by = fixture.Estate.OperatorId;
        ChangeResponse old = service.ExerciseCheckedPush(fixture.Push);
        EstateModel model = service.Session.Load();
        RecordEnvelope legacy = model.ById[Assert.IsType<RecordWritten>(old.Operation).Id];
        RecordEnvelope attempt = Assert.Single(model.OfType("operation"), operation => operation.Supersedes is null
            && operation.Id != legacy.Id && EstateModel.BodyString(operation, "action") == "change-push");
        RecordEnvelope stoppedAttempt = model.Latest(attempt);
        Assert.Equal("known-failure", EstateModel.BodyString(stoppedAttempt, "status"));
        Assert.Empty(legacy.Body.GetProperty("evidence").EnumerateArray());
        Assert.False(legacy.Body.GetProperty("target").TryGetProperty("effectPredecessor", out _));
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), item => item.Subject == legacy.Reference);

        fixture.Estate.SetClock(DateTimeOffset.Parse(legacy.At, System.Globalization.CultureInfo.InvariantCulture));
        JsonObject body = JsonNode.Parse(stoppedAttempt.Body.GetRawText())!.AsObject();
        body["status"] = "uncertain";
        body["dispatchedAt"] = legacy.At;
        body["reconciliation"] = "The original receiver may have seen the attempted effect.";
        RecordEnvelope uncertain = fixture.Estate.Add("operation", by, body.ToJsonString(), attempt.Subject, supersedes: stoppedAttempt.Id);
        body["status"] = "known-failure";
        body.Remove("dispatchedAt");
        RecordEnvelope failure = fixture.Estate.Add("operation", by, body.ToJsonString(), attempt.Subject, supersedes: uncertain.Id);
        Assert.Equal(0, service.Validate().Errors);
        if (!installedPack)
        {
            service.Providers = new ProviderRegistry();
        }

        ChangeResponse observed = service.ChangesObserve(new(legacy.Id, by));
        Assert.Equal("uncertain", observed.Status);
        Assert.Contains("may have been handed off", observed.Message, StringComparison.Ordinal);
        ChangeResponse canceled = service.ChangesObserve(new(legacy.Id, by) { Cancel = "The old attempt failed." });
        Assert.False(canceled.Ok);
        Assert.Equal("uncertain", canceled.Status);
        Assert.Equal(OperatorHeldItem.EffectReconcile,
            Assert.Single(service.OperatorActItems(by, heldCommands: true).Held,
                item => item.Subject.Id == (installedPack ? request.Id : legacy.Id)).Hold);
        if (installedPack)
        {
            ChangeResponse retried = service.ChangesPush(fixture.Push);
            Assert.Equal(legacy.Id, retried.Operation?.Id);
            Assert.Equal("uncertain", retried.Status);
        }
        model = service.Session.Load();
        Assert.Equal(legacy.Reference, model.Latest(legacy).Reference);
        Assert.Equal(failure.Reference, model.Latest(attempt).Reference);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public async Task AHistoricalDispatchTimeStopForACarriedCommitGetsFreshExactPins()
    {
        using var fixture = new Fixture(renderAndHold: true);
        var service = fixture.Service;
        service.Providers.Register(new ChangeHistory());
        string by = fixture.Estate.OperatorId;
        ChangeResponse old = service.ExerciseCheckedPush(fixture.Push);
        Assert.Equal("operation.exposure", old.Problem?.Code);
        EstateModel prior = service.Session.Load();
        RecordEnvelope legacy = prior.ById[Assert.IsType<RecordWritten>(old.Operation).Id];
        RecordEnvelope attempt = Assert.Single(prior.OfType("operation"), operation => operation.Supersedes is null
            && operation.Id != legacy.Id && EstateModel.BodyString(operation, "action") == "change-push");
        string identity = EstateModel.BodyString(attempt, "identity")!;
        Assert.Equal("known-failure", EstateModel.BodyString(prior.Latest(attempt), "status"));
        Assert.Equal(identity + ":exposure:" + attempt.Id, EstateModel.BodyString(legacy, "identity"));
        Assert.False(legacy.Body.GetProperty("target").TryGetProperty("effectPredecessor", out _));
        Assert.False(legacy.Body.GetProperty("target").TryGetProperty("pushPayloadHash", out _));
        Assert.Contains(legacy.Body.GetProperty("exposure").GetProperty("facts").EnumerateArray(), fact =>
            fact.GetProperty("kind").ValueEquals("reads") && fact.GetProperty("source").GetString()!.Contains(Head, StringComparison.Ordinal));
        Assert.Equal(1, fixture.Adapter.Preparations);

        fixture.Adapter.Outgoing = $"commit {Head}\nThe replacement carries this exact patch.\n";
        ChangeResponse held = service.ChangesPush(fixture.Push);
        RecordWritten written = Assert.IsType<RecordWritten>(held.Operation);
        Assert.NotEqual(legacy.Id, written.Id);
        EstateModel model = service.Session.Load();
        RecordEnvelope current = model.ById[written.Id];
        var pins = current.Body.GetProperty("target");
        Assert.Equal(identity, pins.GetProperty("effectBaseIdentity").GetString());
        Assert.Equal(legacy.Id, pins.GetProperty("effectPredecessor").GetString());
        Assert.Equal(legacy.ComputedHash, pins.GetProperty("effectPredecessorHash").GetString());
        Assert.Equal(prior.Latest(attempt).Reference, model.Latest(attempt).Reference);
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), item => item.Subject == current.Reference);
        Assert.DoesNotContain(service.OperatorActItems(by, heldCommands: true).Held, item => model.ById[item.Subject.Id].Subject == legacy.Reference);
        using var signer = new WritePresenceSigner(fixture.Estate, service, "desktop", charterPresence: null);
        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorHeldReview preview = Assert.IsType<OperatorHeldReview>((await service.OperatorHeldReviewAsync(by, request.Id,
            TestContext.Current.CancellationToken)).ExactReview);
        Assert.Contains("The replacement carries this exact patch.", preview.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public async Task CanceledAttemptGetsANewVisibleHoldThatRefreshesAtTheSameHead()
    {
        using var fixture = new Fixture(renderAndHold: true);
        var service = fixture.Service;
        string by = fixture.Estate.OperatorId;
        ChangesPushRequest push = fixture.Push;
        RecordEnvelope product = service.Session.Load().ById[fixture.Product];
        ProductChangeDeclaration declaration = Assert.Single(ProductChanges.Read(product.Body)!);
        RecordEnvelope repository = service.Session.Load().ById[declaration.Repository];
        string identity = $"{declaration.Provider}:{repository.Id}:change-push:{push.Branch}:{push.Head}:{declaration.Hash[7..]}";
        var prior = new JsonObject
        {
            ["provider"] = declaration.Provider,
            ["action"] = "change-push",
            ["identity"] = identity,
            ["intent"] = "Push the pinned topic after checking it.",
            ["status"] = "not-started",
            ["target"] = new JsonObject
            {
                ["product"] = product.Id, ["productHash"] = product.ComputedHash,
                ["repository"] = repository.Id, ["repositoryHash"] = repository.ComputedHash,
                ["destination"] = "Example/widget", ["target"] = declaration.Target,
                ["head"] = push.Head, ["branch"] = push.Branch,
                ["declaration"] = declaration.Key, ["declarationHash"] = declaration.Hash,
            },
            ["requiredChecks"] = new JsonArray(declaration.RequiredChecks.Select(check => (JsonNode)check).ToArray()),
            ["evidence"] = new JsonArray(),
        };
        RecordEnvelope ordinary = fixture.Estate.Add("operation", by, prior.ToJsonString(), product.Reference);
        const string reconciliation = "The earlier attempt ended without sending anything.";
        prior["status"] = "canceled";
        prior["reconciliation"] = reconciliation;
        RecordEnvelope canceled = fixture.Estate.Add("operation", by, prior.ToJsonString(), product.Reference, supersedes: ordinary.Id);

        ChangeResponse held = service.ChangesPush(push with { Reconciliation = reconciliation });
        RecordWritten first = Assert.IsType<RecordWritten>(held.Operation);
        Assert.NotEqual(canceled.Id, first.Id);
        RecordEnvelope firstRequest = RequestFor(first);
        OperatorHeldItem firstItem = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == firstRequest.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, firstItem.Hold);
        using var signer = new WritePresenceSigner(fixture.Estate, service, "desktop", charterPresence: null);
        Assert.Contains("Exact test push payload.", (await Preview(firstRequest)).Rendering.GetRawText(), StringComparison.Ordinal);

        RecordEnvelope firstStop = service.Session.Load().ById[first.Id];
        var firstPins = firstStop.Body.GetProperty("target");
        Assert.Equal("after-settlement", firstPins.GetProperty("effectLineage").GetString());
        Assert.Equal(canceled.Id, firstPins.GetProperty("effectPredecessor").GetString());
        Assert.Equal(canceled.ComputedHash, firstPins.GetProperty("effectPredecessorHash").GetString());

        fixture.Adapter.Outgoing = $"commit {Head}\nRefreshed material after settlement.\n";
        ChangeResponse retried = service.ChangesPush(push);
        RecordWritten second = Assert.IsType<RecordWritten>(retried.Operation);
        Assert.NotEqual(first.Id, second.Id);
        RecordEnvelope secondRequest = RequestFor(second);
        Assert.DoesNotContain(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == firstRequest.Id);
        Assert.Contains("Refreshed material after settlement.", (await Preview(secondRequest)).Rendering.GetRawText(), StringComparison.Ordinal);
        EstateModel model = service.Session.Load();
        var secondPins = model.ById[second.Id].Body.GetProperty("target");
        Assert.Equal("replaces-hold", secondPins.GetProperty("effectLineage").GetString());
        Assert.Equal(first.Id, secondPins.GetProperty("effectPredecessor").GetString());
        Assert.Equal(first.Hash, secondPins.GetProperty("effectPredecessorHash").GetString());
        Assert.Equal(canceled.Reference, model.Latest(ordinary).Reference);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);

        RecordEnvelope RequestFor(RecordWritten operation) => Assert.Single(service.Session.Load().Current("operator-request"),
            request => request.Subject?.Id == operation.Id);

        async Task<OperatorHeldReview> Preview(RecordEnvelope request)
        {
            using var local = service.ForLocalSocketRequest();
            using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);
            return Assert.IsType<OperatorHeldReview>((await service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken)).ExactReview);
        }
    }

    [Fact]
    public async Task RetryingTheSamePushHeadHidesAnInterruptedRenderingAndBindsTheNewRange()
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Grant();
        string by = fixture.Estate.OperatorId;
        ChangesPushRequest push = fixture.Push with { By = fixture.Estate.BuilderId };
        var service = fixture.Service;
        var issuer = fixture.Estate.AdmitFileSigner();
        fixture.Estate.AdmitFileSigner(push.By, issuer);

        ChangeResponse first = service.ChangesPush(push);
        Assert.Equal("operation.exposure-unknown", first.Problem?.Code);
        RecordWritten original = Assert.IsType<RecordWritten>(first.Operation);
        RecordEnvelope originalRequest = RequestFor(original);
        using var signer = new WritePresenceSigner(fixture.Estate, service, "desktop", charterPresence: null, holdKey: false);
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
        OperatorHeldItem invalidated = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == originalRequest.Id);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, invalidated.Hold);
        Assert.Contains("invalidated", invalidated.Reason, StringComparison.Ordinal);
        Assert.Null((await Preview(originalRequest)).ExactReview);
        var status = service.Status().Json;
        var exposure = Assert.Single(status.GetProperty("exposureStops").EnumerateArray());
        var delivered = Assert.Single(status.GetProperty("operatorRequests").GetProperty("delivered").EnumerateArray());
        Assert.Equal("interrupted", exposure.GetProperty("state").GetString());
        Assert.Equal("interrupted", delivered.GetProperty("state").GetString());

        ChangeResponse held = service.ChangesPush(push);
        Assert.Equal("operation.exposure-unknown", held.Problem?.Code);
        RecordWritten replacement = Assert.IsType<RecordWritten>(held.Operation);
        Assert.NotEqual(original.Id, replacement.Id);
        RecordEnvelope request = RequestFor(replacement);
        OperatorHeldReview preview = Assert.IsType<OperatorHeldReview>((await Preview(request)).ExactReview);
        Assert.Equal(replacement.Hash, preview.Effect.Hash);
        Assert.Contains("Replacement push material.", preview.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Exact test push payload.", preview.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == originalRequest.Id);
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
