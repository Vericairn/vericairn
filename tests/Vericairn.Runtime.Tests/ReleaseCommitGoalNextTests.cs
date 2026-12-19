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
        NextResponse next = elsewhere.Next();
        JsonElement step = ReleaseVerificationRuntime.Step(next);
        string? state = step.GetProperty("state").GetString();
        Assert.NotEqual("failed", state);
        Assert.Equal(providerAvailable, state == "done");
        if (providerAvailable)
        {
            var check = Assert.Single(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
            Assert.Equal(observed.Id, check.GetProperty("carrier").GetProperty("id").GetString());
        }
        else
        {
            Assert.Contains(next.Text.Split('\n'), NamesProviderWait);
            Assert.Contains(step.GetProperty("reasons").EnumerateArray(), reason => NamesProviderWait(reason.GetString()!));
            Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
        }

        bool NamesProviderWait(string reason) => reason.Contains(observed.Id, StringComparison.Ordinal)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal)
            && reason.Contains("awaits confirmation from the declared CI", StringComparison.Ordinal)
            && reason.Contains("could not confirm the run attempt", StringComparison.Ordinal);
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
