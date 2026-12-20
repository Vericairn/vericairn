// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

[CollectionDefinition("stopped change session", DisableParallelization = true)]
public sealed class StoppedChangeSessionIsolation;

[Collection("stopped change session")]
public sealed class StoppedChangesTests
{
    [Theory]
    [InlineData("MCP")]
    [InlineData("run")]
    public void AHumanOperatorsApprovedStopCannotResumeFromAnAgentSession(string session)
    {
        using var f = new Fixture();
        f.Grant();
        Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        ChangeResponse stop = f.Service.ChangesOpen(f.Open with { By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer);
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };

        ChangeResponse refused;
        if (session == "MCP")
        {
            using IDisposable mcp = f.Service.ForMcpRequest(principal: f.Estate.OperatorId);
            refused = f.Service.ChangesObserve(resume);
        }
        else
        {
            const string variable = "VERICAIRN_RUN";
            string? prior = Environment.GetEnvironmentVariable(variable);
            Environment.SetEnvironmentVariable(variable, stop.Operation.Id);
            try { refused = f.Service.ChangesObserve(resume); }
            finally { Environment.SetEnvironmentVariable(variable, prior); }
        }

        Assert.False(refused.Ok);
        Assert.Contains("outside an agent session", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Provider.Calls);
        Assert.True(f.Service.ChangesObserve(resume).Ok);
    }

    [Theory]
    [InlineData("change-open")]
    [InlineData("change-merge")]
    public void OnlyAnExactRenderedOperatorCloseLetsTheRuntimeResumeThePinnedChange(string action)
    {
        using var f = new Fixture();
        f.Grant();
        string operatorId = f.Estate.OperatorId;
        string agent = f.Estate.BuilderId;
        if (action == "change-open") Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        else if (action == "change-merge") f.SeedPull();
        int pushes = f.Adapter.Pushes;
        var opening = f.Open with { By = agent, Title = "Review the exact title", Body = "Review\nthe exact body." };
        ChangeResponse stop = action switch
        {
            "change-open" => f.Service.ChangesOpen(opening),
            _ => f.Service.ChangesMerge(f.Merge with { By = agent }),
        };
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        string operation = stop.Operation!.Id;
        var resume = new ChangesObserveRequest(operation, operatorId) { Resume = true };
        Assert.False(f.Service.ChangesObserve(resume).Ok);
        Assert.Equal(pushes, f.Adapter.Pushes);
        Assert.Equal(0, f.Provider.Calls);

        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);
        Assert.False(f.Service.ChangesObserve(resume with { By = agent }).Ok);
        Assert.Equal(pushes, f.Adapter.Pushes);
        Assert.Equal(0, f.Provider.Calls);

        ChangeResponse result = f.Service.ChangesObserve(resume);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("observed-success", result.Status);
        Assert.Equal(Head, result.Head);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope recorded = model.ById[result.Operation!.Id];
        Assert.Equal(operation, model.Chain(recorded)[0]);
        Assert.Equal(operatorId, recorded.By);
        Assert.Equal("stop", recorded.Body.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Contains(recorded.Body.GetProperty("evidence").EnumerateArray(), evidence =>
            evidence.GetProperty("summary").GetString()!.Contains("approved the exact stopped intent", StringComparison.Ordinal));
        if (action == "change-open")
        {
            PullRequestObservation posted = Assert.IsType<PullRequestObservation>(f.Provider.Memory.Observe("Example/widget", result.PullRequest!));
            Assert.Equal(opening.Title, posted.Title);
            Assert.Equal(opening.Body, posted.Body);
        }
        if (action == "change-merge")
        {
            Assert.Equal(Head, f.Provider.MergedHead);
            Assert.Equal(Merged, f.Provider.ObservedTarget);
        }
        Assert.False(f.Service.ChangesObserve(resume).Ok);
        Assert.Equal(pushes, f.Adapter.Pushes);
        Assert.Equal(1, f.Provider.Calls);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnOrdinaryReceiptDoesNotProveTheStoppedOpeningSucceeded()
    {
        using var f = new Fixture();
        f.Grant();
        Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        string by = f.Estate.OperatorId;
        ChangeResponse stop = f.Service.ChangesOpen(f.Open with { By = f.Estate.BuilderId });
        string operation = Assert.IsType<RecordWritten>(stop.Operation).Id;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);
        ChangeResponse result = f.Service.ChangesObserve(new ChangesObserveRequest(operation, by) { Resume = true });
        Assert.True(result.Ok, result.Message);
        RecordEnvelope outcome = f.Service.Session.Load().ById[Assert.IsType<RecordWritten>(result.Operation).Id];
        Assert.NotNull(ExposureWriteReceipts.Read(f.Service.Session.Home, f.Service.Session.Manifest.Estate, outcome));
        Assert.DoesNotContain(f.Service.OperatorActItems(by, heldCommands: true).Held, item => item.Hold == OperatorHeldItem.EffectReconcile);

        string journal = Path.Combine(Path.GetDirectoryName(f.Service.Session.Live.Path)!, "effect-dispatch");
        Directory.CreateDirectory(journal);
        File.Delete(Path.Combine(journal, "observed-" + outcome.Id));

        ChangeResponse restored = f.Service.ChangesOpen(f.Open);
        Assert.False(restored.Ok);
        Assert.Contains("outcome could not be verified", restored.Message, StringComparison.Ordinal);
        Assert.Equal(1, f.Provider.Calls);
    }

    [Fact]
    public void CancelingABlockedOpeningRecordsItsReasonWithoutDispatchOrApproval()
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesOpen(f.Open with { By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        string operation = stop.Operation!.Id;
        const string reason = "Cancel the held opening without posting its text.";
        Assert.False(f.Service.ChangesObserve(new(operation, f.Estate.BuilderId, reason)).Ok);
        Assert.Equal(1, f.Service.OperatorRequests().Json.GetProperty("waiting").GetInt32());
        ProviderRegistry originalProviders = f.Service.Providers;
        f.Service.Providers = new();
        SoftwareEffectReviews.RegisterCheckedCompatibility(f.Service.Providers);
        SoftwareEffectReviews.RegisterCheckedCompatibility(f.Service.Providers);
        ChangeResponse canceled = f.Service.ChangesObserve(new(operation, f.Estate.OperatorId, reason));
        f.Service.Providers = originalProviders;

        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope record = model.ById[canceled.Operation!.Id];
        Assert.Equal(operation, record.Supersedes);
        Assert.Equal(reason, EstateModel.BodyString(record, "reconciliation"));
        Assert.Equal(0, f.Service.OperatorRequests().Json.GetProperty("waiting").GetInt32());
        Assert.Empty(f.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Null(EstateModel.BodyString(record, "dispatchedAt"));
        Assert.False(f.Service.ChangesObserve(new ChangesObserveRequest(operation, f.Estate.OperatorId) { Resume = true }).Ok);
        Assert.Equal("canceled", f.Service.ChangesOpen(f.Open).Status);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public async Task ADesktopPushReviewAndDirectApprovalAgreeWhenTheStopIsCanceled()
    {
        using var f = new Fixture(renderAndHold: true);
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        string by = f.Estate.OperatorId;
        RecordEnvelope request = Assert.Single(f.Service.Session.Load().Current("operator-request"), record => record.Subject?.Id == operation);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        CancellationToken token = TestContext.Current.CancellationToken;
        using (f.Service.ForLocalSocketRequest())
        using (f.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
            Assert.NotNull((await f.Service.OperatorHeldReviewAsync(by, request.Id, token)).ExactReview);

        ChangeResponse canceled = f.Service.ChangesObserve(new(operation, by, "Cancel the unneeded topic push."));
        Assert.True(canceled.Ok, canceled.Message);
        RecordEnvelope settlement = f.Service.Session.Load().ById[canceled.Operation!.Id];
        Assert.NotNull(settlement.Subject?.Hash);
        Assert.Equal(f.Service.Session.Load().ById[operation].Subject, settlement.Subject);
        f.Service.RenderedCutReview = (_, _) => throw new InvalidOperationException("A canceled effect reached the signer.");
        Assert.DoesNotContain(f.Service.OperatorActItems(by, heldCommands: true).Held, item => item.Subject.Id == request.Id);

        using (f.Service.ForLocalSocketRequest())
        using (f.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorActListResponse preview = await f.Service.OperatorHeldReviewAsync(by, request.Id, token);
            Assert.Null(preview.ExactReview);
            Assert.Contains("canceled", preview.Problem?.Message, StringComparison.Ordinal);
        }
        var done = f.Service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash));
        Assert.False(done.Ok);
        Assert.Contains("canceled", done.Problem?.Message, StringComparison.Ordinal);
        Assert.Empty(f.Service.Records("operator-request-close"));
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void AnOperatorCloseCannotSubstituteForTheMergeRangeReview()
    {
        using var f = new Fixture(rangeEvidence: false);
        f.Grant();
        f.SeedPull();
        ChangeResponse stop = f.Service.ChangesMerge(f.Merge with { By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        string operation = stop.Operation!.Id;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);

        ChangeResponse refused = f.Service.ChangesObserve(new ChangesObserveRequest(operation, f.Estate.OperatorId) { Resume = true });

        Assert.Equal("operation.range-review", refused.Problem?.Code);
        Assert.Equal(0, f.Provider.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplacementPushAdapterCannotPrepareOrDispatchAStandalonePush(bool exposed)
    {
        using var f = new Fixture(renderAndHold: true);
        f.Grant();
        var secondAdapter = new TestPushAdapter
        {
            ReceiverIdentity = "fixture-provider/widget/second",
            BeforePrepare = () => Assert.Fail("The pack sent a held push to dispatch preparation."),
            BeforePush = () => Assert.Fail("The pack dispatched a held push."),
        };
        Assert.NotSame(f.Service.Providers.PushAdapter, secondAdapter);
        f.Service.Providers.PushAdapter = secondAdapter;
        SoftwareEffectReviews.Register(f.Service.Providers, secondAdapter.InspectOutgoing);
        string by = f.Estate.OperatorId;

        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = exposed ? f.Estate.BuilderId : by });

        Assert.Equal("not-started", stop.Status);
        Assert.Contains("Standalone pushes are held in 0.9.7", stop.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", stop.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", stop.Message, StringComparison.Ordinal);
        OperatorHeldItem item = Assert.Single(f.Service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.True(item.LocalPreviewAvailable);
        Assert.StartsWith("Use the addressed operator's admitted signing session", item.Clears, StringComparison.Ordinal);

        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        f.Service.RenderedCutReview = (_, _) => throw new InvalidOperationException("A held effect reached the approval signer.");
        Assert.False(f.Service.OperatorRequestDone(item.Subject.Id, new(by, Expected: item.Subject.Hash)).Ok);
        Assert.False(f.Service.ChangesObserve(new(stop.Operation!.Id, by) { Resume = true }).Ok);
        Assert.Equal(0, secondAdapter.Preparations);
        Assert.Equal(0, secondAdapter.Pushes);
        Assert.Empty(f.Service.Records("operator-request-close"));
    }

    [Theory]
    [InlineData("records/batch", "Add the signed estate record.", false)]
    [InlineData("work/topic", "Change the product topic.", true)]
    public async Task AStandalonePushPreviewBindsTheExactHostedRangePayloadAndDestination(string branch, string payload, bool existingTopic)
    {
        using var f = new Fixture(renderAndHold: true);
        f.Grant();
        string? remoteHead = existingTopic ? Basis : null;
        f.Adapter.PreparedRemoteHead = remoteHead;
        string patch = $"commit {Head}\n+{payload}\n";
        f.Adapter.Outgoing = patch;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { Branch = branch, By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        string by = f.Estate.OperatorId;
        string operationId = stop.Operation!.Id;
        RecordEnvelope request = Assert.Single(f.Service.Session.Load().Current("operator-request"), item => item.Subject?.Id == operationId);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        using (f.Service.ForLocalSocketRequest())
        using (f.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorActListResponse response = await f.Service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken);
            JsonElement rendered = Assert.IsType<OperatorHeldReview>(response.ExactReview).Rendering;
            JsonElement operation = Assert.Single(rendered.GetProperty("records").EnumerateArray(),
                value => value.GetProperty("id").ValueEquals(operationId));
            Assert.Equal(stop.Operation.Hash, operation.GetProperty("hash").GetString());
            JsonElement target = operation.GetProperty("body").GetProperty("target");
            const string endpoint = "https://example.invalid/Example/widget";
            Assert.Equal("Example/widget", target.GetProperty("destination").GetString());
            Assert.Equal(endpoint, target.GetProperty("effectiveDestination").GetString());
            Assert.Equal("2", target.GetProperty("receiverIdentityVersion").GetString());
            string receiver = Vericairn.Records.Hashing.ContentHash.Sha256(Encoding.UTF8.GetBytes(f.Adapter.ReceiverIdentity));
            Assert.Equal(receiver, target.GetProperty("providerRepository").GetString());
            Assert.Equal(branch, target.GetProperty("branch").GetString());
            Assert.Equal("main", target.GetProperty("target").GetString());
            Assert.Equal(Basis, target.GetProperty("targetHead").GetString());
            Assert.Equal(Basis, target.GetProperty("base").GetString());
            Assert.Equal(remoteHead ?? "", target.GetProperty("remoteHead").GetString());
            Assert.Equal(Head, target.GetProperty("head").GetString());
            JsonElement file = Assert.Single(rendered.GetProperty("files").EnumerateArray());
            Assert.Equal("Outgoing commit range and payload", file.GetProperty("name").GetString());
            Assert.Equal($"Receiving repository: {endpoint}\nReceiver identity digest: {receiver}\n\n{patch}", file.GetProperty("text").GetString());
            Assert.Equal(file.GetProperty("hash").GetString(), target.GetProperty("pushPayloadHash").GetString());
        }
        f.Service.RenderedCutReview = (_, _) => throw new InvalidOperationException("A held standalone push reached the approval signer.");
        Assert.False(f.Service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)).Ok);
        Assert.False(f.Service.ChangesObserve(new(operationId, by) { Resume = true }).Ok);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOutgoingMaterialKeepsThePushHeldWithoutAReusableApproval(bool missingAfterRetention)
    {
        using var f = new Fixture(renderAndHold: true);
        f.Grant();
        if (!missingAfterRetention) f.Adapter.Outgoing = null;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        RecordEnvelope operation = f.Service.Session.Load().ById[stop.Operation!.Id];
        RecordEnvelope request = Assert.Single(f.Service.Session.Load().Current("operator-request"), item => item.Subject == operation.Reference);
        JsonElement target = operation.Body.GetProperty("target");
        if (missingAfterRetention)
        {
            string hash = target.GetProperty("pushPayloadHash").GetString()!;
            File.Delete(Path.Combine(f.Service.Session.Home, "estates", f.Estate.Estate.Id, "change-push-payloads", hash["sha256:".Length..]));
        }
        else
            Assert.Equal("true", target.GetProperty("effectReviewUnavailable").GetString());

        string by = f.Estate.OperatorId;
        ChangeResponse held = f.Service.ChangesObserve(new(operation.Id, by));
        Assert.Contains("Standalone pushes are held in 0.9.7", held.Message, StringComparison.Ordinal);
        Assert.Contains("could not be rendered", held.Message, StringComparison.Ordinal);
        Assert.Contains("Use the addressed operator's admitted signing session", held.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--cancel", held.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", held.Message, StringComparison.Ordinal);
        Assert.False(f.Service.ChangesObserve(new(operation.Id, by) { Resume = true }).Ok);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        using (f.Service.ForLocalSocketRequest())
        using (f.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
            Assert.Null((await f.Service.OperatorHeldReviewAsync(by, request.Id, TestContext.Current.CancellationToken)).ExactReview);
        Assert.False(f.Service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)).Ok);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    private static RecordEnvelope Approve(Fixture f, string stopped, WritePresenceSigner signer, Action<string>? inspect = null)
    {
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), item => item.Subject?.Id == stopped);
        f.Service.RenderedCutReview = (device, rendering) =>
        {
            inspect?.Invoke(rendering);
            return device == signer.Device;
        };
        WriteOutcome closed = f.Service.OperatorRequestDone(request.Id, new(f.Estate.OperatorId, Expected: request.ComputedHash));
        Assert.True(closed.Ok, closed.Problem?.Message);
        model = f.Service.Session.Load();
        RecordEnvelope approval = model.ById[closed.Written!.Id];
        Assert.NotNull(EstateModel.BodyString(approval, "renderedHash"));
        return approval;
    }
}
