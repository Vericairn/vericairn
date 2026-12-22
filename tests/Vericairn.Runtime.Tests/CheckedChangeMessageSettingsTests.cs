// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class CheckedChangeMessageSettingsTests
{
    private const string ApprovalReason = "Allow the transition to the new repository.";
    private const string Trailer = "Reviewed-by: Repository Reviewer <review@example.invalid>";
    private const string ReplacementTrailer = "Signed-off-by: Repository Builder";
    private const string TrailerSetting = "messages.trailer";
    private const string Term = "Tern";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStoredUnapprovedReplacementStillLoadsAndRequiresTheEstateTrailer(bool hasReplacement)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTrailers(f, signing, version: 1);
        JsonObject entry = f.Entry("code");
        if (hasReplacement) SetMessage(entry, "trailer", ReplacementTrailer);
        // The fixture stores signed historical bytes without running the current authoring checks.
        string product = f.Declare(f.Product, signing.Signer, entry);
        f.Reopen();
        Assert.Equal(0, f.Service.Validate().Errors);
        var request = f.Push with { Product = product };
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget\n\n" + ReplacementTrailer)];

        ChangeResponse refused = f.Service.ExerciseCheckedPush(request);

        Assert.False(refused.Ok, refused.Message);
        Assert.Contains("lacks the trailer line estate policy", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);

        string correctedHead = new('d', 40);
        f.Adapter.Commits = [new(correctedHead, "Add the widget\n\n" + Trailer)];
        ChangeResponse pushed = f.Service.ExerciseCheckedPush(request with { Head = correctedHead });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.DoesNotContain(Evidence(f.Current("change-push")), row => row.Contains(TrailerSetting, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnApprovedReplacementIsRecordedByThePushMergeAndObservationsWhenUsed(bool carriesEstateTrailer)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTrailers(f, signing, version: 1);
        string decision = Approval(f, signing);
        JsonObject entry = CheckedMergeEntry(f, queued: false);
        SetMessage(entry, "trailer", ReplacementTrailer, decision);
        string product = f.Declare(f.Product, signing.Signer, entry);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget\n\n" + ReplacementTrailer
            + (carriesEstateTrailer ? "\n" + Trailer : string.Empty))];

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(!carriesEstateTrailer, pushed.Message.Contains(decision, StringComparison.Ordinal));
        CheckApproval(pushed);

        // The merge uses the checked push even after the repository's declaration stops using the approval.
        string mergeProduct = f.Declare(product, signing.Signer, CheckedMergeEntry(f, queued: false));
        SetPullMessage(f, queued: false, requireStatus: true);
        ChangeResponse merged = f.Service.ChangesMerge(f.Merge with { Product = mergeProduct });
        Assert.True(merged.Ok, merged.Message);
        CheckApproval(merged);

        ChangeResponse observed = f.Service.ChangesObserve(new(merged.Operation!.Id, f.Estate.OperatorId));
        Assert.True(observed.Ok, observed.Message);
        CheckApproval(observed);

        void CheckApproval(ChangeResponse change)
        {
            EstateModel model = f.Service.Session.Load();
            foreach (RecordWritten? receipt in new[] { change.Operation, change.Observation })
            {
                RecordEnvelope evidence = model.ById[Assert.IsType<RecordWritten>(receipt).Id];
                if (carriesEstateTrailer)
                    Assert.DoesNotContain(Evidence(evidence), row => row.Contains(decision, StringComparison.Ordinal));
                else
                    AssertApproval(evidence, TrailerSetting, decision);
            }
        }
    }

    [Fact]
    public void ConfirmingAQueuedMergeAfterRetryKeepsTheApprovalFromItsDispatch()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        (string product, string decision) = PushWithTrailerApproval(f, signing, queued: true);

        var request = f.Merge with { Product = product };
        ChangeResponse queued = f.Service.ChangesMerge(request);
        Assert.Equal("queued", queued.CheckStatus);
        AssertApproval(f.Current("change-merge"), TrailerSetting, decision);
        f.Provider.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL");
        Assert.Equal("known-failure", f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId)).Status);
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", ChangesFlowTests.Head, "merged",
            ChangesFlowTests.Merged, PullChecks(f, queued: true, requireStatus: true)));

        ChangeResponse confirmed = f.Service.ChangesMerge(request with { Reconciliation = "The removal was resolved." });

        Assert.Equal("observed-success", confirmed.Status);
        Assert.Equal(1, f.Provider.Memory.Effects);
        AssertApproval(f.Current("change-merge"), TrailerSetting, decision);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope targetRun = model.ById[confirmed.Observation!.Id];
        AssertApproval(targetRun, TrailerSetting, decision);
        AssertTrailerApprovalOnLanding(model, decision);
    }

    internal static (string Product, string Decision) PushWithTrailerApproval(
        ChangesFlowTests.Fixture f, CommitMessageTests.Signing signing, bool queued)
    {
        DeclareTrailers(f, signing, version: 1);
        string decision = Approval(f, signing);
        JsonObject entry = CheckedMergeEntry(f, queued);
        SetMessage(entry, "trailer", ReplacementTrailer, decision);
        string product = f.Declare(f.Product, signing.Signer, entry);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget\n\n" + ReplacementTrailer)];
        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        SetPullMessage(f, queued, requireStatus: true);
        return (product, decision);
    }

    internal static void AssertTrailerApproval(RecordEnvelope operation, string decision) =>
        AssertApproval(operation, TrailerSetting, decision);

    internal static void AssertTrailerApprovalOnLanding(EstateModel model, string decision, string? attempt = null)
    {
        RecordEnvelope landing = Assert.Single(model.Current("operation"), operation =>
            EstateModel.BodyString(operation, "action") == "change-observe"
            && EstateModel.BodyString(operation, "status") == "observed-success"
            && operation.Body.TryGetProperty("target", out JsonElement target)
            && (attempt is null || target.GetProperty("operation").GetString() == attempt)
            && target.TryGetProperty("observation", out JsonElement kind) && kind.GetString() == "pull-request"
            && target.TryGetProperty("state", out JsonElement state) && state.GetString() == "merged");
        Assert.Equal(ChangesFlowTests.Head, landing.Body.GetProperty("target").GetProperty("observedHead").GetString());
        AssertApproval(landing, TrailerSetting, decision);
    }

    [Fact]
    public void OnlyTheSelectedRepositoryWarnsAndRecordsTheApprovalAtDispatch()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        JsonObject code = f.Entry("code");
        SetMessage(code, "blockedTerms", "warn", decision);
        string product = f.Declare(f.Product, signing.Signer, code, f.OtherEntry());
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];

        ChangeResponse refused = f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "tools" });
        Assert.False(refused.Ok);
        Assert.Contains("carries a term", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "code" });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Contains(decision, pushed.Message, StringComparison.Ordinal);
        Assert.Contains(ApprovalReason, pushed.Message, StringComparison.Ordinal);
        RecordEnvelope dispatch = Assert.Single(f.Service.Session.Load().OfType("operation"), operation =>
            EstateModel.BodyString(operation, "action") == "change-push" && EstateModel.BodyString(operation, "status") == "dispatched");
        AssertApproval(dispatch, "messages.blockedTerms", decision);
        AssertJudgmentOnly(Evidence(dispatch));
        AssertApproval(f.Current("change-push"), "messages.blockedTerms", decision);
        Assert.Contains("was pushed and observed", pushed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEstateVersionTwoWarningRecordsTheOperatorsReasonOnALegacyDeclaration()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        JsonObject rule = CommitMessageTests.Rule("level", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = ApprovalReason, ["decision"] = decision,
        });
        rule["version"] = 2;
        CommitMessageTests.Declare(f.Estate, signing, "message-level", rule);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Contains(ApprovalReason, pushed.Message, StringComparison.Ordinal);
        AssertApproval(f.Current("change-push"), "messages.blockedTerms", decision);
    }

    [Fact]
    public void AnAppliedWarningKeepsItsDecisionWithoutCopyingCredentialShapedTextIntoEvidence()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        string inert = "sk-" + new string('x', 36);
        JsonObject rule = CommitMessageTests.Rule("level", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = "Transition reference " + inert, ["decision"] = decision,
        });
        rule["version"] = 2;
        CommitMessageTests.Declare(f.Estate, signing, "message-level", rule);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(pushed.Ok, "The checked push must retain only the safe approval reason.");
        Assert.False(pushed.Message.Contains(inert, StringComparison.Ordinal), "The response contained credential-shaped text.");
        string[] evidence = Evidence(f.Current("change-push"));
        Assert.All(evidence, row => Assert.False(row.Contains(inert, StringComparison.Ordinal), "Evidence contained credential-shaped text."));
        Assert.Contains("Transition reference <secret>", evidence);
        Assert.Contains(evidence, row => row.Contains(decision, StringComparison.Ordinal));
    }

    [Fact]
    public void ACheckedPushStopsWhenItsWarningApprovalChangesBeforeDispatch()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        JsonObject rule = CommitMessageTests.Rule("level", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = ApprovalReason, ["decision"] = decision,
        });
        rule["version"] = 2;
        CommitMessageTests.Declare(f.Estate, signing, "message-warning", rule);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];
        f.Adapter.BeforeMessages = () =>
        {
            f.Adapter.BeforeMessages = null;
            CommitMessageTests.Declare(f.Estate, signing, "message-refusal",
                CommitMessageTests.Rule("level", CommitMessages.Kind, new() { ["blockedTerms"] = "refuse" }));
        };

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(pushed.Ok);
        Assert.Contains("message policy changed", pushed.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), operation =>
            EstateModel.BodyString(operation, "action") == "change-push" && EstateModel.BodyString(operation, "status") == "dispatched");
        RecordEnvelope failure = f.Current("change-push");
        AssertApproval(failure, "messages.blockedTerms", decision);
        AssertJudgmentOnly(Evidence(failure));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACheckedMergeStopsWhenItsWarningApprovalChangesBeforeDispatch(bool queued)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        JsonObject rule = CommitMessageTests.Rule("level", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = ApprovalReason, ["decision"] = decision,
        });
        rule["version"] = 2;
        CommitMessageTests.Declare(f.Estate, signing, "message-warning", rule);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget")];
        Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        f.Provider.Memory.QueueRequired = queued;
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", ChangesFlowTests.Head,
            "open", null, ChangesFlowTests.Checks(ChangesFlowTests.Head))
        {
            Title = "Add the " + Term + " widget",
            Body = "Further details.",
        });

        bool revised = false;
        f.Service.PolicyClock = new DispatchClock(() =>
        {
            CommitMessageTests.Declare(f.Estate, signing, "message-refusal",
                CommitMessageTests.Rule("level", CommitMessages.Kind, new() { ["blockedTerms"] = "refuse" }));
            revised = true;
        });

        ChangeResponse merged = f.Service.ChangesMerge(f.Merge);

        Assert.True(revised);
        Assert.False(merged.Ok);
        Assert.Contains("message policy changed", merged.Message, StringComparison.Ordinal);
        Assert.Null(f.Provider.MergedHead);
        Assert.Null(f.Provider.EnqueuedHead);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), operation =>
            EstateModel.BodyString(operation, "action") == "change-merge" && EstateModel.BodyString(operation, "status") == "dispatched");
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void ACheckedMergeWithoutBlockedTermsContinuesWhenOnlyTrailersChange(bool queued, int trailerRuleVersion)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        JsonObject declaration = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
        declaration["changes"] = new JsonObject { ["repositories"] = new JsonArray(CheckedMergeEntry(f, queued)) };
        string product = f.Estate.Add("product", f.Estate.OperatorId, declaration.ToJsonString(),
            supersedes: f.Product, signer: signing.Signer).Id;
        Assert.True(f.Service.ExerciseCheckedPush(f.Push with { Product = product }).Ok);
        SetPullMessage(f, queued, requireStatus: true);

        bool revised = false;
        f.Service.PolicyClock = new DispatchClock(() =>
        {
            DeclareTrailers(f, signing, trailerRuleVersion);
            CommitMessages.Settings current = CommitMessages.In(f.Estate.Load(), DateTimeOffset.UtcNow);
            Assert.True(current.RequiresTrailers);
            Assert.Empty(current.Lists);
            revised = true;
        });

        ChangeResponse result = f.Service.ChangesMerge(f.Merge with { Product = product });

        Assert.True(revised);
        Assert.Equal(queued ? "dispatched" : "observed-success", result.Status);
        Assert.Equal(queued ? "queued" : "passed", result.CheckStatus);
        Assert.Equal(!queued, result.Ok);
        Assert.Equal(1, f.Provider.Calls);
        Assert.Equal(ChangesFlowTests.Head, queued ? f.Provider.EnqueuedHead : f.Provider.MergedHead);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void ACheckedMergeStopsWhenItsTrailerExemptionsChangeBeforeDispatch(bool queued, int trailerRuleVersion)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        JsonObject declaration = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
        declaration["changes"] = new JsonObject { ["repositories"] = new JsonArray(CheckedMergeEntry(f, queued)) };
        string product = f.Estate.Add("product", f.Estate.OperatorId, declaration.ToJsonString(),
            supersedes: f.Product, signer: signing.Signer).Id;
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        CommitMessageTests.Declare(f.Estate, signing, "message-warning", CommitMessageTests.Rule("level", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = ApprovalReason, ["decision"] = decision,
        }, version: 2));
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget")];
        Assert.True(f.Service.ExerciseCheckedPush(f.Push with { Product = product }).Ok);
        SetPullMessage(f, queued, requireStatus: true);

        bool revised = false;
        f.Service.PolicyClock = new DispatchClock(() =>
        {
            DeclareTrailers(f, signing, trailerRuleVersion);
            revised = true;
        });

        ChangeResponse result = f.Service.ChangesMerge(f.Merge with { Product = product });

        Assert.True(revised);
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        Assert.Contains("message policy changed", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Null(f.Provider.MergedHead);
        Assert.Null(f.Provider.EnqueuedHead);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), operation =>
            EstateModel.BodyString(operation, "action") == "change-merge" && EstateModel.BodyString(operation, "status") == "dispatched");
        AssertApproval(f.Current("change-merge"), "messages.blockedTerms", decision);
    }

    [Theory]
    [InlineData("push", "empty")]
    [InlineData("push", "clean")]
    [InlineData("push", "legacy warning")]
    [InlineData("merge", "empty")]
    [InlineData("merge", "clean")]
    [InlineData("merge", "legacy warning")]
    [InlineData("enqueue", "empty")]
    [InlineData("enqueue", "clean")]
    [InlineData("enqueue", "legacy warning")]
    public void EveryPreparedMessageJudgmentIsRecheckedBeforeDispatch(string route, string initialJudgment)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        if (initialJudgment == "clean")
            CommitMessageTests.Declare(f.Estate, signing, "original-terms",
                CommitMessageTests.Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray("Petrel") }));
        if (initialJudgment == "legacy warning")
        {
            DeclareTerms(f, signing);
            CommitMessageTests.Declare(f.Estate, signing, "message-warning",
                CommitMessageTests.Rule("level", CommitMessages.Kind, new() { ["blockedTerms"] = "warn" }));
        }
        if (route == "push") f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];
        else
        {
            f.SeedPull();
            SetPullMessage(f, queued: route == "enqueue");
        }

        bool revised = false;
        f.Service.PolicyClock = new DispatchClock(() =>
        {
            if (initialJudgment == "legacy warning")
                CommitMessageTests.Declare(f.Estate, signing, "message-refusal",
                    CommitMessageTests.Rule("level", CommitMessages.Kind, new() { ["blockedTerms"] = "refuse" }));
            else DeclareTerms(f, signing);
            revised = true;
        });

        ChangeResponse result = route == "push" ? f.Service.ExerciseCheckedPush(f.Push) : f.Service.ChangesMerge(f.Merge);

        Assert.True(revised);
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        Assert.Contains("message policy changed", result.Message, StringComparison.Ordinal);
        Assert.Equal(route == "push" ? 0 : 1, f.Adapter.Pushes);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Equal("known-failure", EstateModel.BodyString(f.Current(route == "push" ? "change-push" : "change-merge"), "status"));
    }

    [Theory]
    [InlineData("push")]
    [InlineData("merge")]
    [InlineData("enqueue")]
    public void AnUnconfirmedEffectKeepsTheWarningAndApprovalWithoutClaimingCompletion(string route)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        CommitMessageTests.Declare(f.Estate, signing, "message-warning", CommitMessageTests.Rule("level", CommitMessages.Kind, new()
        {
            ["blockedTerms"] = "warn", ["reason"] = ApprovalReason, ["decision"] = decision,
        }, version: 2));
        if (route == "push")
        {
            f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];
            f.Adapter.Uncertain = true;
        }
        else
        {
            f.SeedPull();
            SetPullMessage(f, queued: route == "enqueue");
            if (route == "enqueue") f.Provider.AfterEffect = () => f.Provider.QueueUnavailable = true;
            else f.Provider.Uncertain = true;
        }

        ChangeResponse result = route == "push" ? f.Service.ExerciseCheckedPush(f.Push) : f.Service.ChangesMerge(f.Merge);

        Assert.False(result.Ok);
        Assert.Equal("uncertain", result.Status);
        RecordEnvelope uncertain = f.Current(route == "push" ? "change-push" : "change-merge");
        AssertApproval(uncertain, "messages.blockedTerms", decision);
        AssertJudgmentOnly([.. Evidence(uncertain), result.Message]);
    }

    private static void DeclareTrailers(ChangesFlowTests.Fixture f, CommitMessageTests.Signing signing, int version)
    {
        JsonNode trailer = version == 1 ? JsonValue.Create(Trailer)!
            : new JsonArray(Trailer, "Reviewed-by: Another Reviewer <another@example.invalid>");
        JsonObject rule = CommitMessageTests.Rule("trailer", CommitMessages.Kind, new() { ["trailer"] = trailer }, version);
        if (version == 2) rule[CommitMessages.ReaderMarker] = true;
        CommitMessageTests.Declare(f.Estate, signing, "message-trailers", rule);
    }

    private static JsonObject CheckedMergeEntry(ChangesFlowTests.Fixture f, bool queued)
    {
        JsonObject entry = f.Entry("code");
        entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        if (queued)
        {
            entry["mergeQueue"] = "required";
            entry["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        }
        return entry;
    }

    private static IReadOnlyList<ChangeCheck> PullChecks(ChangesFlowTests.Fixture f, bool queued, bool requireStatus)
    {
        f.Provider.Memory.QueueRequired = queued;
        IReadOnlyList<ChangeCheck> checks = ChangesFlowTests.Checks(ChangesFlowTests.Head);
        if (!requireStatus) return checks;

        f.Provider.CheckedPushRules = new(true, [queued ? CheckedPushStatus.QueueCheck : CheckedPushStatus.Context], queued);
        return [.. checks, new ChangeCheck(CheckedPushStatus.Context, ChangesFlowTests.Head, "completed", "success") { IsCommitStatus = true }];
    }

    private static void SetPullMessage(ChangesFlowTests.Fixture f, bool queued, bool requireStatus = false)
    {
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", ChangesFlowTests.Head,
            "open", null, PullChecks(f, queued, requireStatus))
        {
            Title = "Add the " + Term + " widget",
            Body = "Further details.",
        });
    }

    private static void AssertJudgmentOnly(string[] evidence)
    {
        Assert.Contains(evidence, line => line.Contains("Warned", StringComparison.Ordinal));
        foreach (string effect in new[] { "pushed", "merged", "enqueued" })
            Assert.DoesNotContain(evidence, line => line.Contains("The change was " + effect, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class DispatchClock(Action revise) : TimeProvider
    {
        private Action? afterSnapshot = revise;

        public override DateTimeOffset GetUtcNow()
        {
            Interlocked.Exchange(ref afterSnapshot, null)?.Invoke();
            return base.GetUtcNow();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectAndQueuedMergesUseTheRepositoryWarnLevel(bool queued)
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        string decision = Approval(f, signing);
        JsonObject entry = CheckedMergeEntry(f, queued);
        SetMessage(entry, "blockedTerms", "warn", decision);
        string product = f.Declare(f.Product, signing.Signer, entry);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget")];
        Assert.True(f.Service.ExerciseCheckedPush(f.Push with { Product = product }).Ok);
        Assert.DoesNotContain(Evidence(f.Current("change-push")), line => line.Contains(decision, StringComparison.Ordinal));

        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", ChangesFlowTests.Head, "open", null, PullChecks(f, queued, requireStatus: true))
        {
            Title = queued ? "Add the widget" : "Add the " + Term + " widget",
            Body = queued ? "Changes to the " + Term + " widget." : "Further details.",
        });

        ChangeResponse merged = f.Service.ChangesMerge(f.Merge with { Product = product });
        Assert.Equal(ChangesFlowTests.Head, queued ? f.Provider.EnqueuedHead : f.Provider.MergedHead);
        Assert.Contains(decision, merged.Message, StringComparison.Ordinal);
        AssertApproval(f.Current("change-merge"), "messages.blockedTerms", decision);
    }

    [Fact]
    public void ARepositoryCanRefuseAnEstateWarning()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        DeclareTerms(f, signing);
        CommitMessageTests.Declare(f.Estate, signing, "message-level",
            CommitMessageTests.Rule("level", CommitMessages.Kind, new() { ["blockedTerms"] = "warn" }));
        JsonObject entry = f.Entry("code");
        SetMessage(entry, "blockedTerms", "refuse");
        string product = f.Declare(f.Product, signing.Signer, entry);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the " + Term + " widget")];

        ChangeResponse refused = f.Service.ExerciseCheckedPush(f.Push with { Product = product });
        Assert.False(refused.Ok);
        Assert.Contains("carries a term", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void TheRepositoryCanRequireItsOwnTrailer()
    {
        using var f = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(f.Estate);
        JsonObject entry = f.Entry("code");
        SetMessage(entry, "trailer", Trailer);
        string product = f.Declare(f.Product, signing.Signer, entry);
        f.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget")];

        ChangeResponse refused = f.Service.ExerciseCheckedPush(f.Push with { Product = product });
        Assert.False(refused.Ok);
        Assert.Contains("trailer", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void ARemovedTrailerIsReportedWhenNeededAndStillNeedsACompleteRead()
    {
        Check("missing", pushed: true, used: true);
        Check("present", pushed: true, used: false);
        Check("unreadable", pushed: false, used: false);

        static void Check(string commit, bool pushed, bool used)
        {
            using var f = new ChangesFlowTests.Fixture();
            using var signing = new CommitMessageTests.Signing(f.Estate);
            CommitMessageTests.Declare(f.Estate, signing, "trailers",
                CommitMessageTests.Rule("trailer", CommitMessages.Kind, new() { ["trailer"] = Trailer }));
            string decision = Approval(f, signing);
            JsonObject entry = f.Entry("code");
            SetMessage(entry, "trailer", "none", decision);
            string product = f.Declare(f.Product, signing.Signer, entry);
            f.Adapter.Commits = commit == "unreadable" ? null :
                [new(ChangesFlowTests.Head, "Add the widget" + (commit == "present" ? "\n\n" + Trailer : string.Empty))];

            ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { Product = product });
            Assert.Equal(pushed, result.Ok);
            Assert.Equal(pushed ? 1 : 0, f.Adapter.Pushes);
            Assert.Equal(used, result.Message.Contains(decision, StringComparison.Ordinal));
            if (used) AssertApproval(f.Current("change-push"), "messages.trailer", decision);
            else Assert.DoesNotContain(Evidence(f.Current("change-push")), line => line.Contains(decision, StringComparison.Ordinal));
        }
    }

    private static void DeclareTerms(ChangesFlowTests.Fixture f, CommitMessageTests.Signing signing) =>
        CommitMessageTests.Declare(f.Estate, signing, "message-terms",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray(Term) }));

    private static string Approval(ChangesFlowTests.Fixture f, CommitMessageTests.Signing signing) =>
        f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Repository transition","statement":"Approve the entry's exception.","summary":"Approve the change.",
             "synthesis":"The exception applies to this entry.","effects":["Allow the declared message setting."],"affects":[],
             "decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """, signer: signing.Signer).Id;

    private static void SetMessage(JsonObject entry, string setting, string value, string? decision = null)
    {
        var settings = new JsonObject { ["messages"] = new JsonObject { [setting] = value } };
        settings["requiresReader"] = true;
        entry["settings"] = settings;
        if (decision is not null)
            entry["relaxations"] = new JsonArray(new JsonObject
            {
                ["setting"] = "messages." + setting, ["reason"] = ApprovalReason, ["decision"] = decision,
            });
    }

    private static string[] Evidence(RecordEnvelope operation) =>
        [.. operation.Body.GetProperty("evidence").EnumerateArray().Select(item => item.GetProperty("summary").GetString()!)];

    private static void AssertApproval(RecordEnvelope operation, string setting, string decision)
    {
        string[] evidence = Evidence(operation);
        Assert.Contains(evidence, line => line.Contains(setting, StringComparison.Ordinal) && line.Contains(decision, StringComparison.Ordinal));
        Assert.Contains(ApprovalReason, evidence);
        Assert.DoesNotContain(Term, operation.Body.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }
}
