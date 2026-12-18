// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseCommitGoalNextTests
{
    [Theory]
    [InlineData(true, "declared CI", ReleaseCommitVerificationFixture.CiWorkflow)]
    [InlineData(false, "declared local check", """["dotnet","test"]""")]
    public void GoalNextNamesTheCommitAndDeclaredSourceInTextAndJson(bool declareCi, string sourceKind, string sourceName)
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi);
        using var service = EstateService.Open(flow.Run.Estate.Root);

        NextResponse next = Assert.IsType<NextResponse>(service.GoalNext(flow.Run.Goal.Id));
        AssertWaiting(next, sourceKind, sourceName);
    }

    [Fact]
    public void GoalNextNamesTheWaitAgainWhenItsPassingVerificationExpires()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        DateTimeOffset expires = flow.Run.Estate.Clock.AddMinutes(1);
        flow.VerifyCi(expires: expires);
        using var service = EstateService.Open(flow.Run.Estate.Root);
        var clock = new WorkerClock(expires.AddTicks(-1));
        service.FlowClock = clock;

        NextResponse before = Assert.IsType<NextResponse>(service.GoalNext(flow.Run.Goal.Id));
        Assert.Equal("done", ReleaseCommit(before).GetProperty("state").GetString());

        clock.Advance(TimeSpan.FromTicks(1));
        NextResponse after = Assert.IsType<NextResponse>(service.GoalNext(flow.Run.Goal.Id));
        AssertWaiting(after, "declared CI", ReleaseCommitVerificationFixture.CiWorkflow);
    }

    private static JsonElement ReleaseCommit(NextResponse next) =>
        Assert.Single(next.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(),
            s => s.GetProperty("key").GetString() == "release-commit");

    private static void AssertWaiting(NextResponse next, string sourceKind, string sourceName)
    {
        JsonElement step = ReleaseCommit(next);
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
