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
        using var runtime = new ReleaseVerificationRuntime(flow);
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        GitHubVerificationCheckoutTests.ObserveDispatch(flow, runtime.Receipts, expires);
        var clock = new WorkerClock(expires.AddTicks(-1));
        runtime.Service.FlowClock = clock;

        Assert.Equal("done", runtime.Step().GetProperty("state").GetString());

        clock.Advance(TimeSpan.FromTicks(1));
        AssertWaiting(runtime.Next(), "declared CI", ReleaseCommitVerificationFixture.CiWorkflow);
    }

    [Fact]
    public void GoalNextNamesTheVerificationAndCommitOnAMachineWithoutTheReceipt()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        using var elsewhere = new ReleaseVerificationRuntime(flow);
        NextResponse next = elsewhere.Next();
        JsonElement step = ReleaseVerificationRuntime.Step(next);
        string? state = step.GetProperty("state").GetString();
        Assert.NotEqual("done", state);
        Assert.NotEqual("failed", state);
        Assert.Contains(next.Text.Split('\n'), NamesLocality);
        Assert.Contains(step.GetProperty("reasons").EnumerateArray(), reason => NamesLocality(reason.GetString()!));
        Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");

        bool NamesLocality(string reason) => reason.Contains(observed.Id, StringComparison.Ordinal)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal)
            && reason.Contains("only on the machine that observed", StringComparison.Ordinal);
    }

    private static void AssertWaiting(NextResponse next, string sourceKind, string sourceName)
    {
        JsonElement step = ReleaseVerificationRuntime.Step(next);
        Assert.NotEqual("done", step.GetProperty("state").GetString());
        Assert.Contains(next.Text.Split('\n'), NamesWaitingEvidence);
        Assert.Contains(step.GetProperty("reasons").EnumerateArray(), r => NamesWaitingEvidence(r.GetString()!));

        bool NamesWaitingEvidence(string reason) =>
            reason.Contains("passing verification", StringComparison.OrdinalIgnoreCase)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal)
            && reason.Contains(sourceKind, StringComparison.OrdinalIgnoreCase)
            && reason.Contains(sourceName, StringComparison.Ordinal);
    }
}
