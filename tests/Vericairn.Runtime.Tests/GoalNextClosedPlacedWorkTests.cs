// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class GoalNextClosedPlacedWorkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingTheReleaseClearsPlacedWorkFromGoalNextAndCanonicalStatus(bool canonical)
    {
        using var run = new ReleaseFlowFixture();
        using EstateService service = EstateService.OpenReadOnly(run.Estate.Root);

        NextResponse open = service.GoalNext(run.Goal.Id)!;
        Assert.Equal(2, PlacedWork(open).GetProperty("waitingWork").GetArrayLength());
        JsonElement shownOpen = ShownRun();
        Assert.Equal("record-time", shownOpen.GetProperty("waitingStepsBasis").GetString());
        JsonElement waitingStep = Assert.Single(shownOpen.GetProperty("waitingSteps").EnumerateArray());
        Assert.Equal("placed-work", waitingStep.GetProperty("name").GetString());
        Assert.Equal(2, waitingStep.GetProperty("waitingWork").GetArrayLength());

        RunClosings.Plan closing = RunClosings.Prepare(run.Estate.Load(), run.Goal, run.Estate.OperatorId, "The release is shelved.", [], run.Estate.Clock);
        Assert.Empty(closing.Refusals);
        run.Add("goal-status", closing.Body(), subject: run.Goal.Reference);
        run.AssertValid();

        if (canonical)
        {
            JsonElement shown = ShownRun();
            Assert.Equal("closed", shown.GetProperty("goal").GetProperty("status").GetString());
            Assert.False(shown.TryGetProperty("waitingSteps", out _));
        }
        else
        {
            NextResponse closed = service.GoalNext(run.Goal.Id)!;
            JsonElement step = PlacedWork(closed);
            Assert.Equal("unsettled", step.GetProperty("status").GetString());
            Assert.Empty(step.GetProperty("waitingWork").EnumerateArray());
            Assert.DoesNotContain("WORK-1  Order WORK-1", closed.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("WORK-2  Order WORK-2", closed.Text, StringComparison.Ordinal);
        }

        JsonElement ShownRun() => Assert.Single(service.Status().Json.GetProperty("runs").EnumerateArray());
    }

    [Fact]
    public void AbandoningTheReleaseClearsWaitingWorkAndKeepsHistoricalStepState()
    {
        using var run = new ReleaseFlowFixture();
        using EstateService service = EstateService.OpenReadOnly(run.Estate.Root);
        JsonElement open = PlacedWork(service.GoalNext(run.Goal.Id)!);
        Assert.Equal(2, open.GetProperty("waitingWork").GetArrayLength());

        run.Add("goal-status", new JsonObject
        {
            ["status"] = "abandoned",
            ["note"] = "The release will no longer proceed.",
        }, subject: run.Goal.Reference);
        run.AssertValid();

        NextResponse stopped = service.GoalNext(run.Goal.Id)!;
        JsonElement step = PlacedWork(stopped);
        Assert.Equal(open.GetProperty("status").GetString(), step.GetProperty("status").GetString());
        Assert.Equal(open.GetProperty("reasons").GetRawText(), step.GetProperty("reasons").GetRawText());
        Assert.Empty(step.GetProperty("waitingWork").EnumerateArray());
        Assert.DoesNotContain("WORK-1  Order WORK-1", stopped.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("WORK-2  Order WORK-2", stopped.Text, StringComparison.Ordinal);
        Assert.False(service.Status().Json.TryGetProperty("runs", out _));
    }

    private static JsonElement PlacedWork(NextResponse next) =>
        Assert.Single(next.Json.GetProperty("steps").EnumerateArray(), step => step.GetProperty("key").GetString() == "placed-work");
}
