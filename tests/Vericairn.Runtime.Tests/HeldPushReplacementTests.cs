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
    public void TheOriginalOperatorCanRecoverTheRequestForACountedUnsignedHold(bool delegated)
    {
        using var fixture = new Fixture(renderAndHold: true);
        string by = delegated ? fixture.Estate.Add("principal", fixture.Estate.OperatorId,
            """{"kind":"human","name":"Delegated Operator","roles":["operator"]}""").Id : fixture.Push.By;
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The operator request could not be stored.");
        };
        RecordWritten written = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(fixture.Push with { By = by }).Operation);
        EstateModel interrupted = fixture.Service.Session.Load();
        RecordEnvelope stop = interrupted.ById[written.Id];
        Assert.True(interrupted.Counts(stop));
        Assert.False(stop.HasSignatures);
        Assert.Empty(interrupted.About(stop.Id, "operator-request"));
        int inspections = fixture.Adapter.Inspections;

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = new WritePresenceSigner(fixture.Estate, runtime, "desktop", charterPresence: null, desktopPrincipal: by);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        Assert.Equal(by, stop.By);
        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal($"vericairn changes push --recover {stop.Id} --by {by}", held.RecoveryCommand);
        Assert.Null(Assert.Single(runtime.OperatorActItems(by).Held).RecoveryCommand);

        ChangeResponse recovered = runtime.ChangesPush(new("", "", "", by) { Recover = stop.Id });
        Assert.Equal(written, recovered.Operation);
        EstateModel completed = runtime.Session.Load();
        RecordEnvelope request = Assert.Single(completed.About(stop.Id, "operator-request"));
        Assert.Equal(stop.Reference, request.Subject);
        Assert.Equal(by, request.By);
        Assert.Equal(fixture.Estate.OperatorId, EstateModel.BodyString(request, "to"));
        Assert.Equal(signer.Device, Assert.Single(request.Signatures).Device);
        Assert.Equal(inspections, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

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

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        string command = $"vericairn changes observe --operation {fixture.Operation.Id} --by {by} --cancel <reason>";
        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(fixture.Operation.Id, held.Subject.Id);
        Assert.Equal("command", held.NextStepKind);
        Assert.Equal(command, held.Clears);
        Assert.DoesNotContain(fixture.Request.Id, runtime.Status().Json.GetRawText(), StringComparison.Ordinal);
        OperatorActListResponse preview = await runtime.OperatorHeldReviewAsync(by, fixture.Request.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(preview.Problem);
        Assert.Null(preview.ExactReview);

        ChangeResponse canceled = runtime.ChangesObserve(new(fixture.Operation.Id, by, "The request's author no longer has authority."));
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        Assert.Empty(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public async Task TheCurrentOperatorCanFinishTheExactInterruptedReplacementAfterProducerAuthorityEnds()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        string by = fixture.RotateOperator();
        fixture.InterruptReplacement();
        fixture.EndRepositoryWriteAuthority();
        fixture.LoseReviewMaterial(corrupt: false);
        EstateModel before = fixture.Service.Session.Load();
        RecordEnvelope invalidated = before.Latest(fixture.Operation);
        Assert.True(EffectReviewPolicy.ApprovalInvalidated(invalidated));
        Assert.True(SignatureChecks.IsAuthentic(before, invalidated));
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(fixture.Push).Message, StringComparison.Ordinal);

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Null((await runtime.OperatorHeldReviewAsync(by, fixture.Request.Id, token)).ExactReview);

        ChangeResponse resumed = runtime.ChangesPush(fixture.Push with { By = by });
        RecordWritten written = Assert.IsType<RecordWritten>(resumed.Operation);
        Assert.NotEqual(invalidated.Id, written.Id);
        Assert.Equal("not-started", resumed.Status);
        EstateModel stored = runtime.Session.Load();
        RecordEnvelope replacement = stored.ById[written.Id];
        Assert.Equal(by, replacement.By);
        Assert.Equal(signer.Device, Assert.Single(replacement.Signatures).Device);
        Assert.Equal(invalidated.Reference, stored.Latest(fixture.Operation).Reference);
        Assert.Equal(fixture.Operation.Id, RunExposure.Text(replacement.Body.GetProperty("target"), EffectReviewPolicy.PredecessorField));
        Assert.Equal(fixture.Operation.ComputedHash, RunExposure.Text(replacement.Body.GetProperty("target"), EffectReviewPolicy.PredecessorHashField));
        RecordEnvelope request = Assert.Single(stored.Current("operator-request"), item => item.Subject == replacement.Reference);
        Assert.Equal(fixture.Push.By, EstateModel.BodyString(request, "askedBy"));
        Assert.NotEqual(fixture.Push.By, by);
        Assert.Equal(by, request.By);
        Assert.Equal(signer.Device, Assert.Single(request.Signatures).Device);
        Assert.Equal(by, EstateModel.BodyString(request, "to"));
        Assert.Equal(fixture.Request.Reference, stored.Latest(fixture.Request).Reference);
        OperatorHeldReview preview = Assert.IsType<OperatorHeldReview>((await runtime.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);
        Assert.Contains("The replacement rendering has a new patch.", preview.Rendering.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedRepreparationNamesAnUnavailableProviderOrChangedRepositoryDeclaration(bool providerMissing)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        fixture.InterruptReplacement(afterSignedInvalidation: false);
        if (!providerMissing) fixture.ChangeRepositoryDeclaration();

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = providerMissing ? new ProviderRegistry() : fixture.Service.Providers;
        if (providerMissing)
        {
            runtime.Providers.PushAdapter = fixture.Service.Providers.PushAdapter;
            Vericairn.Packs.Software.SoftwareEffectReviews.Register(runtime.Providers);
        }
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        string by = fixture.Resume.By;

        string reason = providerMissing ? "provider is unavailable" : "repository declaration changed";
        OperatorHeldItem held = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Null(held.RecoveryCommand);
        Assert.Contains(reason, held.Reason, StringComparison.Ordinal);
        Assert.Null(Assert.Single(runtime.OperatorActItems(by).Held).RecoveryCommand);

        int inspections = fixture.Inspections;
        ChangeResponse refused = runtime.ChangesPush(new("", "", "", by) { Recover = fixture.Operation.Id });
        Assert.False(refused.Ok);
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        Assert.Equal(inspections, fixture.Inspections);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData("first-request")]
    [InlineData("replacement-request")]
    [InlineData("marker-only")]
    public async Task TheCurrentOperatorRecoversAnInterruptedHoldWithoutTheFormerProducer(string boundary)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: boundary == "first-request");
        bool markerOnly = boundary == "marker-only";
        RecordEnvelope stopped = boundary == "replacement-request" ? fixture.InterruptReplacementRequest() : fixture.Operation;
        if (markerOnly) fixture.InterruptReplacement(afterSignedInvalidation: false);
        fixture.EndRepositoryWriteAuthority();
        EstateModel interrupted = fixture.Service.Session.Load();
        if (!markerOnly)
            Assert.Empty(interrupted.About(stopped.Id, "operator-request"));
        else
            Assert.Equal(stopped.Reference, interrupted.Latest(stopped).Reference);
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(fixture.Push).Message, StringComparison.Ordinal);
        int inspections = fixture.Inspections;

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        string by = fixture.Resume.By;
        Assert.NotEqual(stopped.By, by);
        OperatorHeldItem before = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        OperatorHeldItem displayOnly = Assert.Single(runtime.OperatorActItems(by).Held);

        ChangeResponse recovered = runtime.ChangesPush(fixture.Push with { By = by });
        Assert.Equal("not-started", recovered.Status);
        RecordWritten written = Assert.IsType<RecordWritten>(recovered.Operation);
        EstateModel stored = runtime.Session.Load();
        RecordEnvelope operation = stored.ById[written.Id];
        if (markerOnly)
        {
            Assert.NotEqual(stopped.Id, operation.Id);
            RecordEnvelope invalidation = stored.Latest(stopped);
            Assert.Equal(by, invalidation.By);
            Assert.True(EffectReviewPolicy.ApprovalInvalidated(invalidation));
            Assert.Equal(stopped.Id, RunExposure.Text(operation.Body.GetProperty("target"), EffectReviewPolicy.PredecessorField));
            Assert.Equal(stopped.ComputedHash, RunExposure.Text(operation.Body.GetProperty("target"), EffectReviewPolicy.PredecessorHashField));
            Assert.Equal(fixture.Request.Reference, stored.ById[fixture.Request.Id].Reference);
            Assert.Equal(fixture.Push.By, fixture.Request.By);
        }
        else
        {
            Assert.Equal(stopped.Reference, operation.Reference);
            Assert.Equal(inspections, fixture.Inspections);
        }

        RecordEnvelope request = Assert.Single(stored.About(operation.Id, "operator-request"));
        Assert.Equal(operation.Reference, request.Subject);
        // The requester stays the original producer through the verified lineage. The recovering operator authors and signs the
        // request (and, for a marker-only interruption, the replacement) and is its current audience.
        Assert.Equal(fixture.Push.By, EstateModel.BodyString(request, "askedBy"));
        Assert.NotEqual(fixture.Push.By, by);
        Assert.Equal(by, request.By);
        Assert.Equal(by, EstateModel.BodyString(request, "to"));
        Assert.Equal(signer.Device, Assert.Single(request.Signatures).Device);
        Assert.Equal(markerOnly ? by : fixture.Push.By, operation.By);
        if (markerOnly) Assert.Equal(signer.Device, Assert.Single(operation.Signatures).Device);
        Assert.True(SignatureChecks.IsAuthentic(stored, request));
        Assert.Equal(RunExposure.Text(operation.Body.GetProperty("target"), EffectReviewPolicy.RequestDestinationField),
            EstateModel.BodyString(request, "destination"));
        Assert.Equal(stopped.Reference, stored.ById[stopped.Id].Reference);
        CancellationToken token = TestContext.Current.CancellationToken;
        OperatorHeldReview review = Assert.IsType<OperatorHeldReview>((await runtime.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);
        Assert.Equal(operation.ComputedHash, review.Effect.Hash);

        int completedInspections = fixture.Inspections;
        ChangeResponse repeat = runtime.ChangesPush(new("", "", "", by) { Recover = stopped.Id });
        Assert.Equal(written, repeat.Operation);
        Assert.Equal(completedInspections, fixture.Inspections);
        Assert.Single(runtime.Session.Load().About(operation.Id, "operator-request"));
        Assert.Equal($"vericairn changes push --recover {stopped.Id} --by {by}", before.RecoveryCommand);
        Assert.Null(displayOnly.RecoveryCommand);
        Assert.Equal(before.Reason, displayOnly.Reason);
        Assert.Null(Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held).RecoveryCommand);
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
        (RecordEnvelope ordinary, RecordEnvelope canceled) = CancelOrdinaryAttempt(fixture);

        ChangeResponse held = service.ChangesPush(push with { Reconciliation = ReconciledNonDispatch });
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

        // A restored history may retain the signed records while missing the original runtime's receipt.
        // Even a second-generation successor then stays visible for reconciliation, without preview or cancellation.
        LoseCancellationReceipt(service, canceled);
        using var restored = EstateService.Open(service.Root);
        restored.Providers = service.Providers;
        using var restoredLocal = restored.ForLocalSocketRequest();
        using var restoredDevice = restored.ForDeviceRequest(signer.Device, signer.PublicKey);
        OperatorHeldItem unverified = Assert.Single(restored.OperatorActItems(by, heldCommands: true).Held,
            item => item.Subject.Id == secondRequest.Id);
        Assert.Equal(OperatorHeldItem.EffectReconcile, unverified.Hold);
        Assert.Contains("cancellation could not be verified", unverified.Reason, StringComparison.Ordinal);
        Assert.Null((await restored.OperatorHeldReviewAsync(by, secondRequest.Id, TestContext.Current.CancellationToken)).ExactReview);
        ChangeResponse blocked = restored.ChangesObserve(new(second.Id, by, "The earlier cancellation is missing its receipt."));
        Assert.Equal("uncertain", blocked.Status);
        Assert.False(blocked.Ok);
        Assert.Contains("cancellation could not be verified", blocked.Message, StringComparison.Ordinal);
        Assert.Equal(second.Id, restored.ChangesPush(push).Operation?.Id);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewHoldDoesNotFollowAnUnverifiedCancellation(bool changedHead)
    {
        using var fixture = new Fixture(renderAndHold: true);
        EstateService service = fixture.Service;
        (RecordEnvelope ordinary, RecordEnvelope canceled) = CancelOrdinaryAttempt(fixture);
        LoseCancellationReceipt(service, canceled);
        ChangeResponse refused = service.ChangesPush(fixture.Push with
        {
            Head = changedHead ? Merged : fixture.Push.Head,
            Reconciliation = ReconciledNonDispatch,
        });
        Assert.Equal("uncertain", refused.Status);
        Assert.Equal(canceled.Id, refused.Operation?.Id);
        Assert.Contains("cancellation could not be verified", refused.Message, StringComparison.Ordinal);
        Assert.Single(service.Session.Load().OfType("operation"), operation => operation.Supersedes is null);
        Assert.Equal(ordinary.Reference, service.Session.Load().ById[ordinary.Id].Reference);
        Assert.Equal(0, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AnAuthoredPredecessorNeedsTheJournalForItsExactAttempt(bool canceled, bool differentAttempt)
    {
        using var fixture = new Fixture(renderAndHold: true);
        EstateService service = fixture.Service;
        (RecordEnvelope ordinary, RecordEnvelope cancellation) = CancelOrdinaryAttempt(fixture, cancel: canceled);
        Assert.True(SignatureChecks.IsAuthentic(service.Session.Load(), cancellation));
        Assert.NotNull(ExposureWriteReceipts.Read(service.Session.Home, service.Session.Manifest.Estate, cancellation));
        ChangeResponse held = service.ChangesPush(fixture.Push with { Reconciliation = ReconciledNonDispatch });
        string stop = Assert.IsType<RecordWritten>(held.Operation).Id;
        Assert.NotEqual(cancellation.Id, stop);

        string journal = Path.Combine(Path.GetDirectoryName(service.Session.Live.Path)!, "effect-dispatch", "held-" + ordinary.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        if (differentAttempt)
            File.WriteAllText(journal, cancellation.ComputedHash);
        else
            File.Delete(journal);
        using var restored = EstateService.Open(service.Root);
        restored.Providers = service.Providers;
        Assert.NotNull(ExposureWriteReceipts.Read(restored.Session.Home, restored.Session.Manifest.Estate, cancellation));
        RecordEnvelope request = Assert.Single(service.Session.Load().Current("operator-request"), candidate => candidate.Subject?.Id == stop);
        OperatorHeldItem item = Assert.Single(restored.OperatorActItems(fixture.Estate.OperatorId, heldCommands: true).Held,
            candidate => candidate.Subject.Id == request.Id);
        Assert.Equal(OperatorHeldItem.EffectReconcile, item.Hold);
        Assert.Contains(canceled ? "cancellation could not be verified" : "outcome could not be verified", item.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("--cancel", item.Clears, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    private const string ReconciledNonDispatch = "The earlier attempt ended without sending anything.";

    private static (RecordEnvelope Ordinary, RecordEnvelope Canceled) CancelOrdinaryAttempt(Fixture fixture, bool cancel = true)
    {
        EstateService service = fixture.Service;
        string by = fixture.Estate.OperatorId;
        fixture.Estate.AdmitFileSigner();
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        fixture.Adapter.BeforePrepare = () => throw new ProviderRefusedException("The fixture stopped before the provider handoff.");
        ChangeResponse failed;
        try { failed = service.ExerciseCheckedPush(fixture.Push); }
        finally { fixture.Adapter.BeforePrepare = null; }
        Assert.Equal("known-failure", failed.Status);
        RecordEnvelope ordinary = Assert.Single(service.Session.Load().OfType("operation"), operation => operation.Supersedes is null);
        if (!cancel) return (ordinary, service.Session.Load().Latest(ordinary));
        ChangeResponse canceled = service.ChangesObserve(new(ordinary.Id, by, ReconciledNonDispatch));
        Assert.True(canceled.Ok, canceled.Message);
        RecordEnvelope cancellation = service.Session.Load().ById[Assert.IsType<RecordWritten>(canceled.Operation).Id];
        Assert.NotNull(ExposureWriteReceipts.Read(service.Session.Home, service.Session.Manifest.Estate, cancellation));
        return (ordinary, cancellation);
    }

    private static void LoseCancellationReceipt(EstateService runtime, RecordEnvelope cancellation)
    {
        string path = Assert.IsType<string>(ExposureReceiptFiles.PathFor(runtime.Session.Home, runtime.Session.Manifest.Estate, cancellation));
        Assert.True(File.Exists(path));
        File.Delete(path);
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
