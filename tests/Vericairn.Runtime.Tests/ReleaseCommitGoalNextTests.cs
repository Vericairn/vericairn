// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseCommitGoalNextTests
{
    [Theory]
    [InlineData(true, "declared CI", ReleaseCommitVerificationFixture.CiWorkflow)]
    [InlineData(false, "declared local check", """["dotnet","test"]""")]
    public void GoalNextNamesTheCommitAndDeclaredSourceInTextAndJson(bool declareCi, string sourceKind, string sourceName)
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi);
        using var runtime = new ReleaseVerificationRuntime(flow);

        AssertWaiting(runtime.Next(), sourceKind, sourceName);
    }

    [Fact]
    public void GoalNextNamesTheWaitAgainWhenItsPassingVerificationExpires()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var runtime = new ReleaseVerificationRuntime(flow, GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true).Provider);
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        GitHubVerificationCheckoutTests.ObserveDispatch(flow, runtime.Receipts, expires);
        var clock = new WorkerClock(expires.AddTicks(-1));
        runtime.Service.FlowClock = clock;

        Assert.Equal("done", runtime.Step().GetProperty("state").GetString());

        clock.Advance(TimeSpan.FromTicks(1));
        AssertWaiting(runtime.Next(), "declared CI", ReleaseCommitVerificationFixture.CiWorkflow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewRuntimeConfirmsTheRunWithoutItsOwnReceiptOrExplainsTheWait(bool providerAvailable)
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow, GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true).Provider);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        var (provider, _) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, available: providerAvailable);
        using var elsewhere = new ReleaseVerificationRuntime(flow, provider);
        Assert.Null(elsewhere.Receipts.Matches(observed));
        if (providerAvailable)
        {
            AssertConfirmed(elsewhere.Next(), observed);
        }
        else
        {
            AssertUnconfirmed(elsewhere.Next(), observed, "could not confirm the run attempt");
        }
    }

    [Fact]
    public void AnIndependentlyAuthoredRunPointerCountsOnlyAfterLiveConfirmation()
    {
        var (provider, hash) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true);
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: hash);
        using var runtime = new ReleaseVerificationRuntime(flow);
        RecordEnvelope pointer = flow.VerifyCi(configure: body => body["environment"]!["runWorkflowHash"] = hash);

        flow.Run.AssertValid();
        Assert.Null(runtime.Receipts.Matches(pointer));
        AssertUnconfirmed(runtime.Next(), pointer, "no GitHub Actions confirmation adapter");

        runtime.SetProvider(provider);
        AssertConfirmed(runtime.Next(), pointer);
    }

    [Theory]
    [InlineData(true, "could not read the run")]
    [InlineData(false, "did not confirm")]
    public void GoalNextConfirmsAgainAfterAPreviousPass(bool providerUnreachable, string reason)
    {
        bool providerStillConfirms = true;
        int liveReads = 0;
        var (provider, hash) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, configureLiveRun: run =>
        {
            liveReads++;
            if (!providerStillConfirms)
            {
                if (providerUnreachable)
                    throw new HttpRequestException("Simulated provider connection failure.");

                run["conclusion"] = "failure";
            }
        });
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: hash);
        using var runtime = new ReleaseVerificationRuntime(flow, provider);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, runtime.Receipts);

        Assert.NotNull(runtime.Receipts.Matches(observed));
        AssertConfirmed(runtime.Next(), observed);
        int previousReads = liveReads;
        Assert.True(previousReads > 0);

        providerStillConfirms = false;
        AssertUnconfirmed(runtime.Next(), observed, reason);
        Assert.True(liveReads > previousReads);
        previousReads = liveReads;

        providerStillConfirms = true;
        AssertConfirmed(runtime.Next(), observed);
        Assert.True(liveReads > previousReads);
    }

    internal static void AssertUnconfirmed(NextResponse next, RecordEnvelope verification, string detail)
    {
        JsonElement step = ReleaseVerificationRuntime.Step(next);
        string? state = step.GetProperty("state").GetString();
        Assert.NotEqual("done", state);
        Assert.NotEqual("failed", state);
        Assert.Equal(JsonValueKind.Null, step.GetProperty("failed").ValueKind);
        Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
        Assert.Contains(next.Text.Split('\n'), NamesProviderWait);
        Assert.Contains(step.GetProperty("reasons").EnumerateArray(), reason => NamesProviderWait(reason.GetString()!));

        bool NamesProviderWait(string reason) => reason.Contains(verification.Id, StringComparison.Ordinal)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal)
            && reason.Contains("awaits confirmation from the declared CI", StringComparison.Ordinal)
            && reason.Contains(detail, StringComparison.Ordinal);
    }

    private static void AssertConfirmed(NextResponse next, RecordEnvelope pointer)
    {
        JsonElement step = ReleaseVerificationRuntime.Step(next);
        Assert.Equal("done", step.GetProperty("state").GetString());
        var check = Assert.Single(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
        Assert.Equal(pointer.Id, check.GetProperty("carrier").GetProperty("id").GetString());
    }

    private static void AssertWaiting(NextResponse next, string sourceKind, string sourceName)
    {
        JsonElement step = ReleaseVerificationRuntime.Step(next);
        Assert.NotEqual("done", step.GetProperty("state").GetString());
        Assert.Contains(next.Text.Split('\n'), NamesWaitingEvidence);
        Assert.Contains(step.GetProperty("reasons").EnumerateArray(), r => NamesWaitingEvidence(r.GetString()!));

        bool NamesWaitingEvidence(string reason) =>
            (reason.Contains("passing verification", StringComparison.OrdinalIgnoreCase) || reason.Contains("CODE-217", StringComparison.Ordinal))
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal)
            && reason.Contains(sourceKind, StringComparison.OrdinalIgnoreCase)
            && reason.Contains(sourceName, StringComparison.Ordinal);
    }
}
