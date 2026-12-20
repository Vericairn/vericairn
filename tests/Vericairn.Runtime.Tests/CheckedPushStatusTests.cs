// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class CheckedPushStatusTests
{
    private const string Destination = "Example/widget";
    private const string Branch = "work/change";
    private const string Target = "main";

    [Fact]
    public void ACompletePushPublishesItsExactStatusOnlyAfterTheObservedSuccessIsRecorded()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Provider.BeforeCheckedPushStatus = (destination, head) =>
        {
            Assert.Equal(Destination, destination);
            Assert.Equal(Head, head);
            Assert.Equal(Head, fixture.Adapter.RemoteHead);
            RecordEnvelope push = fixture.Current("change-push");
            Assert.Equal("observed-success", EstateModel.BodyString(push, "status"));
            Assert.Contains("Request success", Evidence(push), StringComparison.Ordinal);
        };

        ChangeResponse result = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(result.Ok, result.Message);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        RecordEnvelope observation = StatusObservation(fixture);
        Assert.Equal("observed-success", EstateModel.BodyString(observation, "status"));
        RecordWritten operation = Assert.IsType<RecordWritten>(result.Operation);
        Assert.Equal(operation.Id, Field(observation, "operation"));
        Assert.Contains("host confirmed success", Evidence(observation), StringComparison.Ordinal);
        Assert.True(fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId)).Ok);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);

        fixture.Adapter.RemoteHead = Basis;
        ChangeResponse moved = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));

        Assert.False(moved.Ok);
        Assert.Equal("observed-success", moved.Status);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
    }

    [Fact]
    public void AFailedStatusPreservesThePushAndObservationSetsItAgainWithoutPushingAgain()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Provider.CheckedPushStatusUnavailable = true;

        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal("observed-success", pushed.Status);
        Assert.Contains("host status was not confirmed", pushed.Message, StringComparison.Ordinal);
        RecordEnvelope failed = StatusObservation(fixture);
        Assert.Equal("uncertain", EstateModel.BodyString(failed, "status"));
        Assert.Contains("could not be confirmed", Evidence(failed), StringComparison.Ordinal);
        fixture.Provider.CheckedPushStatusUnavailable = false;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(pushed.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(pushed.Operation, observed.Operation);
        Assert.Equal(1, fixture.Adapter.Pushes);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.Equal("observed-success", EstateModel.BodyString(StatusObservation(fixture), "status"));
    }

    [Fact]
    public void AnExposedObserverCanConfirmThePushWithoutSendingAStatus()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Single(fixture.Provider.CheckedPushRequests);
        fixture.Provider.CheckedPushRequests.Clear();

        using IDisposable context = fixture.Service.ForMcpRequest(principal: fixture.Estate.OperatorId);
        ChangeResponse observed = fixture.Service.ChangesObserve(new(pushed.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Equal(pushed.Operation, observed.Operation);
        Assert.Equal(1, fixture.Adapter.Pushes);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
    }

    [Fact]
    public void AnUnconfirmedPushHasNoStatusUntilTheRemoteConfirmsTheExactHead()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Adapter.Uncertain = true;
        fixture.Adapter.RemoteHead = Basis;
        ChangeResponse uncertain = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.Equal("uncertain", uncertain.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        RecordWritten operation = Assert.IsType<RecordWritten>(uncertain.Operation);
        ChangeResponse mismatch = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));
        Assert.False(mismatch.Ok);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        fixture.Adapter.RemoteHead = Head;
        ChangeResponse reconciled = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));
        Assert.True(reconciled.Ok, reconciled.Message);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
    }

    [Fact]
    public void AScanThatStopsBeforeDispatchCannotPublishCheckedPushStatus()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Scanner.BeforeScan = () => fixture.Provider.Remote = "https://example.invalid/other";

        ChangeResponse stopped = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.False(stopped.Ok);
        Assert.Contains("changed before the checked push", stopped.Message, StringComparison.Ordinal);
        RecordWritten operation = Assert.IsType<RecordWritten>(stopped.Operation);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        fixture.Provider.Remote = null;
        fixture.Adapter.RemoteHead = Head;
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain("Request success", Evidence(fixture.Current("change-push")), StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusedDispatchJournalClaimCannotAuthorizeStatusOnAnAlreadyPresentHead()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Adapter.RemoteHead = Head;
        fixture.Scanner.BeforeScan = () =>
        {
            RecordEnvelope attempt = fixture.Current("change-push");
            string journal = Path.Combine(Path.GetDirectoryName(fixture.Service.Session.Live.Path)!, "effect-dispatch");
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "claimed-" + attempt.Id), "Unconfirmed journal claim");
        };

        ChangeResponse stopped = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.False(stopped.Ok);
        Assert.Equal("known-failure", stopped.Status);
        Assert.Contains("dispatch journal could not record the exact claim", stopped.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        RecordWritten operation = Assert.IsType<RecordWritten>(stopped.Operation);
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));

        RecordWritten observation = Assert.IsType<RecordWritten>(observed.Observation);
        Assert.Equal(Head, Field(fixture.Service.Session.Load().ById[observation.Id], "remoteObserved"));
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain("Request success", Evidence(fixture.Current("change-push")), StringComparison.Ordinal);
    }

    [Fact]
    public void ATransportThatRefusedToStartCannotAuthorizeStatusOnAnAlreadyPresentHead()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Adapter.RemoteHead = Head;
        fixture.Adapter.BeforePush = () => throw new ProviderRefusedException("The fixture transport did not start.");

        ChangeResponse refused = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.Equal("known-failure", refused.Status);
        Assert.Equal(0, fixture.Adapter.Pushes);
        RecordWritten operation = Assert.IsType<RecordWritten>(refused.Operation);
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStatusEligiblePushScansPastAnUnprovenHistoricalBasis(bool recordedDispatch)
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        RecordEnvelope prior = RecordHistoricalPush(fixture, product, fromMergeBase: true, recordedDispatch);
        fixture.Adapter.RemoteHead = Head;
        fixture.Adapter.PreparedRemoteHead = Head;
        fixture.Adapter.ChooseBase = candidates => candidates.Contains(Head, StringComparer.Ordinal) ? Head : Basis;

        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product, Head = Merged });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.DoesNotContain(Head, fixture.Adapter.Recorded[0]);
        RecordWritten operation = Assert.IsType<RecordWritten>(pushed.Operation);
        RecordEnvelope result = fixture.Service.Session.Load().ById[operation.Id];
        Assert.Equal("merge-base", Field(result, "basis"));
        Assert.True(Changes.PushCoverage.Complete(fixture.Service.Session.Load(), prior, Target));
        Assert.Equal(new[] { (Destination, Merged) }, fixture.Provider.CheckedPushRequests);
    }

    [Fact]
    public void ObservingAnIncompleteHistoricalPushNeverPublishesItsStatus()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        RecordEnvelope push = RecordHistoricalPush(fixture, product, fromMergeBase: false, recordedDispatch: true);
        fixture.Adapter.RemoteHead = Head;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(push.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain(fixture.Service.Session.Load().Current("operation"), operation => Field(operation, "observation") == "push-status");
    }

    [Theory]
    [InlineData("undeclared")]
    [InlineData("missing")]
    [InlineData("other-head")]
    [InlineData("check-run")]
    [InlineData("rules-drift")]
    [InlineData("rules-unavailable")]
    public void RequiredHostStatusGatesAMergeBeforeAnyHostMutation(string scenario)
    {
        using var fixture = new Fixture();
        string product = Declare(fixture, includeStatus: scenario != "undeclared");
        fixture.Provider.CheckedPushRules = scenario switch
        {
            "rules-drift" => new(true, Required, false),
            "rules-unavailable" => new(false, [CheckedPushStatus.Context], false),
            _ => new(true, [CheckedPushStatus.Context], false),
        };
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null, scenario == "missing" ? Checks(Head)
            : [.. Checks(Head), Status(scenario == "other-head" ? Basis : Head, commitStatus: scenario != "check-run")]));

        ChangeResponse refused = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.False(refused.Ok);
        Assert.Equal("known-failure", refused.Status);
        Assert.Contains(CheckedPushStatus.Context, refused.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Provider.MergedHead);
        Assert.Null(fixture.Provider.EnqueuedHead);
    }

    [Fact]
    public void AnUnmarkedHistoricalRelaxationCannotDisableHostStatus()
    {
        using var fixture = new Fixture();
        JsonObject entry = fixture.Entry("code");
        const string reason = "The test provider cannot publish commit statuses.";
        RecordEnvelope decision = fixture.Estate.Add("decision", fixture.Estate.OperatorId, $$"""
            {"title":"Relax the checked-push status","statement":"Turn off the checked-push status.","summary":"Use the checked merge gate.",
             "synthesis":"The test host lacks commit statuses.","effects":["Allow the declared relaxation."],"affects":[],
             "decidedBy":"{{fixture.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """);
        entry["settings"] = new JsonObject { ["hostStatus"] = "none" };
        entry["relaxations"] = new JsonArray(new JsonObject { ["setting"] = "hostStatus", ["reason"] = reason, ["decision"] = decision.Id });
        string product = fixture.Declare(fixture.Product, entry);
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain(reason, Evidence(fixture.Current("change-push")), StringComparison.Ordinal);
        Assert.True(fixture.Service.ChangesObserve(new(pushed.Operation!.Id, fixture.Estate.OperatorId)).Ok);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);

        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null, Checks(Head)));
        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("known-failure", merged.Status);
        Assert.Contains("declaration's requiredChecks", merged.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Provider.MergedHead);
    }

    [Theory]
    [InlineData("legacy", true)]
    [InlineData("legacy-status", false)]
    [InlineData("list-status", false)]
    public void WithoutThePackOnlyAnOrdinarySingleDeclarationCanMerge(string declaration, bool admitted)
    {
        bool status = declaration != "legacy";
        using var fixture = new Fixture(required: status ? [.. Required, CheckedPushStatus.Context] : Required, checkedCompatibility: false);
        string product = declaration == "list-status" ? fixture.Declare(fixture.Product, fixture.Entry("code")) : fixture.Product;
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.Context], false);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null,
            status ? [.. Checks(Head), Status(Head)] : Checks(Head)));

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal(admitted ? "observed-success" : "known-failure", merged.Status);
        Assert.Equal(admitted ? Head : null, fixture.Provider.MergedHead);
        if (admitted)
        {
            Assert.Equal("passed", merged.CheckStatus);
            ChangeResponse recovered = fixture.Service.ChangesObserve(new(merged.Operation!.Id, fixture.Estate.OperatorId));
            Assert.Equal("passed", recovered.CheckStatus);
        }
    }

    [Fact]
    public void ADirectMergeChecksTheStatusOnThePullRequestAndItsOwnChecksOnTheTargetCommit()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.Context], false);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null, [.. Checks(Head), Status(Head)]));

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("observed-success", merged.Status);
        Assert.Equal(Merged, merged.MergeCommit);
        Assert.Equal("passed", merged.CheckStatus);
    }

    [Theory]
    [InlineData("undeclared-job")]
    [InlineData("unrequired-job")]
    [InlineData("requires-raw-status")]
    [InlineData("queue-disabled")]
    [InlineData("missing")]
    [InlineData("failed")]
    [InlineData("wrong-group")]
    [InlineData("passed")]
    public void AQueueRepositoryRequiresTheJobInItsRulesAndOnTheExactLandedCommit(string scenario)
    {
        using var fixture = new Fixture();
        string product = Declare(fixture, queued: true, declareQueueJob: scenario != "undeclared-job");
        fixture.Provider.Memory.QueueRequired = scenario != "queue-disabled";
        fixture.Provider.CheckedPushRules = scenario switch
        {
            "unrequired-job" or "queue-disabled" => new(true, [CheckedPushStatus.Context], scenario != "queue-disabled"),
            "requires-raw-status" => new(true, [CheckedPushStatus.Context, CheckedPushStatus.QueueCheck], true),
            _ => new(true, [CheckedPushStatus.QueueCheck], true),
        };
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null,
            [.. Checks(Head), Status(Head), new(CheckedPushStatus.QueueCheck, Head, "completed", scenario == "queue-disabled" ? "success" : "skipped")]));

        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        string? required = scenario switch
        {
            "undeclared-job" or "unrequired-job" => CheckedPushStatus.QueueCheck,
            "requires-raw-status" => CheckedPushStatus.Context,
            "queue-disabled" => "target rules do not require a queue",
            _ => null,
        };
        if (required is not null)
        {
            Assert.Equal("known-failure", enqueued.Status);
            Assert.Contains(required, enqueued.Message, StringComparison.Ordinal);
            Assert.Null(fixture.Provider.EnqueuedHead);
            Assert.Null(fixture.Provider.MergedHead);
            return;
        }
        Assert.Equal("queued", enqueued.CheckStatus);
        Assert.Equal(Head, fixture.Provider.EnqueuedHead);
        fixture.Provider.Memory.SettleQueue(Destination, "1", "merged");
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged, scenario == "missing" ? Checks(Merged)
            : [.. Checks(Merged), new(CheckedPushStatus.QueueCheck, scenario == "wrong-group" ? Head : Merged, "completed",
                scenario == "failed" ? "failure" : "success")]));

        ChangeResponse landed = fixture.Service.ChangesObserve(new(enqueued.Operation!.Id, fixture.Estate.OperatorId));

        Assert.Equal("observed-success", landed.Status);
        Assert.Equal(scenario switch { "missing" => "pending", "wrong-group" => "uncertain", _ => scenario }, landed.CheckStatus);
    }

    private static ChangeCheck Status(string head, bool commitStatus = true) =>
        new(CheckedPushStatus.Context, head, "completed", "success") { IsCommitStatus = commitStatus };

    private static string Declare(Fixture fixture, bool includeStatus = true, bool queued = false, bool declareQueueJob = true)
    {
        JsonObject entry = fixture.Entry("code");
        if (includeStatus) entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        if (queued) entry["mergeQueue"] = "required";
        if (queued && declareQueueJob) entry["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        return fixture.Declare(fixture.Product, entry);
    }

    private static string? Field(RecordEnvelope operation, string key) =>
        operation.Body.GetProperty("target").TryGetProperty(key, out JsonElement field) ? field.GetString() : null;

    private static string Evidence(RecordEnvelope operation) => operation.Body.GetProperty("evidence").GetRawText();

    private static RecordEnvelope StatusObservation(Fixture fixture) => fixture.Service.Session.Load().Current("operation")
        .Where(operation => Field(operation, "observation") == "push-status").OrderBy(operation => operation.Id, StringComparer.Ordinal).Last();

    private static RecordEnvelope RecordHistoricalPush(Fixture fixture, string productId, bool fromMergeBase, bool recordedDispatch)
    {
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope product = model.ById[productId];
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(product.Body)!);
        RecordEnvelope repository = model.ById[entry.Repository];
        string scanBase = fromMergeBase ? Basis : Head;
        var body = new JsonObject
        {
            ["provider"] = entry.Provider, ["action"] = "change-push",
            ["identity"] = $"{entry.Provider}:{repository.Id}:change-push:{Branch}:{Head}:{entry.Hash[7..]}",
            ["intent"] = "A historical checked push.", ["status"] = "not-started",
            ["target"] = new JsonObject
            {
                ["product"] = product.Id, ["productHash"] = product.ComputedHash, ["repository"] = repository.Id,
                ["repositoryHash"] = repository.ComputedHash, ["destination"] = Destination, ["target"] = Target,
                ["head"] = Head, ["branch"] = Branch, ["base"] = scanBase, ["remoteHead"] = fromMergeBase ? string.Empty : Head, ["targetHead"] = Basis,
                ["declaration"] = entry.Key, ["declarationHash"] = entry.Hash,
            },
            ["requiredChecks"] = JsonSerializer.SerializeToNode(entry.RequiredChecks), ["evidence"] = new JsonArray(),
        };
        RecordEnvelope intent = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), product.Reference);
        body["status"] = recordedDispatch ? "dispatched" : "uncertain";
        body["dispatchedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        body["scan"] = new JsonObject { ["tool"] = "scanner", ["version"] = "1.2.3", ["range"] = scanBase + ".." + Head, ["verdict"] = "passed", ["findingCount"] = 0 };
        RecordEnvelope attempt = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), product.Reference, supersedes: intent.Id);
        body["status"] = "observed-success";
        body["observed"] = new JsonObject { ["summary"] = "The remote held the head.", ["at"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1)) };
        return fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), product.Reference, supersedes: attempt.Id);
    }
}
