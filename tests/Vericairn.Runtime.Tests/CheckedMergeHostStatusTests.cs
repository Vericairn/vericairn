// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class CheckedMergeHostStatusTests
{
    private const string Destination = "Example/widget";
    private const string Branch = "work/change";
    private const string Target = "main";
    private const string PullRequest = "1";
    private const string OrdinaryWorkflow = ".github/workflows/ordinary.yml";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DirectMergesRequireTheHostStatusOnlyByDefault(bool relaxed, bool hostStatusPresent)
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed, queued: false, out string? decision);
        if (!relaxed) fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.Context], false);
        PreparePull(fixture, product, hostStatusPresent);

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        if (!relaxed && !hostStatusPresent)
        {
            Assert.False(merged.Ok);
            Assert.Equal("known-failure", merged.Status);
            Assert.Contains(CheckedPushStatus.Context, merged.Message, StringComparison.Ordinal);
            Assert.Null(fixture.Provider.MergedHead);
            return;
        }

        Assert.True(merged.Ok, merged.Message);
        Assert.Equal(Head, fixture.Provider.MergedHead);
        Assert.Equal("passed", merged.CheckStatus);
        Assert.Equal(Merged, merged.MergeCommit);
        AssertApproval(fixture, merged.Operation, decision);
        AssertApproval(fixture, merged.Observation, decision);
    }

    [Theory]
    [InlineData(false, true, "pending")]
    [InlineData(true, true, "passed")]
    [InlineData(true, false, "pending")]
    public void QueueLandingsRequireQualifiedStatusEvidenceOnlyByDefault(bool relaxed, bool otherChecksPass, string expectedCheckStatus)
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed, queued: true, out string? decision);
        fixture.Provider.Memory.QueueRequired = true;
        if (!relaxed) fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
        PreparePull(fixture, product, hostStatusPresent: !relaxed);

        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("queued", enqueued.CheckStatus);
        Assert.Equal(Head, fixture.Provider.EnqueuedHead);
        Assert.Null(fixture.Provider.MergedHead);
        AssertApproval(fixture, enqueued.Operation, decision);
        AssertApproval(fixture, enqueued.Observation, decision);
        IReadOnlyList<ChangeCheck> landingChecks = Checks(Merged);
        if (!otherChecksPass) landingChecks = [.. landingChecks.Skip(1)];
        fixture.Provider.Memory.SettleQueue(Destination, PullRequest, "merged");
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged, landingChecks));

        ChangeResponse landed = fixture.Service.ChangesObserve(new(enqueued.Operation!.Id, fixture.Estate.OperatorId));

        Assert.Equal("observed-success", landed.Status);
        Assert.Equal(expectedCheckStatus, landed.CheckStatus);
        Assert.Equal(expectedCheckStatus == "passed", landed.Ok);
        AssertApproval(fixture, landed.Operation, decision);
        AssertApproval(fixture, landed.Observation, decision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueueAdmissionAcceptsTheExactHeadSkippedStatusJobWhenTheDeclaredChecksPass(bool relaxed)
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed, queued: true, out string? decision);
        fixture.Provider.Memory.QueueRequired = true;
        if (!relaxed) fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
        PreparePull(fixture, product, hostStatusPresent: !relaxed,
            additionalChecks: [StatusJob(Head, "skipped")]);

        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.True(fixture.Provider.EnqueuedHead is not null, enqueued.Message);
        Assert.Equal("queued", enqueued.CheckStatus);
        Assert.Equal(Head, fixture.Provider.EnqueuedHead);
        AssertApproval(fixture, enqueued.Operation, decision);
    }

    [Theory]
    [InlineData(true, "passed")]
    [InlineData(false, "failed")]
    public void FailedExactLandingStatusJobRaisesAnAskOnlyWithDefaultHostStatus(bool relaxed, string expectedCheckStatus)
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed, queued: true, out string? decision);
        fixture.Provider.Memory.QueueRequired = true;
        if (!relaxed) fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
        PreparePull(fixture, product, hostStatusPresent: !relaxed);
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.Equal("queued", enqueued.CheckStatus);
        string operation = Assert.IsType<RecordWritten>(enqueued.Operation).Id;
        fixture.Provider.Memory.SettleQueue(Destination, PullRequest, "merged");
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged,
            [.. Checks(Merged), StatusJob(Merged, "failure")]));

        ChangeResponse landed = fixture.Service.ChangesObserve(new(operation, fixture.Estate.OperatorId));

        Assert.Equal("observed-success", landed.Status);
        Assert.Equal(Merged, fixture.Provider.ObservedQueuedTarget);
        Assert.Equal(expectedCheckStatus, landed.CheckStatus);
        Assert.Equal(relaxed, landed.Ok);
        AssertApproval(fixture, landed.Observation, decision);
        var asks = fixture.Service.Session.Load().OfType("ask");
        if (relaxed)
        {
            Assert.Null(landed.Ask);
            Assert.Empty(asks);
        }
        else
        {
            RecordEnvelope ask = Assert.Single(asks);
            Assert.Equal(Assert.IsType<RecordWritten>(landed.Operation).Id, ask.Subject?.Id);
            Assert.Equal(ask.Id, Assert.IsType<RecordWritten>(landed.Ask).Id);
        }
    }

    [Theory]
    [InlineData(true, OrdinaryWorkflow, "success", 2)]
    [InlineData(false, OrdinaryWorkflow, "success", 2)]
    [InlineData(true, OrdinaryWorkflow, "failure", 1)]
    [InlineData(false, OrdinaryWorkflow, "failure", 1)]
    [InlineData(true, null, "success", 1)]
    [InlineData(false, null, "success", 1)]
    public void QueueAdmissionRetainsOrdinarySameNameReportsAndRefusesFailuresEvenByDefault(
        bool relaxed, string? workflow, string conclusion, int reportCount)
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed, queued: true, out string? decision);
        fixture.Provider.Memory.QueueRequired = true;
        if (!relaxed) fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
        ChangeCheck report = new(CheckedPushStatus.QueueCheck, Head, "completed", conclusion) { SourceIdentity = workflow };
        PreparePull(fixture, product, hostStatusPresent: !relaxed, additionalChecks: [.. Enumerable.Repeat(report, reportCount)]);

        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        if (conclusion == "failure")
        {
            Assert.False(merge.Ok);
            Assert.Equal("known-failure", merge.Status);
            Assert.Contains($"Check '{CheckedPushStatus.QueueCheck}' has not completed successfully.", merge.Message, StringComparison.Ordinal);
            Assert.Null(fixture.Provider.EnqueuedHead);
        }
        else
        {
            Assert.Equal("queued", merge.CheckStatus);
            Assert.Equal(Head, fixture.Provider.EnqueuedHead);
        }
        AssertRecordedReports(fixture, merge.Operation, Head, conclusion, reportCount);
        AssertApproval(fixture, merge.Operation, decision);
    }

    [Theory]
    [InlineData(true, OrdinaryWorkflow, "success", 2)]
    [InlineData(false, OrdinaryWorkflow, "success", 2)]
    [InlineData(true, OrdinaryWorkflow, "failure", 1)]
    [InlineData(false, OrdinaryWorkflow, "failure", 1)]
    [InlineData(true, null, "success", 1)]
    [InlineData(false, null, "success", 1)]
    public void QueueLandingRetainsOrdinarySameNameReportsAndRaisesAnAskForFailuresEvenByDefault(
        bool relaxed, string? workflow, string conclusion, int reportCount)
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed, queued: true, out string? decision);
        fixture.Provider.Memory.QueueRequired = true;
        if (!relaxed) fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
        PreparePull(fixture, product, hostStatusPresent: !relaxed);
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.Equal("queued", enqueued.CheckStatus);
        string operation = Assert.IsType<RecordWritten>(enqueued.Operation).Id;
        fixture.Provider.Memory.SettleQueue(Destination, PullRequest, "merged");
        ChangeCheck report = new(CheckedPushStatus.QueueCheck, Merged, "completed", conclusion) { SourceIdentity = workflow };
        List<ChangeCheck> checks = [.. Checks(Merged), .. Enumerable.Repeat(report, reportCount)];
        if (!relaxed) checks.Add(StatusJob(Merged, "success"));
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged, checks));

        ChangeResponse landed = fixture.Service.ChangesObserve(new(operation, fixture.Estate.OperatorId));

        Assert.Equal("observed-success", landed.Status);
        Assert.Equal(Merged, fixture.Provider.ObservedQueuedTarget);
        if (conclusion == "failure")
        {
            Assert.False(landed.Ok);
            Assert.Equal("failed", landed.CheckStatus);
            RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().OfType("ask"));
            Assert.Equal(Assert.IsType<RecordWritten>(landed.Operation).Id, ask.Subject?.Id);
            Assert.Equal(ask.Id, Assert.IsType<RecordWritten>(landed.Ask).Id);
        }
        else
        {
            Assert.True(landed.Ok, landed.Message);
            Assert.Equal("passed", landed.CheckStatus);
            Assert.Null(landed.Ask);
            Assert.Empty(fixture.Service.Session.Load().OfType("ask"));
        }
        // The default inventory also contains the passed, qualified status verifier required by its declaration.
        int expectedCount = !relaxed && conclusion == "success" ? reportCount + 1 : reportCount;
        AssertRecordedReports(fixture, landed.Observation, Merged, conclusion, expectedCount);
        AssertApproval(fixture, landed.Observation, decision);
    }

    [Fact]
    public void AFailedOrdinaryPullRequestCheckStillRefusesRelaxedEnqueue()
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed: true, queued: true, out _);
        fixture.Provider.Memory.QueueRequired = true;
        PreparePull(fixture, product, hostStatusPresent: false);
        fixture.Provider.Memory.Set(Destination, new(PullRequest, Branch, Target, Head, "open", null,
            [.. FailedOrdinaryCheck(Head), new(CheckedPushStatus.QueueCheck, Head, "completed", "skipped")]));

        ChangeResponse refused = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.False(refused.Ok);
        Assert.Equal("known-failure", refused.Status);
        Assert.Contains($"Check '{Required[0]}' has not completed successfully.", refused.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Provider.EnqueuedHead);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public void AFailedOrdinaryLandingCheckStillFailsAQueuedMergeWithRelaxedHostStatus()
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed: true, queued: true, out _);
        fixture.Provider.Memory.QueueRequired = true;
        PreparePull(fixture, product, hostStatusPresent: false);
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.Equal("queued", enqueued.CheckStatus);
        string operation = Assert.IsType<RecordWritten>(enqueued.Operation).Id;
        fixture.Provider.Memory.SettleQueue(Destination, PullRequest, "merged");
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged, FailedOrdinaryCheck(Merged)));

        ChangeResponse landed = fixture.Service.ChangesObserve(new(operation, fixture.Estate.OperatorId));

        Assert.Equal("observed-success", landed.Status);
        Assert.False(landed.Ok);
        Assert.Equal("failed", landed.CheckStatus);
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().OfType("ask"));
        Assert.Equal(Assert.IsType<RecordWritten>(landed.Operation).Id, ask.Subject?.Id);
        Assert.Equal(ask.Id, Assert.IsType<RecordWritten>(landed.Ask).Id);
    }

    [Fact]
    public void AHostStatusRelaxationStillRequiresTheOrdinaryPullRequestChecks()
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed: true, queued: false, out _);
        PreparePull(fixture, product, hostStatusPresent: false, otherChecksPass: false);

        ChangeResponse refused = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("known-failure", refused.Status);
        Assert.Contains(Required[0], refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public void ARelaxedMergeDoesNotWaitForAReportedFailedHostStatus()
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed: true, queued: false, out string? decision);
        PreparePull(fixture, product, hostStatusPresent: false);
        fixture.Provider.Memory.Set(Destination, new(PullRequest, Branch, Target, Head, "open", null,
            [.. Checks(Head), FailedStatus(Head)]));
        fixture.Provider.Memory.SetTarget(Destination, new(Target, Merged, [.. Checks(Merged), FailedStatus(Merged)]));

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.True(merged.Ok, merged.Message);
        Assert.Equal("passed", merged.CheckStatus);
        Assert.Null(merged.Ask);
        AssertApproval(fixture, merged.Observation, decision);

        static ChangeCheck FailedStatus(string head) =>
            new(CheckedPushStatus.Context, head, "completed", "failure") { IsCommitStatus = true };
    }

    [Fact]
    public void AHostStatusRelaxationStillHonorsTheDeclaredQueueRoute()
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string product = Declare(fixture, signing.Signer, fixture.Product, relaxed: true, queued: true, out _);
        PreparePull(fixture, product, hostStatusPresent: false);

        ChangeResponse refused = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("known-failure", refused.Status);
        Assert.Contains("target rules do not require a queue", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public void AQueuedMergeKeepsItsOriginalQualifiedJobRequirementAfterARelaxation()
    {
        using var fixture = new Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string decision = CheckedPushStatusTests.RecordHostStatusDecision(fixture, signing.Signer);
        string original = Declare(fixture, signing.Signer, fixture.Product, relaxed: false, queued: true, out _);
        fixture.Provider.Memory.QueueRequired = true;
        fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.QueueCheck], true);
        PreparePull(fixture, original, hostStatusPresent: true);
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = original });
        Assert.Equal("queued", enqueued.CheckStatus);
        RecordWritten dispatch = Assert.IsType<RecordWritten>(enqueued.Operation);
        JsonObject entry = fixture.Entry("code");
        entry["mergeQueue"] = "required";
        string relaxed = CheckedPushStatusTests.DeclareHostStatusRelaxation(fixture, original, signing.Signer, decision, entry);
        Assert.NotEqual(original, relaxed);

        fixture.Provider.Memory.SettleQueue(Destination, PullRequest, "merged");
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged, Checks(Merged)));
        var request = new ChangesObserveRequest(dispatch.Id, fixture.Estate.OperatorId);
        ChangeResponse unqualified = fixture.Service.ChangesObserve(request);

        Assert.Equal("observed-success", unqualified.Status);
        Assert.Equal("pending", unqualified.CheckStatus);
        RecordEnvelope receipt = fixture.Service.Session.Load().ById[unqualified.Observation!.Id];
        Assert.Equal(original, receipt.Body.GetProperty("target").GetProperty("product").GetString());
        AssertApproval(fixture, unqualified.Observation, decision: null);

        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged,
            [.. Checks(Merged), new(CheckedPushStatus.QueueCheck, Merged, "completed", "success")]));
        ChangeResponse qualified = fixture.Service.ChangesObserve(request);

        Assert.True(qualified.Ok, qualified.Message);
        Assert.Equal("passed", qualified.CheckStatus);
        RecordEnvelope evidence = fixture.Service.Session.Load().ById[qualified.Observation!.Id];
        JsonElement target = evidence.Body.GetProperty("target");
        Assert.Equal(original, target.GetProperty("product").GetString());
        Assert.Equal(CheckedPushStatus.QueueCheck, target.GetProperty("qualifiedCheck").GetString());
        Assert.Equal(dispatch.Hash, fixture.Service.Session.Load().ById[dispatch.Id].ComputedHash);
        Assert.Equal(receipt.ComputedHash, fixture.Service.Session.Load().ById[receipt.Id].ComputedHash);
        Assert.Equal(1, fixture.Provider.Calls);
    }

    private static string Declare(Fixture fixture, IRecordSigner signer, string predecessor, bool relaxed, bool queued, out string? decision)
    {
        JsonObject entry = fixture.Entry("code");
        if (queued) entry["mergeQueue"] = "required";
        decision = null;
        if (relaxed) return CheckedPushStatusTests.DeclareHostStatusRelaxation(fixture, predecessor, signer, out decision, entry);
        entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        if (queued) entry["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        return fixture.Declare(predecessor, signer, entry);
    }

    private static void PreparePull(Fixture fixture, string product, bool hostStatusPresent, bool otherChecksPass = true,
        IReadOnlyList<ChangeCheck>? additionalChecks = null)
    {
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        IReadOnlyList<ChangeCheck> checks = Checks(Head);
        if (!otherChecksPass) checks = [.. checks.Skip(1)];
        if (hostStatusPresent) checks = [.. checks, new(CheckedPushStatus.Context, Head, "completed", "success") { IsCommitStatus = true }];
        if (additionalChecks is not null) checks = [.. checks, .. additionalChecks];
        fixture.Provider.Memory.Set(Destination, new(PullRequest, Branch, Target, Head, "open", null, checks));
    }

    private static ChangeCheck StatusJob(string head, string conclusion) =>
        new(CheckedPushStatus.QueueCheck, head, "completed", conclusion) { SourceIdentity = CheckedPushStatus.QueueWorkflow };

    private static void AssertRecordedReports(Fixture fixture, RecordWritten? written, string head, string conclusion, int expectedCount)
    {
        RecordEnvelope operation = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(written).Id];
        JsonElement[] reports = [.. operation.Body.GetProperty("checks").EnumerateArray().Where(report =>
            report.GetProperty("name").ValueEquals(CheckedPushStatus.QueueCheck) && report.GetProperty("conclusion").ValueEquals(conclusion))];
        Assert.Equal(expectedCount, reports.Length);
        Assert.All(reports, report =>
        {
            Assert.Equal(head, report.GetProperty("head").GetString());
            Assert.Equal("completed", report.GetProperty("status").GetString());
            Assert.False(report.TryGetProperty("sourceIdentity", out _));
        });
    }

    private static IReadOnlyList<ChangeCheck> FailedOrdinaryCheck(string head) =>
        [new(Required[0], head, "completed", "failure"), .. Checks(head).Skip(1)];

    private static void AssertApproval(Fixture fixture, RecordWritten? written, string? decision)
    {
        RecordEnvelope operation = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(written).Id];
        string[] evidence = [.. operation.Body.GetProperty("evidence").EnumerateArray().Select(row => row.GetProperty("summary").GetString()!)];
        if (decision is null)
        {
            Assert.DoesNotContain(evidence, row => row.Contains("hostStatus", StringComparison.Ordinal));
            return;
        }
        Assert.Contains(evidence, row => row.Contains("hostStatus", StringComparison.Ordinal) && row.Contains(decision, StringComparison.Ordinal));
        Assert.Contains(CheckedPushStatusTests.HostStatusReason, evidence);
    }
}
