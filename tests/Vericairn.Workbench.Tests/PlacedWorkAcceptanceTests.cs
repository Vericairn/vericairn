// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public sealed class PlacedWorkAcceptanceTests
{
    [Fact]
    public void AnEarlierAcceptanceMinimumNamesAnExactSupersededResultThatCanClearIt()
    {
        using var placed = new PlacedWorkSurfaceFixture(done: new JsonArray(new JsonObject
        {
            ["type"] = "work-order", ["state"] = "accepted (earlier revision)", ["min"] = 1,
            ["fields"] = new JsonObject { ["placement.carrier"] = "{subject.recording}", ["key"] = "SONG-2" },
        }));
        FlowFixture run = placed.Run;
        RecordEnvelope order = placed.First;
        RecordEnvelope attempt = run.Policies.BeginAttempt(order: order);
        RecordEnvelope result = run.Add("result", PolicyFixture.ResultBody(), builder: true, subject: attempt.Reference);
        JsonObject revised = PolicyFixture.Body(result);
        revised["summary"] = "Corrected the mix report.";
        run.Add("result", revised, builder: true, subject: attempt.Reference, supersedes: result.Id);
        run.Policies.AssertValid();

        using EstateService service = EstateService.OpenReadOnly(run.Estate.Root);
        string goal = run.Goal.Id;
        NextResponse initial = service.GoalNext(goal)!;
        StatusResponse initialStatus = service.Status();
        GoalPresentation initialGoal = GoalPresentation.From(service.Goal(goal)!.Json, initial.Json);
        Assert.Equal("not-met", Verdict(initial.Json));
        Assert.NotEqual("done", Step(initial.Json).GetProperty("status").GetString());

        RecordEnvelope accepted = run.Add("acceptance", new JsonObject
        {
            ["statement"] = "Accept the original mix report.", ["basis"] = new JsonArray(), ["self"] = false,
        }, subject: result.Reference);
        run.Policies.AssertValid();
        Assert.Equal(result.Reference, accepted.Subject);
        Assert.Equal(order.Id, run.Estate.Load().Latest(order).Id);

        NextResponse cleared = service.GoalNext(goal)!;
        EstateView clearedStatus = EstateView.From(service.Status(), string.Empty);
        GoalPresentation clearedGoal = GoalPresentation.From(service.Goal(goal)!.Json, cleared.Json);
        Assert.Equal("met", Verdict(cleared.Json));
        Assert.Equal("done", Step(cleared.Json).GetProperty("status").GetString());
        Assert.Equal("accepted (earlier revision)", Assert.Single(clearedStatus.WorkOrders, row => row.Id == order.Id).Status);
        Assert.Empty(Step(cleared.Json).GetProperty("waitingWork").EnumerateArray());
        Assert.Empty(Assert.Single(clearedGoal.Steps, step => step.Key == "placed-work").WaitingWork);
        Assert.Empty(clearedStatus.WaitingSteps);
        Assert.Empty(clearedStatus.LiveWaitingWork!.Value.Steps);

        JsonElement row = Assert.Single(Step(initial.Json).GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("SONG-2", row.GetProperty("key").GetString());
        Assert.Equal("planned", row.GetProperty("state").GetString());
        string action = $"Accept the earlier result {result.Id}";
        Assert.Contains(action, row.GetProperty("action").GetString(), StringComparison.Ordinal);
        Assert.Contains(action, initial.Text, StringComparison.Ordinal);
        JsonElement historical = Assert.Single(Assert.Single(initialStatus.Json.GetProperty("runs").EnumerateArray())
            .GetProperty("waitingSteps").EnumerateArray());
        Assert.True(JsonElement.DeepEquals(row, Assert.Single(historical.GetProperty("waitingWork").EnumerateArray())));
        JsonElement live = Assert.Single(initialStatus.LiveWaitingWork!.Value.GetProperty("steps").EnumerateArray());
        Assert.True(JsonElement.DeepEquals(row, Assert.Single(live.GetProperty("waitingWork").EnumerateArray())));
        IReadOnlyList<WaitingWorkRow> workbenchRows = Assert.Single(initialGoal.Steps, step => step.Key == "placed-work").WaitingWork;
        Assert.Contains(action, Assert.Single(workbenchRows).Action, StringComparison.Ordinal);
        EstateView status = EstateView.From(initialStatus, string.Empty);
        Assert.Equal(workbenchRows, Assert.Single(status.WaitingSteps).WaitingWork);
        Assert.Equal(workbenchRows, Assert.Single(status.LiveWaitingWork!.Value.Steps).WaitingWork);
    }

    private static JsonElement Step(JsonElement next) =>
        Assert.Single(next.GetProperty("steps").EnumerateArray(), step => step.GetProperty("key").GetString() == "placed-work");

    private static string? Verdict(JsonElement next) =>
        Assert.Single(Step(next.GetProperty("flow")).GetProperty("done").EnumerateArray()).GetProperty("verdict").GetString();
}
