// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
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
    [Fact]
    public void ResumingAStoppedPushRetainsItsCheckoutOnThisMachine()
    {
        using var f = new Fixture();
        f.Grant();
        string worktree = Path.Combine(f.Estate.Root, "linked");
        ChangeResponse stopped = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId, Worktree = worktree });
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        RecordEnvelope intent = f.Service.Session.Load().ById[stopped.Operation!.Id];
        Assert.DoesNotContain("linked", intent.Body.GetRawText(), StringComparison.Ordinal);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, intent.Id, signer);

        ChangeResponse resumed = f.Service.ChangesObserve(new(intent.Id, f.Estate.OperatorId) { Resume = true });

        Assert.True(resumed.Ok, resumed.Message);
        Assert.Equal(worktree, f.Adapter.Worktree);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("MCP")]
    [InlineData("run")]
    public void AHumanOperatorsApprovedStopCannotResumeFromAnAgentSession(string session)
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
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
        Assert.Equal(1, f.Adapter.Preparations);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.True(f.Service.ChangesObserve(resume).Ok);
    }

    [Fact]
    public void TheOperatorCanResumeAPushStoppedByTheCommitItCarries()
    {
        using var f = new Fixture();
        f.Service.Providers.Register(new ChangeHistory());
        ChangeResponse stop = f.Service.ChangesPush(f.Push);
        Assert.Equal("operation.exposure", stop.Problem?.Code);
        RecordEnvelope stopped = f.Service.Session.Load().ById[stop.Operation!.Id];
        Assert.Equal(f.Estate.OperatorId, stopped.By);
        Assert.Contains(stopped.Body.GetProperty("exposure").GetProperty("facts").EnumerateArray(), fact =>
            fact.GetProperty("kind").ValueEquals("reads") && fact.GetProperty("source").GetString()!.Contains(Head, StringComparison.Ordinal));
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stopped.Id, signer);

        ChangeResponse resumed = f.Service.ChangesObserve(new ChangesObserveRequest(stopped.Id, f.Estate.OperatorId) { Resume = true });

        Assert.True(resumed.Ok, resumed.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(stopped.Id, f.Service.Session.Load().Chain(f.Service.Session.Load().ById[resumed.Operation!.Id])[0]);
    }

    [Theory]
    [InlineData("approval")]
    [InlineData("target")]
    public void ResumeRechecksApprovalAndTargetAfterThePushScan(string changed)
    {
        using var f = new Fixture();
        f.Service.Providers.Register(new ChangeHistory());
        ChangeResponse stop = f.Service.ChangesPush(f.Push);
        Assert.Equal("operation.exposure", stop.Problem?.Code);
        string operation = stop.Operation!.Id;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        RecordEnvelope approved = Approve(f, operation, signer);
        if (changed == "approval")
            f.Scanner.BeforeScan = () =>
            {
                File.Delete(Path.Combine(f.Estate.Root, approved.ExpectedPath));
                Assert.NotEqual(approved.Reference, Approve(f, operation, signer).Reference);
            };
        else
        {
            f.Adapter.TargetHead = Merged;
            f.Scanner.BeforeScan = () => Assert.Fail("A changed preparation needs review before scanning for dispatch.");
        }

        ChangeResponse resumed = f.Service.ChangesObserve(new ChangesObserveRequest(operation, f.Estate.OperatorId) { Resume = true });

        Assert.False(resumed.Ok);
        if (changed == "approval")
            Assert.Contains("approval or pinned target changed", resumed.Message, StringComparison.Ordinal);
        else
        {
            Assert.Equal("operation.exposure", resumed.Problem?.Code);
            Assert.NotEqual(operation, resumed.Operation!.Id);
            RecordEnvelope replacement = f.Service.Session.Load().ById[resumed.Operation.Id];
            Assert.Equal(Merged, replacement.Body.GetProperty("target").GetProperty("targetHead").GetString());
        }
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("change-push")]
    [InlineData("change-open")]
    [InlineData("change-merge")]
    public void OnlyAnExactRenderedOperatorCloseLetsTheRuntimeResumeThePinnedChange(string action)
    {
        using var f = new Fixture();
        f.Grant();
        string operatorId = f.Estate.OperatorId;
        string agent = f.Estate.BuilderId;
        if (action == "change-open") Assert.True(f.Service.ChangesPush(f.Push).Ok);
        else if (action == "change-merge") f.SeedPull();
        int pushes = f.Adapter.Pushes;
        var opening = f.Open with { By = agent, Title = "Review the exact title", Body = "Review\nthe exact body." };
        ChangeResponse stop = action switch
        {
            "change-push" => f.Service.ChangesPush(f.Push with { By = agent }),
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
        if (action == "change-push")
            Assert.Equal(Basis + ".." + Head, recorded.Body.GetProperty("scan").GetProperty("range").GetString());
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
        Assert.Equal(action == "change-push" ? pushes + 1 : pushes, f.Adapter.Pushes);
        Assert.Equal(action == "change-push" ? 0 : 1, f.Provider.Calls);
        Assert.Equal(0, f.Service.Validate().Errors);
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CancelingAPossiblePushObservesTheOriginalReceiverAndKeepsAnUnconfirmedBranchReserved(bool landed, bool targetMoved)
    {
        using var f = new Fixture();
        f.Grant();
        const string receiver = "https://example.invalid/original.git";
        f.Provider.Remote = receiver;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        string by = f.Estate.OperatorId;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);
        f.Adapter.Uncertain = true;
        Assert.Equal("uncertain", f.Service.ChangesObserve(new(operation, by) { Resume = true }).Status);
        f.Adapter.RemoteHead = landed ? Head : null;
        if (targetMoved) f.Adapter.TargetHead = Merged;

        var cancel = new ChangesObserveRequest(operation, by, "I believe the send had no effect.");
        f.Provider.Remote = "https://example.invalid/another.git";
        ChangeResponse wrongReceiver = f.Service.ChangesObserve(cancel);
        Assert.False(wrongReceiver.Ok);
        Assert.Equal("uncertain", wrongReceiver.Status);
        Assert.Null(wrongReceiver.Observation);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), record => EstateModel.BodyString(record, "action") == "change-observe");
        ChangeResponse competing = f.Service.ChangesPush(f.Push with { Head = Merged });
        Assert.Equal(stop.Identity, competing.Identity);
        Assert.Equal("uncertain", competing.Status);

        f.Provider.Remote = receiver;
        ChangeResponse result = f.Service.ChangesObserve(cancel);

        Assert.False(result.Ok);
        bool confirmed = landed && !targetMoved;
        Assert.Equal(confirmed ? "observed-success" : "uncertain", result.Status);
        RecordEnvelope observation = f.Service.Session.Load().ById[result.Observation!.Id];
        JsonElement observed = observation.Body.GetProperty("target");
        Assert.Equal("push-head", observed.GetProperty("observation").GetString());
        Assert.Equal(landed ? "present" : "absent", observed.GetProperty("state").GetString());
        Assert.Equal(targetMoved ? Merged : Basis, observed.GetProperty("targetHead").GetString());
        Assert.Equal(operation, f.Service.Session.Load().Chain(f.Current("change-push"))[0]);
        if (!confirmed) Assert.Equal(stop.Identity, f.Service.ChangesPush(f.Push with { Head = Merged }).Identity);
        if (targetMoved)
        {
            f.Adapter.TargetHead = Basis;
            Assert.True(f.Service.ChangesObserve(new(operation, by)).Ok);
        }
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnUnsupportedReceiverDoesNotOfferApprovalOrCheckedResume()
    {
        using var f = new Fixture();
        f.Grant();
        f.Adapter.ReviewedPushSupported = false;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        string by = f.Estate.OperatorId;

        OperatorHeldItem item = Assert.Single(f.Service.OperatorActItems(by).Held);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.Null(item.LocalPreviewAvailable);
        Assert.EndsWith("--cancel <reason>", item.Clears, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", stop.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", stop.Message, StringComparison.Ordinal);
        Assert.False(f.Service.ChangesObserve(new(operation, by) { Resume = true }).Ok);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void AHostedRouteHoldSuppliesTheReasonWithoutOfferingAnApprovalOrResume()
    {
        using var f = new Fixture();
        f.Grant();
        const string reason = "Hosted reviewed pushes are held pending a provider-enforced target fence. Wait for hosted qualification.";
        f.Adapter.ReviewedRouteHold = reason;
        f.Adapter.BeforePrepare = () => Assert.Fail("An unavailable hosted route reached repository preparation.");
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        string by = f.Estate.OperatorId;

        Assert.Contains(reason, stop.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", stop.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", stop.Message, StringComparison.Ordinal);
        OperatorHeldItem item = Assert.Single(f.Service.OperatorActItems(by).Held);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.Contains(reason, item.Reason, StringComparison.Ordinal);
        Assert.Null(item.LocalPreviewAvailable);
        Assert.EndsWith("--cancel <reason>", item.Clears, StringComparison.Ordinal);
        Assert.False(f.Service.OperatorRequestDone(item.Subject.Id, new(by, Expected: item.Subject.Hash)).Ok);
        Assert.False(f.Service.ChangesObserve(new(operation, by) { Resume = true }).Ok);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoredHostedStopSuppressesCommandsWhenItsRecordedRouteIsUnavailable(bool possibleHandoff)
    {
        using var f = new Fixture();
        f.Grant();
        string by = f.Estate.OperatorId;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        using (var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null))
        {
            Approve(f, operation, signer);
            if (possibleHandoff)
            {
                f.Adapter.Uncertain = true;
                Assert.Equal("uncertain", f.Service.ChangesObserve(new(operation, by) { Resume = true }).Status);
            }
        }

        const string hold = "Wait for hosted qualification.";
        f.Adapter.ReviewedRouteHold = hold;
        f.Reopen();

        OperatorHeldItem item = Assert.Single(f.Service.OperatorActItems(by).Held);
        Assert.Equal(possibleHandoff ? OperatorHeldItem.EffectReconcile : OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.Null(item.LocalPreviewAvailable);
        Assert.Contains(possibleHandoff ? "original provider repository" : hold, item.Reason, StringComparison.Ordinal);
        if (possibleHandoff) Assert.Empty(item.Clears);
        else Assert.EndsWith("--cancel <reason>", item.Clears, StringComparison.Ordinal);
        Assert.False(f.Service.ChangesObserve(new(operation, by) { Resume = true }).Ok);
        Assert.Equal(possibleHandoff ? 1 : 0, f.Adapter.Pushes);
    }

    [Fact]
    public void MatchingHostedRefsAtAReplacedRepositoryDoNotReconcileAnUncertainPush()
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        string by = f.Estate.OperatorId;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);
        f.Adapter.Uncertain = true;
        Assert.Equal("uncertain", f.Service.ChangesObserve(new(operation, by) { Resume = true }).Status);
        f.Adapter.RemoteHead = Head;
        string original = f.Adapter.ReceiverIdentity;
        f.Adapter.ReceiverIdentity = "fixture-provider/widget/replacement";

        ChangeResponse wrong = f.Service.ChangesObserve(new(operation, by));

        Assert.False(wrong.Ok);
        Assert.Equal("uncertain", wrong.Status);
        Assert.Null(wrong.Observation);
        f.Adapter.ReceiverIdentity = original;
        Assert.True(f.Service.ChangesObserve(new(operation, by)).Ok);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public async Task ADesktopPushReviewAndDirectApprovalAgreeWhenTheStopIsCanceled()
    {
        using var f = new Fixture();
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

        Assert.True(f.Service.ChangesObserve(new(operation, by, "Cancel the unneeded topic push.")).Ok);
        f.Service.RenderedCutReview = (_, _) => throw new InvalidOperationException("A canceled effect reached the signer.");
        Assert.DoesNotContain(f.Service.OperatorActItems(by).Held, item => item.Subject.Id == request.Id);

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
    public void AResumedPushStillRefusesAnUnsuccessfulScanAndCanRetryBeforeDispatch()
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        string operation = stop.Operation!.Id;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);
        var resume = new ChangesObserveRequest(operation, f.Estate.OperatorId) { Resume = true };
        f.Scanner.Result = new("scanner", "1.2.3", Basis + ".." + Head, "findings", 1);

        ChangeResponse failed = f.Service.ChangesObserve(resume);

        Assert.Equal("known-failure", failed.Status);
        Assert.Contains("did not pass", failed.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        f.Scanner.Result = null;
        ChangeResponse pushed = f.Service.ChangesObserve(resume);
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void ACloseCannotAuthorizeARetryThatFindsAnotherExposureSource()
    {
        using var f = new Fixture();
        const string path = "docs/releases/1.0.0/release-notes.md";
        byte[] notes = Encoding.UTF8.GetBytes("A proposed change quoted from the estate.\n");
        RecordEnvelope ask = f.Estate.Add("ask", f.Estate.BuilderId, $$"""
            {"to":"{{f.Estate.OperatorId}}","question":"A proposed change.","recommendation":"Review the proposal.",
             "consequence":"The release waits.","state":"open"}
            """);
        f.Service.Providers.Register(new ChangeHistory());
        f.Service.Providers.Register(new ReleaseGateSource(Head, file => file == path ? notes : null));
        f.Adapter.Paths = new Dictionary<string, IReadOnlyList<string>> { [Head] = [path] };
        ChangeResponse stop = f.Service.ChangesPush(f.Push);
        Assert.StartsWith("operation.exposure", stop.Problem?.Code, StringComparison.Ordinal);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer);
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };
        f.Scanner.Result = new("scanner", "1.2.3", Basis + ".." + Head, "findings", 1);
        Assert.Equal("known-failure", f.Service.ChangesObserve(resume).Status);

        f.Scanner.Result = null;
        ReleaseNoteExposure.Remember(f.Service.Session.Home, f.Estate.Estate.Id, notes, [ask.Reference]);
        ChangeResponse widened = f.Service.ChangesObserve(resume);

        Assert.False(widened.Ok);
        Assert.StartsWith("operation.exposure", widened.Problem?.Code, StringComparison.Ordinal);
        Assert.Contains(widened.Problem!.Findings, fact => fact.Location.Contains(ask.Reference.ToString(), StringComparison.Ordinal));
        Assert.NotEqual(stop.Operation.Id, widened.Operation!.Id);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Contains(widened.Operation.Id, f.Service.ChangesObserve(resume).Message, StringComparison.Ordinal);
        Assert.Equal(widened.Operation.Id, f.Service.ChangesPush(f.Push).Operation?.Id);
        Assert.False(f.Service.ChangesObserve(resume with { Operation = widened.Operation.Id }).Ok);
        Approve(f, widened.Operation.Id, signer, rendering =>
        {
            Assert.Contains(widened.Operation.Hash, rendering, StringComparison.Ordinal);
            Assert.Contains(ask.Reference.ToString(), rendering, StringComparison.Ordinal);
            Assert.Contains("Exact test push payload.", rendering, StringComparison.Ordinal);
        });
        ChangeResponse complete = f.Service.ChangesObserve(resume with { Operation = widened.Operation.Id });
        Assert.True(complete.Ok, complete.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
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

    [Fact]
    public void ASeparateExposureStopCanBeResumedWithoutRetryingItsOriginalPassingLine()
    {
        using var f = new Fixture();
        f.Grant();
        f.Scanner.Result = new("scanner", "1.2.3", Basis + ".." + Head, "findings", 1);
        ChangeResponse failed = f.Service.ChangesPush(f.Push);
        Assert.Equal("known-failure", failed.Status);
        f.Scanner.Result = null;
        var retry = f.Push with { Reconciliation = "The earlier scan refused before dispatch." };
        ChangeResponse stop = f.Service.ChangesPush(retry with { By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        string operation = stop.Operation!.Id;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, operation, signer);

        ChangeResponse resumption = f.Service.ChangesObserve(new ChangesObserveRequest(operation, f.Estate.OperatorId) { Resume = true });

        Assert.True(resumption.Ok, resumption.Message);
        EstateModel model = f.Service.Session.Load();
        Assert.Equal(operation, model.Chain(model.ById[resumption.Operation!.Id])[0]);
        Assert.Equal(failed.Operation!.Id, model.Latest(model.ById[failed.Operation.Id]).Id);
        Assert.False(f.Service.ChangesPush(retry).Ok);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("records/batch", "Add the signed estate record.", false)]
    [InlineData("work/topic", "Change the product topic.", true)]
    public void AStandalonePushPresentsItsExactRangePayloadAndDestinationBeforeApproval(string branch, string payload, bool existingTopic)
    {
        using var f = new Fixture();
        f.Grant();
        string? remoteHead = existingTopic ? Basis : null;
        f.Adapter.PreparedRemoteHead = remoteHead;
        string patch = $"commit {Head}\n+{payload}\n";
        f.Adapter.Outgoing = patch;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { Branch = branch, By = f.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stop.Problem?.Code);
        var resume = new ChangesObserveRequest(stop.Operation!.Id, f.Estate.OperatorId) { Resume = true };
        Assert.False(f.Service.ChangesObserve(resume).Ok);
        Assert.Equal(0, f.Adapter.Pushes);

        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        RecordEnvelope close = Approve(f, stop.Operation.Id, signer, rendering =>
        {
            using JsonDocument document = JsonDocument.Parse(rendering);
            JsonElement operation = Assert.Single(document.RootElement.GetProperty("records").EnumerateArray(),
                value => value.GetProperty("id").ValueEquals(stop.Operation.Id));
            Assert.Equal(stop.Operation.Hash, operation.GetProperty("hash").GetString());
            JsonElement target = operation.GetProperty("body").GetProperty("target");
            Assert.Equal("Example/widget", target.GetProperty("destination").GetString());
            Assert.Equal("https://example.invalid/Example/widget", target.GetProperty("effectiveDestination").GetString());
            Assert.Equal("2", target.GetProperty("receiverIdentityVersion").GetString());
            Assert.Equal(Vericairn.Records.Hashing.ContentHash.Sha256(Encoding.UTF8.GetBytes(f.Adapter.ReceiverIdentity)),
                target.GetProperty("providerRepository").GetString());
            Assert.Equal(branch, target.GetProperty("branch").GetString());
            Assert.Equal("main", target.GetProperty("target").GetString());
            Assert.Equal(Basis, target.GetProperty("targetHead").GetString());
            Assert.Equal(Basis, target.GetProperty("base").GetString());
            Assert.Equal(remoteHead ?? "", target.GetProperty("remoteHead").GetString());
            Assert.Equal(Head, target.GetProperty("head").GetString());
            JsonElement file = Assert.Single(document.RootElement.GetProperty("files").EnumerateArray());
            Assert.Equal("Outgoing commit range and payload", file.GetProperty("name").GetString());
            Assert.Equal(patch, file.GetProperty("text").GetString());
            Assert.Equal(file.GetProperty("hash").GetString(), target.GetProperty("pushPayloadHash").GetString());
        });
        Assert.Equal(0, f.Adapter.Pushes);
        ChangeResponse completed = f.Service.ChangesObserve(resume);
        Assert.True(completed.Ok, completed.Message);
        Assert.Contains(f.Service.Session.Load().ById[completed.Operation!.Id].Body.GetProperty("evidence").EnumerateArray(),
            evidence => evidence.TryGetProperty("hash", out JsonElement hash) && hash.ValueEquals(close.ComputedHash));
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedPreparationReplacesTheStopBeforeAnotherApproval(bool changeHeads)
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer);
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };

        f.Scanner.BeforeScan = () =>
        {
            if (changeHeads)
            {
                f.Adapter.TargetHead = Merged;
                f.Adapter.PreparedRemoteHead = Basis;
            }
            f.Adapter.Outgoing = $"commit {Head}\n+Replacement push material.\n";
            f.Scanner.BeforeScan = null;
        };
        ChangeResponse replacement = f.Service.ChangesObserve(resume);
        Assert.StartsWith("operation.exposure", replacement.Problem?.Code, StringComparison.Ordinal);
        Assert.NotEqual(stop.Operation.Id, replacement.Operation!.Id);
        Assert.Equal(replacement.Operation.Id, f.Service.ChangesPush(f.Push).Operation!.Id);
        Assert.Equal(replacement.Operation.Id, f.Service.ChangesObserve(resume with { Resume = false }).Operation!.Id);
        Assert.Contains(replacement.Operation.Id, f.Service.ChangesObserve(resume).Message, StringComparison.Ordinal);
        var fresh = resume with { Operation = replacement.Operation.Id };
        Assert.False(f.Service.ChangesObserve(fresh).Ok);
        Assert.Equal(0, f.Adapter.Pushes);
        Approve(f, replacement.Operation.Id, signer, rendering =>
        {
            Assert.Contains(replacement.Operation.Hash, rendering, StringComparison.Ordinal);
            Assert.Contains("Replacement push material.", rendering, StringComparison.Ordinal);
            Assert.DoesNotContain("Exact test push payload.", rendering, StringComparison.Ordinal);
            if (changeHeads) Assert.Contains(Merged, rendering, StringComparison.Ordinal);
        });
        ChangeResponse complete = f.Service.ChangesObserve(fresh);
        Assert.True(complete.Ok, complete.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedEffectiveDestinationRequiresReviewEvenWithIdenticalRefs(bool atHandoff)
    {
        using var f = new Fixture();
        f.Grant();
        const string first = "https://example.invalid/first.git";
        const string second = "https://example.invalid/second.git";
        f.Provider.Remote = first;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer, rendering => Assert.Contains(first, rendering, StringComparison.Ordinal));
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };
        if (atHandoff)
            f.Adapter.BeforeHandoff = () => f.Provider.Remote = second;
        else
            f.Provider.Remote = second;

        ChangeResponse replacement = f.Service.ChangesObserve(resume);

        AssertReplacedBeforeDispatch(f, stop, replacement);
        Approve(f, replacement.Operation!.Id, signer, rendering => Assert.Contains(second, rendering, StringComparison.Ordinal));
        ChangeResponse complete = f.Service.ChangesObserve(resume with { Operation = replacement.Operation.Id });
        Assert.True(complete.Ok, complete.Message);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void ATargetMoveDetectedByTheAdapterSettlesWithoutDispatchAndCreatesAReview()
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer);
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };
        f.Adapter.BeforeHandoff = () => f.Adapter.TargetHead = Merged;

        ChangeResponse replacement = f.Service.ChangesObserve(resume);

        AssertReplacedBeforeDispatch(f, stop, replacement);
        Approve(f, replacement.Operation!.Id, signer, rendering => Assert.Contains(Merged, rendering, StringComparison.Ordinal));
        ChangeResponse complete = f.Service.ChangesObserve(resume with { Operation = replacement.Operation.Id });
        Assert.True(complete.Ok, complete.Message);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void AnUnrenderableLateMoveRequiresCancellationEvenIfTheOldPinsReturn()
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer);
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };
        string? outgoing = f.Adapter.Outgoing;
        f.Adapter.BeforeHandoff = () =>
        {
            f.Adapter.TargetHead = Merged;
            f.Adapter.Outgoing = null;
        };

        ChangeResponse refused = f.Service.ChangesObserve(resume);

        Assert.Equal("known-failure", refused.Status);
        Assert.Contains("Nothing was dispatched", refused.Message, StringComparison.Ordinal);
        f.Adapter.BeforeHandoff = null;
        f.Adapter.TargetHead = Basis;
        f.Adapter.Outgoing = outgoing;
        Assert.Contains("Cancel the held intent", f.Service.ChangesObserve(resume).Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void ADirectPreparationRefusalInvalidatesAnApprovalEvenIfTheOldPinsReturn()
    {
        using var f = new Fixture();
        f.Grant();
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        Approve(f, stop.Operation!.Id, signer);
        var resume = new ChangesObserveRequest(stop.Operation.Id, f.Estate.OperatorId) { Resume = true };
        f.Adapter.BeforePrepare = () => throw new ProviderRefusedException("The reviewed target is unavailable.");

        ChangeResponse refused = f.Service.ChangesObserve(resume);
        Assert.Equal("known-failure", refused.Status);
        f.Adapter.BeforePrepare = null;

        ChangeResponse restored = f.Service.ChangesObserve(resume);
        Assert.False(restored.Ok);
        Assert.Contains("--cancel", restored.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void FailedReplacementWriteLeavesTheEarlierApprovalInvalidatedWhenItsPinsReturn()
    {
        using var f = new Fixture();
        f.Grant();
        string by = f.Estate.OperatorId;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        string operation = stop.Operation!.Id;
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        RecordEnvelope approval = Approve(f, operation, signer);
        var resume = new ChangesObserveRequest(operation, by) { Resume = true };
        f.Adapter.TargetHead = Merged;

        int interrupted = 0;
        f.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope is { Type: "operation", Supersedes: null }
                && EstateModel.BodyString(record.Envelope, "identity")?.EndsWith(":exposure:" + operation, StringComparison.Ordinal) == true))
            {
                interrupted++;
                throw new IOException("The replacement operation could not be stored.");
            }
        };
        Assert.False(f.Service.ChangesObserve(resume).Ok);
        Assert.Equal(1, interrupted);
        f.Service.BeforeValidatingRecords = null;

        f.Adapter.TargetHead = Basis;
        ChangeResponse refused = f.Service.ChangesObserve(resume);
        Assert.False(refused.Ok);
        Assert.Contains("--cancel", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope latest = model.Latest(model.ById[operation]);
        Assert.Equal("known-failure", EstateModel.BodyString(latest, "status"));
        Assert.True(latest.Body.GetProperty("target").GetProperty("effectReviewInvalidated").ValueEquals("true"));
        Assert.All(model.Chain(latest), id => Assert.False(model.ById[id].Body.TryGetProperty("dispatchedAt", out _)));
        Assert.Contains(model.Current("operator-request-close"), close => close.Reference == approval.Reference);
        Assert.Single(model.OfType("operation"), candidate => OutwardExposure.IsStop(candidate));
    }

    private static void AssertReplacedBeforeDispatch(Fixture f, ChangeResponse stop, ChangeResponse replacement)
    {
        Assert.StartsWith("operation.exposure", replacement.Problem?.Code, StringComparison.Ordinal);
        Assert.NotEqual(stop.Operation!.Id, replacement.Operation!.Id);
        Assert.Equal(0, f.Adapter.Pushes);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope settled = model.Latest(model.ById[stop.Operation.Id]);
        Assert.Equal("known-failure", EstateModel.BodyString(settled, "status"));
        Assert.All(model.Chain(settled), id => Assert.False(model.ById[id].Body.TryGetProperty("dispatchedAt", out _)));
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingPayloadHoldsThePushBeforeOrAfterApproval(bool afterApproval)
    {
        using var f = new Fixture();
        f.Grant();
        if (!afterApproval) f.Adapter.Outgoing = null;
        ChangeResponse stop = f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId });
        RecordEnvelope operation = f.Service.Session.Load().ById[stop.Operation!.Id];
        RecordEnvelope request = Assert.Single(f.Service.Session.Load().Current("operator-request"), item => item.Subject == operation.Reference);
        using var signer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        if (afterApproval)
        {
            Approve(f, operation.Id, signer);
            string hash = operation.Body.GetProperty("target").GetProperty("pushPayloadHash").GetString()!;
            File.Delete(Path.Combine(f.Service.Session.Home, "estates", f.Estate.Estate.Id, "change-push-payloads", hash["sha256:".Length..]));
        }
        else
        {
            Assert.Contains("could not be rendered", stop.Message, StringComparison.Ordinal);
            Assert.Equal("true", operation.Body.GetProperty("target").GetProperty("effectReviewUnavailable").GetString());
            f.Service.RenderedCutReview = (_, _) => throw new InvalidOperationException("Incomplete material reached the signer.");
            Assert.False(f.Service.OperatorRequestDone(request.Id, new(f.Estate.OperatorId, Expected: request.ComputedHash)).Ok);
        }

        ChangeResponse held = f.Service.ChangesObserve(new(operation.Id, f.Estate.OperatorId));
        Assert.Contains("could not be rendered", held.Message, StringComparison.Ordinal);
        Assert.Contains("--cancel", held.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", held.Message, StringComparison.Ordinal);
        Assert.False(f.Service.ChangesObserve(new(operation.Id, f.Estate.OperatorId) { Resume = true }).Ok);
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
