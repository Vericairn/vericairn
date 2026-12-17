// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class HeldOperatorRequestProjectionTests
{
    [Fact]
    public void TheOperatorActionListShowsTheHeldRequestWithNoApproval()
    {
        using var fixture = new StoppedChangeFixture();
        OperatorActionsResponse actions = fixture.Service.OperatorActions();

        JsonElement item = Assert.Single(actions.Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "operator-request");
        Assert.Equal("operator-request:" + fixture.Request.Id, item.GetProperty("id").GetString());
        Assert.Empty(item.GetProperty("commands").EnumerateArray());
        AssertHeld(item, actions.Text);
    }

    [Fact]
    public void TheEstateStatusShowsTheHeldRequestWithNoApproval()
    {
        using var fixture = new StoppedChangeFixture();
        StatusResponse status = fixture.Service.Status();

        JsonElement item = Assert.Single(status.Json.GetProperty("operatorRequests").GetProperty("delivered").EnumerateArray());
        Assert.Equal(fixture.Request.Id, item.GetProperty("revision").GetString());
        AssertHeld(item, status.Text);
    }

    [Fact]
    public void TheOperatorRequestQueueShowsTheHeldRequestWithNoApproval()
    {
        using var fixture = new StoppedChangeFixture();
        OperatorRequestsResponse requests = fixture.Service.OperatorRequests();

        JsonElement item = Assert.Single(requests.Json.GetProperty("delivered").EnumerateArray());
        Assert.Equal(fixture.Request.Id, item.GetProperty("revision").GetString());
        AssertHeld(item, requests.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASignedDelegatedOperatorsDefaultActListingShowsEveryHeldEffect(bool requestRecorded)
    {
        using var fixture = new ChangesFlowTests.Fixture(renderAndHold: true);
        fixture.Grant();
        string delegated = fixture.Estate.Add("principal", fixture.Estate.OperatorId,
            """{"kind":"human","name":"Delegated Operator","roles":["operator"]}""").Id;
        if (!requestRecorded)
            fixture.Service.BeforeValidatingRecords = records =>
            {
                if (records.Any(record => record.Envelope.Type == "operator-request"))
                    throw new IOException("The operator request write was interrupted.");
            };
        RecordWritten written;
        try { written = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(fixture.Push with { By = fixture.Estate.BuilderId }).Operation); }
        finally { fixture.Service.BeforeValidatingRecords = null; }
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[written.Id];
        RecordEnvelope? request = model.About(operation.Id, "operator-request").SingleOrDefault();
        Assert.Equal(requestRecorded, request is not null);
        if (request is not null) Assert.Equal(fixture.Estate.OperatorId, EstateModel.BodyString(request, "to"));

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = new WritePresenceSigner(fixture.Estate, runtime, "desktop", charterPresence: null, desktopPrincipal: delegated);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);

        // The default listing is the authenticated delegated operator's own audience and keeps the held operation with its reason.
        OperatorActListResponse listing = runtime.OperatorActItems();
        OperatorHeldItem held = Assert.Single(listing.Held!);
        Assert.Equal(delegated, listing.By);
        Assert.Equal("operation:" + operation.Id, held.Id);
        Assert.Equal(operation.ComputedHash, held.Subject.Hash);
        Assert.False(string.IsNullOrWhiteSpace(held.Reason));
        Assert.Null(held.RecoveryCommand);
        Assert.Null(held.CompleteReviewCommand);

        // Naming another operator from this device keeps the same bounded operation row.
        OperatorHeldItem named = Assert.Single(runtime.OperatorActItems(fixture.Estate.OperatorId).Held!);
        Assert.Equal(held.Id, named.Id);
        Assert.Equal(operation.ComputedHash, named.Subject.Hash);
        if (request is not null)
        {
            // Request wording and the exact rendering stay with the addressed operator's device.
            Assert.DoesNotContain(EstateModel.BodyString(request, "why")!, held.Reason, StringComparison.Ordinal);
            CancellationToken token = TestContext.Current.CancellationToken;
            Assert.Null((await runtime.OperatorHeldReviewAsync(fixture.Estate.OperatorId, request.Id, token)).ExactReview);
            Assert.Null((await runtime.OperatorHeldReviewAsync(null, request.Id, token)).ExactReview);
        }
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public void AfterTurnoverStatusAndRequestProjectionsCarryTheCurrentOperatorsExactRecovery()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        fixture.InterruptReplacement();
        fixture.EndRepositoryWriteAuthority();
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(fixture.Push).Message, StringComparison.Ordinal);

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var signer = fixture.DesktopSigner(runtime);
        using var local = runtime.ForLocalSocketRequest();
        using var device = runtime.ForDeviceRequest(signer.Device, signer.PublicKey);
        string by = fixture.Resume.By;
        string recover = $"vericairn changes push --recover {fixture.Operation.Id} --by {by}";
        Assert.Equal(recover, Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held).RecoveryCommand);

        // Command-enabled status and request consumers carry the exact recovery beside the retry guidance.
        ExposureStopRow row = Assert.Single(runtime.Runs().ExposureStops!, item => item.Operation.Id == fixture.Operation.Id);
        Assert.True(JsonSerializer.SerializeToElement(row, ProtocolJson.Options).TryGetProperty("recoveryCommand", out JsonElement typed));
        Assert.Equal(recover, typed.GetString());
        Assert.Contains("Recover: " + recover, RunExposurePresentation.Stop(row), StringComparison.Ordinal);
        JsonElement stop = Assert.Single(runtime.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.True(stop.TryGetProperty("recoveryCommand", out JsonElement listed));
        Assert.Equal(recover, listed.GetString());
        OperatorRequestsResponse requests = runtime.OperatorRequests();
        JsonElement item = Assert.Single(requests.Json.GetProperty("delivered").EnumerateArray());
        Assert.Equal(fixture.Request.Id, item.GetProperty("revision").GetString());
        Assert.True(item.TryGetProperty("recoveryCommand", out JsonElement queued));
        Assert.Equal(recover, queued.GetString());
        Assert.Contains("Recover: " + recover, requests.Text, StringComparison.Ordinal);

        // The default Act listing defers held commands and keeps the same reason.
        OperatorHeldItem deferred = Assert.Single(runtime.OperatorActItems(by).Held);
        Assert.Null(deferred.RecoveryCommand);
        Assert.Null(deferred.CompleteReviewCommand);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttentionUsesTheHeldDispositionForDeliveredAndQueuedRequests(bool queued)
    {
        using var fixture = new StoppedChangeFixture();
        if (queued) fixture.AddEarlierRequests();
        string by = fixture.Resume.By;
        string request = fixture.Request.Id;
        JsonElement item = Assert.Single(fixture.Service.OperatorRequests(by).Json.GetProperty(queued ? "queued" : "delivered").EnumerateArray(),
            item => item.GetProperty("revision").GetString() == request);
        string? reason = item.GetProperty("reason").GetString();
        string? next = item.TryGetProperty("nextStep", out JsonElement step) ? step.GetString() : null;
        CommunicationAttention projected = Assert.Single(CommunicationPresentation.Attention(fixture.Service, by), attention => attention.Record == request);
        AttentionNotice notice = Assert.Single(fixture.Service.AttentionGet(by).Items, attention => attention.SubjectId == request);

        Assert.Equal("held", projected.State);
        Assert.Equal("held", notice.State);
        Assert.Equal(reason, projected.Text);
        Assert.Equal(reason, notice.Why);
        Assert.False(string.IsNullOrWhiteSpace(next));
        Assert.Equal("guidance", item.GetProperty("nextStepKind").GetString());
        Assert.Null(projected.Command);
        Assert.Equal(next, projected.Guidance);
        Assert.Contains(next!, CommunicationPresentation.RenderAttention([projected]), StringComparison.Ordinal);
        Assert.Equal(next, notice.NextAction);
        Assert.Equal("guidance", notice.NextActionKind);
        Assert.Equal(fixture.Request.ComputedHash, notice.Target?.Hash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnAvailableSigningDeviceGetsTheHeldCancellationCommand(bool authenticated)
    {
        using var fixture = new StoppedChangeFixture();
        string by = fixture.Resume.By;
        string operation = fixture.Operation.Id;
        string request = fixture.Request.Id;
        if (!authenticated)
        {
            Assert.StartsWith("Use the addressed operator's admitted signing session", Assert.Single(fixture.Service.OperatorActItems(by, heldCommands: true).Held).Clears,
                StringComparison.Ordinal);
            return;
        }

        using var signer = fixture.DesktopSigner();
        const string reconcile = "Reconcile the open reading run";
        using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            Assert.EndsWith("--cancel <reason>", Assert.Single(fixture.Service.OperatorActItems(by, heldCommands: true).Held).Clears, StringComparison.Ordinal);
            CommunicationAttention ready = Assert.Single(CommunicationPresentation.Attention(fixture.Service, by), item => item.Record == request);
            Assert.EndsWith("--cancel <reason>", ready.Command, StringComparison.Ordinal);
            Assert.Null(ready.Guidance);
            fixture.AddLegacyReadingRun();

            OperatorActListResponse after = fixture.Service.OperatorActItems(by, heldCommands: true);
            Assert.True(after.Ok, after.Problem?.Message);
            OperatorHeldItem held = Assert.Single(after.Held);
            Assert.StartsWith(reconcile, held.Clears, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", held.Clears, StringComparison.Ordinal);
            CommunicationAttention waiting = Assert.Single(CommunicationPresentation.Attention(fixture.Service, by), item => item.Record == request);
            Assert.Null(waiting.Command);
            Assert.StartsWith(reconcile, waiting.Guidance, StringComparison.Ordinal);
            Assert.StartsWith(reconcile, Assert.Single(fixture.Service.AttentionGet(by).Items, item => item.SubjectId == request).NextAction,
                StringComparison.Ordinal);
            ChangeResponse refused = fixture.Service.ChangesObserve(new(operation, by) { Cancel = "The test no longer needs the effect." });
            Assert.False(refused.Ok);
            Assert.Contains("outside the open reading run", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnAuthenticatedDeviceWithoutAnAvailableAuthoringKeyGetsAWaitStep()
    {
        using var fixture = new StoppedChangeFixture();
        using var signer = fixture.DesktopSigner();
        fixture.Service.KeyStores = [];
        using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
            Assert.StartsWith("Use the addressed operator's admitted signing session", held.Clears, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", held.Clears, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ABuilderReplacementLeavesOneCurrentHoldAndLabelsTheEarlierRequestSuperseded()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        StatusResponse before = fixture.Service.Status();
        Assert.Equal(fixture.Operation.Id, Assert.Single(before.Json.GetProperty("exposureStops").EnumerateArray())
            .GetProperty("operation").GetProperty("id").GetString());

        RecordEnvelope replacement = fixture.Replace();
        Assert.Equal(fixture.Push.By, replacement.By);
        StatusResponse status = fixture.Service.Status();
        JsonElement current = Assert.Single(status.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(replacement.Subject?.Id, current.GetProperty("operation").GetProperty("id").GetString());
        Assert.Equal(replacement.Id, current.GetProperty("request").GetProperty("id").GetString());
        Assert.Contains("0.9.8", current.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal("guidance", current.GetProperty("nextStepKind").GetString());

        JsonElement queue = status.Json.GetProperty("operatorRequests");
        Assert.Equal(replacement.Id, Assert.Single(queue.GetProperty("delivered").EnumerateArray()).GetProperty("revision").GetString());
        JsonElement history = Assert.Single(queue.GetProperty("withdrawn").EnumerateArray());
        Assert.Equal(fixture.Request.Id, history.GetProperty("revision").GetString());
        Assert.Equal("superseded", history.GetProperty("state").GetString());
        Assert.Contains(replacement.Subject!.Id, history.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(replacement.Id, Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held).Subject.Id);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void AClosedRequestRemainsVisibleUntilItsHeldOperationIsCanceled()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        RecordEnvelope dismissal = fixture.Dismiss();
        EstateModel model = fixture.Service.Session.Load();
        Assert.Equal(fixture.Request.Reference, dismissal.Subject);
        Assert.Equal("dismissed", EstateModel.BodyString(dismissal, "outcome"));
        Assert.True(dismissal.Body.TryGetProperty(CutRendering.Field, out _));
        Assert.True(SignatureChecks.IsAuthentic(model, dismissal));
        Assert.Equal(fixture.Operation.Reference, model.Latest(fixture.Operation).Reference);

        OperatorActionsResponse actions = fixture.Service.OperatorActions();
        JsonElement action = Assert.Single(actions.Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "operator-request");
        Assert.True(action.GetProperty("requestClosed").GetBoolean());
        AssertHeld(action, actions.Text);
        StatusResponse status = fixture.Service.Status();
        JsonElement row = Assert.Single(status.Json.GetProperty("operatorRequests").GetProperty("delivered").EnumerateArray());
        Assert.True(row.GetProperty("requestClosed").GetBoolean());
        AssertHeld(row, status.Text);
        Assert.Equal(fixture.Request.Id, Assert.Single(status.Json.GetProperty("exposureStops").EnumerateArray())
            .GetProperty("request").GetProperty("id").GetString());
        Assert.Equal("held", Assert.Single(fixture.Service.AttentionGet(fixture.Resume.By).Items,
            item => item.SubjectId == fixture.Request.Id).State);
        Assert.Equal(fixture.Request.Id, Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held).Subject.Id);

        using var signer = fixture.DesktopSigner();
        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        ChangeResponse canceled = fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "The held effect is no longer needed." });
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Empty(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Empty(fixture.Service.OperatorRequests().Json.GetProperty("delivered").EnumerateArray());
        Assert.Empty(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        model = fixture.Service.Session.Load();
        Assert.Equal(dismissal.Reference, Assert.Single(OperatorRequests.Closures(model, fixture.Request)).Reference);
    }

    [Fact]
    public void AnUnverifiedCancellationLeavesTheOriginalEffectHeldForReconciliation()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        RecordEnvelope imported = fixture.ImportCancellationWithoutReceipt();
        EstateModel model = fixture.Service.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Equal(imported.Reference, model.Latest(fixture.Operation).Reference);

        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Contains("cancellation", held.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Contains("Reconcile the original operation", held.Clears, StringComparison.Ordinal);
        JsonElement stop = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(fixture.Request.Id, stop.GetProperty("request").GetProperty("id").GetString());
        Assert.Equal(held.Reason, stop.GetProperty("reason").GetString());

        ChangeResponse observed = fixture.Service.ChangesObserve(fixture.Resume with { Resume = false });
        ChangeResponse retry = fixture.Service.ChangesPush(fixture.Push);
        ChangeResponse canceled = fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "The effect is no longer needed." });
        foreach (ChangeResponse response in new[] { observed, retry, canceled })
        {
            Assert.False(response.Ok);
            Assert.Equal("uncertain", response.Status);
            Assert.Contains("cancellation could not be verified", response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("was canceled", response.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("unsigned-invalidation")]
    [InlineData("signed-invalidation")]
    [InlineData("unverified-cancellation")]
    public void AnotherRuntimeCannotReserveADifferentHeadWhileTheHoldNeedsRecovery(string stage)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        if (stage == "unverified-cancellation") fixture.ImportCancellationWithoutReceipt();
        else fixture.InterruptReplacement(afterSignedInvalidation: stage == "signed-invalidation");
        using var competitor = EstateService.Open(fixture.Service.Root);
        competitor.Providers = fixture.Service.Providers;
        competitor.KeyStores = [new FileKeyStore(competitor.Session.Home)];

        ChangeResponse racing = competitor.ChangesPush(fixture.Push with { Head = ChangesFlowTests.Merged });

        Assert.False(racing.Ok);
        Assert.Equal("uncertain", racing.Status);
        Assert.Equal(fixture.Push.Head, racing.Head);
        Assert.Single(competitor.Session.Load().OfType("operation"), operation => operation.Supersedes is null);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData("dispatched")]
    [InlineData("uncertain")]
    public void AFailureWithoutATimestampRetainsPriorPossibleDispatch(string earlierStatus)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        RecordEnvelope failure = fixture.ImportFailureAfterDispatch(earlierStatus);
        EstateModel model = fixture.Service.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Equal(failure.Reference, model.Latest(fixture.Operation).Reference);
        Assert.False(failure.Body.TryGetProperty("dispatchedAt", out _));

        ChangeResponse observed = fixture.Service.ChangesObserve(fixture.Resume with { Resume = false });
        ChangeResponse retry = fixture.Service.ChangesPush(fixture.Push);
        ChangeResponse canceled = fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "The effect is no longer needed." });
        foreach (ChangeResponse response in new[] { observed, retry, canceled })
        {
            Assert.False(response.Ok);
            Assert.Equal("uncertain", response.Status);
            Assert.Contains("original provider", response.Message, StringComparison.Ordinal);
        }
        OperatorHeldItem item = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        Assert.Equal(OperatorHeldItem.EffectReconcile, item.Hold);
        Assert.Equal("guidance", item.NextStepKind);
        Assert.Contains("Reconcile the original operation", item.Clears, StringComparison.Ordinal);
        Assert.Equal(failure.Reference, fixture.Service.Session.Load().Latest(fixture.Operation).Reference);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void ACheckedOpeningWithPossibleDispatchRequiresObservationBeforeCancellation()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Grant();
        string by = fixture.Estate.OperatorId;
        string author = fixture.Estate.BuilderId;
        ChangeResponse stop = fixture.Service.ChangesOpen(fixture.Open with { By = author });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        RecordEnvelope original = fixture.Service.Session.Load().ById[stop.Operation!.Id];

        fixture.Estate.SetClock(original.AtTime.AddSeconds(1));
        JsonObject attempted = JsonNode.Parse(original.Body.GetRawText())!.AsObject();
        attempted["status"] = "dispatched";
        attempted["dispatchedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock);
        RecordEnvelope dispatched = fixture.Estate.Add("operation", author, attempted.ToJsonString(), original.Subject, original.Id);

        ChangeResponse response = fixture.Service.ChangesObserve(new(original.Id, by) { Cancel = "Close the opening intent." });

        Assert.False(response.Ok);
        Assert.Contains("branch stays reserved for reconciliation", response.Message, StringComparison.Ordinal);
        Assert.NotNull(response.Observation);
        RecordEnvelope current = fixture.Service.Session.Load().Latest(original);
        Assert.Equal(dispatched.Id, current.Supersedes);
        Assert.Equal("uncertain", EstateModel.BodyString(current, "status"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARequestlessHoldRetainsItsPreparationAndReconciliationReasons(bool unverifiedCancellation)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true, preparationUnavailable: true);
        if (unverifiedCancellation) fixture.ImportCancellationWithoutReceipt();

        OperatorHeldItem item = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        Assert.Equal(fixture.Operation.Id, item.Subject.Id);
        Assert.Equal(unverifiedCancellation ? OperatorHeldItem.EffectReconcile : OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.Contains("exact outgoing", item.Reason, StringComparison.OrdinalIgnoreCase);
        if (unverifiedCancellation) Assert.Contains("cancellation could not be verified", item.Reason, StringComparison.Ordinal);
        JsonElement row = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(item.Reason, row.GetProperty("reason").GetString());
        Assert.Contains(item.Clears, fixture.Service.OperatorActions().Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusedRequestWriteKeepsTheSuccessfulPreparationsSignedReasonInEveryQueue()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        Assert.Null(EffectReviewPolicy.PreparationRefusal(fixture.Operation));
        Assert.Empty(fixture.Service.Session.Load().About(fixture.Operation.Id, "operator-request"));

        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        Assert.Equal(new OperatorClosePin(fixture.Operation.Id, fixture.Operation.ComputedHash), held.Subject);
        Assert.Contains("Standalone pushes are held in 0.9.7", held.Reason, StringComparison.Ordinal);
        Assert.Contains("Recorded stop operation.exposure", held.Reason, StringComparison.Ordinal);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Contains("Retry the original preparation", held.Clears, StringComparison.Ordinal);

        StatusResponse status = fixture.Service.Status();
        JsonElement stop = Assert.Single(status.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(held.Reason, stop.GetProperty("reason").GetString());
        Assert.Equal(held.Clears, stop.GetProperty("nextStep").GetString());
        JsonElement notice = Assert.Single(status.Json.GetProperty("attention").EnumerateArray(),
            item => item.TryGetProperty("record", out JsonElement record) && record.GetString() == fixture.Operation.Id);
        Assert.Equal(held.Clears, notice.GetProperty("guidance").GetString());
        OperatorActionsResponse actions = fixture.Service.OperatorActions();
        Assert.Contains(held.Reason.Split('\n')[1], actions.Text, StringComparison.Ordinal);
        Assert.Contains(held.Clears, actions.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContestedSuccessorsKeepTheAuthenticOperationAndWithholdReviewAndWrites(bool requestPending)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: requestPending);
        using var signer = fixture.DesktopSigner();
        fixture.ImportCancellationWithoutReceipt();
        fixture.ImportCancellationWithoutReceipt();
        EstateModel contested = fixture.Service.Session.Load();
        Assert.Contains(contested.Findings, finding => finding.Code == "reconcile.successors" && finding.Location == fixture.Operation.ExpectedPath);
        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);

        OperatorActListResponse listed = fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true);
        Assert.Empty(listed.Items);
        OperatorHeldItem held = Assert.Single(listed.Held);
        Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Contains(fixture.Operation.ComputedHash, held.Reason, StringComparison.Ordinal);
        Assert.Contains("lineage", held.Reason, StringComparison.Ordinal);
        Assert.Contains("Reconcile", held.Clears, StringComparison.Ordinal);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Null(held.LocalPreviewAvailable);
        JsonElement status = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(held.Reason, status.GetProperty("reason").GetString());
        Assert.Equal(held.Clears, status.GetProperty("nextStep").GetString());
        if (!requestPending)
        {
            var review = await fixture.Service.OperatorHeldReviewAsync(fixture.Resume.By, fixture.Request.Id, TestContext.Current.CancellationToken);
            Assert.Null(review.ExactReview);
            Assert.NotNull(review.Problem);
            Assert.False(fixture.Service.OperatorRequestDone(fixture.Request.Id, new(fixture.Resume.By, fixture.Request.ComputedHash)).Ok);
        }
        Assert.False(fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "Cancel the held operation." }).Ok);
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableOperationRetainsItsSignedReasonInEveryRuntimeProjection(bool requestPending)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: requestPending, preparationUnavailable: true);
        using var signer = fixture.DesktopSigner();
        RecordEnvelope copy = fixture.DuplicateOperation();
        EstateModel model = fixture.Service.Session.Load();
        Assert.True(model.IsUnreadable(fixture.Operation.Id));
        Assert.True(SignatureChecks.IsAuthentic(model, fixture.Operation));
        Assert.NotEqual(fixture.Operation.ComputedHash, copy.ComputedHash);
        Assert.Equal(EffectReviewPolicy.PreparationRefusal(fixture.Operation), EffectReviewPolicy.PreparationRefusal(copy));
        string reason = Assert.IsType<string>(EffectReviewPolicy.PreparationRefusal(fixture.Operation));
        string by = fixture.Resume.By;
        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);

        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(new OperatorClosePin(fixture.Operation.Id, fixture.Operation.ComputedHash), held.Subject);
        Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Contains(reason, held.Reason, StringComparison.Ordinal);
        Assert.Contains("duplicate identifiers", held.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reconcile", held.Clears, StringComparison.Ordinal);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Null(held.LocalPreviewAvailable);
        Assert.Null(held.CompleteReviewCommand);

        OperatorHeldItem display = Assert.Single(fixture.Service.OperatorActItems(by).Held);
        Assert.Equal(held.Reason, display.Reason);
        Assert.Contains(OperatorHeldItem.CommandLineGuidance, display.Clears, StringComparison.Ordinal);
        Assert.Null(display.LocalPreviewAvailable);
        Assert.Null(display.CompleteReviewCommand);

        StatusResponse status = fixture.Service.Status();
        JsonElement stop = Assert.Single(status.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(held.Reason, stop.GetProperty("reason").GetString());
        Assert.Equal(held.Clears, stop.GetProperty("nextStep").GetString());
        JsonElement attention = Assert.Single(status.Json.GetProperty("attention").EnumerateArray(),
            item => item.TryGetProperty("record", out JsonElement record) && record.GetString() == fixture.Operation.Id);
        Assert.Equal(held.Clears, attention.GetProperty("guidance").GetString());
        Assert.Contains(reason, fixture.Service.OperatorActions().Text, StringComparison.Ordinal);
        ExposureStopRow runStop = Assert.Single(fixture.Service.Runs().ExposureStops!);
        Assert.Equal(held.Reason, runStop.Reason);
        Assert.Equal(held.Clears, runStop.NextStep);
        AttentionNotice notice = Assert.Single(fixture.Service.AttentionGet(by).Items, item => item.SubjectId == fixture.Operation.Id);
        Assert.Contains(reason, notice.Why, StringComparison.Ordinal);

        string reviewId = requestPending ? fixture.Operation.Id : fixture.Request.Id;
        OperatorActListResponse preview = await fixture.Service.OperatorHeldReviewAsync(by, reviewId, TestContext.Current.CancellationToken);
        Assert.NotNull(preview.Problem);
        Assert.Null(preview.ExactReview);
        Assert.False(fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "Close the intent." }).Ok);
        Assert.Equal(0, fixture.Pushes);

        fixture.Service.Providers = new();
        OperatorHeldItem bare = Assert.Single(fixture.Service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Contains(reason, bare.Reason, StringComparison.Ordinal);
        Assert.Contains("Reconcile", bare.Clears, StringComparison.Ordinal);
        Assert.Contains(OperatorHeldItem.CommandLineWithPackGuidance, bare.Clears, StringComparison.Ordinal);
        Assert.Null(bare.LocalPreviewAvailable);
        Assert.Null(bare.CompleteReviewCommand);
    }

    [Fact]
    public async Task ActDisplaysTheAuthenticOperationWhenTheCurrentRequestContentCannotVerify()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        using var signer = fixture.DesktopSigner();
        RecordEnvelope broken = fixture.ImportRequestWithUnverifiedContent();
        EstateModel model = fixture.Service.Session.Load();
        Assert.Equal(broken.Reference, model.Latest(fixture.Request).Reference);
        Assert.True(SignatureChecks.IsAuthentic(model, broken));
        Assert.Contains(model.Findings, finding => finding.Code == "operator-request.content"
            && finding.Location.StartsWith(broken.ExpectedPath, StringComparison.Ordinal));

        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        string by = fixture.Resume.By;

        OperatorActListResponse listing = fixture.Service.OperatorActItems(by);
        Assert.Empty(listing.Items);
        OperatorHeldItem held = Assert.Single(listing.Held);
        Assert.Equal(new OperatorClosePin(fixture.Operation.Id, fixture.Operation.ComputedHash), held.Subject);
        Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Contains("request lineage", held.Reason, StringComparison.Ordinal);
        Assert.Contains(OperatorHeldItem.CommandLineGuidance, held.Clears, StringComparison.Ordinal);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Null(held.LocalPreviewAvailable);
        string card = JsonSerializer.Serialize(held, ProtocolJson.Options);
        Assert.DoesNotContain(fixture.Request.Id, card, StringComparison.Ordinal);
        Assert.DoesNotContain(broken.Id, card, StringComparison.Ordinal);
        JsonElement status = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(held.Reason, status.GetProperty("reason").GetString());

        foreach (RecordEnvelope request in new[] { fixture.Request, broken })
        {
            OperatorActListResponse preview = await fixture.Service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(preview.Problem);
            Assert.Null(preview.ExactReview);
            Assert.False(fixture.Service.OperatorRequestDone(request.Id, new(by, request.ComputedHash)).Ok);
        }
        Assert.False(fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "Cancel the held operation." }).Ok);
        Assert.Empty(fixture.Service.Records("operator-request-close"));
        Assert.Equal(0, fixture.Pushes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ANewOperatorCanRepairTheHoldWithoutReceivingTheFormerOperatorsRequest(bool alreadyClosed, bool missingFence)
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        string current = fixture.RotateOperator(alreadyClosed);
        fixture.EndRepositoryWriteAuthority();
        if (missingFence)
        {
            string live = EstateLocations.LiveStorePath(fixture.Service.Root, fixture.Service.Session.Manifest.Estate,
                fixture.Service.Session.Manifest.Profile, fixture.Service.Session.Home);
            string evidence = Path.Combine(Path.GetDirectoryName(live)!, "effect-dispatch", "held-" + fixture.Operation.Id);
            Assert.True(File.Exists(evidence));
            File.Delete(evidence);
        }

        OperatorActListResponse listed = fixture.Service.OperatorActItems(null, heldCommands: true);
        Assert.Equal(current, listed.By);
        Assert.Empty(listed.Items);
        OperatorHeldItem held = Assert.Single(listed.Held);
        Assert.Equal(new OperatorClosePin(fixture.Operation.Id, fixture.Operation.ComputedHash), held.Subject);
        Assert.Contains("Standalone pushes are held in 0.9.7", held.Reason, StringComparison.Ordinal);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Contains(missingFence ? "Reconcile the original" : "admitted signing session to cancel the held effect",
            held.Clears, StringComparison.Ordinal);
        Assert.Null(held.LocalPreviewAvailable);
        string actions = fixture.Service.OperatorActions().Json.GetRawText();
        Assert.DoesNotContain(fixture.Request.Id, actions, StringComparison.Ordinal);
        JsonElement stop = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.DoesNotContain(fixture.Request.Id, stop.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(held.Clears, stop.GetProperty("nextStep").GetString());
        using (var signer = fixture.DesktopSigner())
        using (fixture.Service.ForLocalSocketRequest())
        using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            foreach (string by in new[] { current, EstateModel.BodyString(fixture.Request, "to")! })
            {
                OperatorActListResponse refused = await fixture.Service.OperatorHeldReviewAsync(by, fixture.Request.Id, TestContext.Current.CancellationToken);
                Assert.NotNull(refused.Problem);
                Assert.Empty(refused.Held);
                Assert.Null(refused.ExactReview);
            }
        }

        int inspections = fixture.Inspections;
        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        using var successor = fixture.DesktopSigner(runtime);
        using var successorSocket = runtime.ForLocalSocketRequest();
        using var successorDevice = runtime.ForDeviceRequest(successor.Device, successor.PublicKey);
        string command = $"vericairn changes push --recover {fixture.Operation.Id} --by {current}";
        Assert.Equal(command, Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held).RecoveryCommand);
        Assert.Null(Assert.Single(runtime.OperatorActItems(current).Held).RecoveryCommand);
        Assert.Contains("repository-write authority", fixture.Service.ChangesPush(fixture.Push).Message, StringComparison.Ordinal);
        var recover = new ChangesPushRequest("", "", "", current) { Recover = fixture.Operation.Id };
        Assert.Equal(fixture.Operation.Id, runtime.ChangesPush(recover).Operation?.Id);

        EstateModel after = runtime.Session.Load();
        RecordEnvelope replacement = Assert.Single(after.About(fixture.Operation.Id, "operator-request"), request => request.Id != fixture.Request.Id);
        Assert.Equal(fixture.Operation.Reference, replacement.Subject);
        Assert.Equal(fixture.Push.By, EstateModel.BodyString(replacement, "askedBy"));
        Assert.Equal(current, EstateModel.BodyString(replacement, "to"));
        Assert.Equal(fixture.Request.Reference, after.ById[fixture.Request.Id].Reference);
        Assert.Empty(OperatorRequests.Closures(after, replacement));
        if (fixture.FormerClosure is { } closure)
            Assert.Equal(closure.Reference, Assert.Single(OperatorRequests.Closures(after, fixture.Request)).Reference);
        Assert.Equal(replacement.Id, Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held).Subject.Id);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Null((await runtime.OperatorHeldReviewAsync(current, fixture.Request.Id, token)).ExactReview);
        OperatorHeldReview review = Assert.IsType<OperatorHeldReview>((await runtime.OperatorHeldReviewAsync(current, replacement.Id, token)).ExactReview);
        Assert.Equal(fixture.Operation.ComputedHash, review.Effect.Hash);
        if (missingFence)
        {
            OperatorHeldItem reconciliation = Assert.Single(runtime.OperatorActItems(current, heldCommands: true).Held);
            Assert.Equal("reconciliation", reconciliation.Availability);
            Assert.Null(reconciliation.RecoveryCommand);
            Assert.False(runtime.ChangesObserve(new(fixture.Operation.Id, current, "The original outcome is unverified.")).Ok);
        }
        Assert.Equal(fixture.Operation.Id, runtime.ChangesPush(recover).Operation?.Id);
        Assert.Equal(2, runtime.Session.Load().About(fixture.Operation.Id, "operator-request").Count());
        Assert.Equal(inspections, fixture.Inspections);
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void TheLockedReplacementCheckRejectsACompetingHeadRecordedDuringPreparation()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        fixture.IntroduceCompetingHeadDuringReplacement();

        ChangeResponse replacing = fixture.Service.ChangesPush(fixture.Push);

        Assert.False(replacing.Ok);
        Assert.Contains("earlier effect still holds this branch", replacing.Message, StringComparison.Ordinal);
        EstateModel records = fixture.Service.Session.Load();
        Assert.Equal(fixture.Operation.Reference, records.Latest(fixture.Operation).Reference);
        Assert.Equal(2, records.OfType("operation").Count(operation => operation.Supersedes is null));
        Assert.Equal(0, fixture.Pushes);
    }

    [Fact]
    public void APendingHoldRemainsVisibleWhenTheEstateHasNoCurrentOperator()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true, requestPending: true);
        fixture.RemoveCurrentOperatorRole();
        EstateModel model = fixture.Service.Session.Load();
        Assert.False(model.HasRole(fixture.Resume.By, Roles.Operator), string.Join('\n', model.Findings));

        OperatorHeldItem item = Assert.Single(fixture.Service.OperatorActItems(null, heldCommands: true).Held);
        Assert.Equal(fixture.Operation.Id, item.Subject.Id);
        Assert.Contains("current human operator", item.Clears, StringComparison.Ordinal);
        JsonElement row = Assert.Single(fixture.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(item.Clears, row.GetProperty("nextStep").GetString());
    }

    [Fact]
    public void CancellationCannotStoreAfterAnotherRuntimeCompletesTheReplacement()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        fixture.InterruptReplacement(afterSignedInvalidation: false);
        using var replacementRuntime = EstateService.Open(fixture.Service.Root);
        replacementRuntime.Providers = fixture.Service.Providers;
        replacementRuntime.KeyStores = [new FileKeyStore(replacementRuntime.Session.Home)];

        using var signer = fixture.DesktopSigner();
        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        RecordEnvelope? replacement = null;
        fixture.Service.BeforeSigningRecord = () => replacement ??= fixture.Replace(replacementRuntime);

        ChangeResponse refused = fixture.Service.ChangesObserve(fixture.Resume with
        {
            Resume = false,
            Cancel = "Cancel the earlier preparation only.",
        });

        RecordEnvelope current = Assert.IsType<RecordEnvelope>(replacement);
        Assert.False(refused.Ok);
        Assert.Contains("changed before its cancellation", refused.Message, StringComparison.Ordinal);
        Assert.Equal(current.Id, Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held).Subject.Id);
        Assert.DoesNotContain(fixture.Service.Session.Load().OfType("operation"),
            operation => EstateModel.BodyString(operation, "status") == "canceled");
    }

    [Fact]
    public void InventoryRecoveryWithholdsTheSameCancellationInReadsAndWrites()
    {
        using var fixture = new StoppedChangeFixture(signedBuilder: true);
        using var signer = fixture.DesktopSigner();
        using var local = fixture.Service.ForLocalSocketRequest();
        using var device = fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        Assert.EndsWith("--cancel <reason>", Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held).Clears,
            StringComparison.Ordinal);

        fixture.EnterInventoryRecovery();

        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Equal(CheckedChangeUpgrade.InventoryRequired, held.Clears);
        Assert.Contains(held.Clears, fixture.Service.OperatorRequests().Text, StringComparison.Ordinal);
        Assert.DoesNotContain("--cancel", fixture.Service.OperatorActions().Text, StringComparison.Ordinal);
        ChangeResponse refused = fixture.Service.ChangesObserve(fixture.Resume with { Resume = false, Cancel = "The held effect is no longer needed." });
        Assert.False(refused.Ok);
        Assert.Contains(held.Clears, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AGenericRenderingRefusalUsesThePacksCheckedCancellationAvailability()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        const string cancel = "vericairn books cancel <edition>";
        const string recover = "Restore the book pack's settlement inventory before canceling.";
        var pack = new BookEffectReview
        {
            Disposition = new("Paperback edition", "vericairn books submit <edition>", cancel) { CancellationProblem = recover },
        };
        service.Providers = new();
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action,
            new(estate.Estate.Reference, "The edition waits.")).Operation);
        RecordEnvelope request = Assert.Single(service.Session.Load().Current("operator-request"), item => item.Subject == operation.Reference);
        string hash = operation.Body.GetProperty("target").GetProperty("manuscript").GetString()!;
        File.Delete(Path.Combine(service.Session.Home, "estates", estate.Estate.Id, "book-manuscripts", hash["sha256:".Length..]));

        service.RenderedCutReview = (device, _) => device == signer.Device;
        WriteOutcome refusal = service.OperatorRequestDone(request.Id, new(estate.OperatorId, request.ComputedHash));

        Assert.False(refusal.Ok);
        Assert.Contains("Exact review unavailable", refusal.Problem?.Message, StringComparison.Ordinal);
        Assert.Contains(recover, refusal.Problem?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(cancel, refusal.Problem?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustodyAvailabilityReachesTheActionListStatusAndAttention(bool corrupt)
    {
        using var fixture = new StoppedChangeFixture();
        fixture.LoseReviewMaterial(corrupt);
        OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By, heldCommands: true).Held);
        Assert.Contains("Exact review unavailable", held.Reason, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(held.Availability));

        JsonElement actions = fixture.Service.OperatorActions().Json;
        JsonElement action = Assert.Single(actions.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "operator-request");
        StatusResponse status = fixture.Service.Status();
        JsonElement request = Assert.Single(status.Json.GetProperty("operatorRequests").GetProperty("delivered").EnumerateArray());
        foreach (JsonElement item in new[] { action, request })
        {
            Assert.Equal(held.Reason, item.GetProperty("reason").GetString());
            Assert.Equal(held.Availability, item.GetProperty("availability").GetString());
        }
        AttentionNotice attention = Assert.Single(fixture.Service.AttentionGet(fixture.Resume.By).Items,
            item => item.SubjectId == fixture.Request.Id);
        Assert.Equal(held.Reason, attention.Why);
        Assert.Equal(held.Availability, attention.Availability);
    }

    private static void AssertHeld(JsonElement item, string text)
    {
        Assert.Equal("held", item.GetProperty("state").GetString());
        Assert.Contains("0.9.8", item.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Contains("Held request", text, StringComparison.Ordinal);
        Assert.Contains("0.9.8", text, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", text, StringComparison.Ordinal);
        Assert.DoesNotContain("operator dismiss", text, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", text, StringComparison.Ordinal);
    }
}
