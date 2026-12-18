// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class GoalNextPlacedWorkBoundsTests
{
    [Theory]
    [InlineData("planned", "planned", "Change the work state")]
    [InlineData("active", "active", "Change the work state")]
    [InlineData("paused", "paused", "Change the work state")]
    [InlineData("submitted", "submitted", "Change the work state")]
    [InlineData("retired", "retired", "Move the placement")]
    [InlineData("accepted (earlier revision)", "accepted (earlier revision)", "Accept the current revision")]
    [InlineData(null, "planned", "Move the placement")]
    public void AnExceededMaximumShowsTheCountedOrderAndHowItCanStopCounting(
        string? state, string expectedState, string clearAction)
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope order = run.Second;
        if (state == "accepted (earlier revision)")
        {
            run.Accept(order);
            JsonObject revised = PolicyFixture.Body(order);
            revised["intent"] = "Review the revised ending.";
            order = run.Add("work-order", revised, supersedes: order.Id);
        }
        else if (state is not null and not "planned")
        {
            AddStatus(run, order, state);
        }

        RecordEnvelope goal = EditorialGoal(run, state, max: 0);
        run.AssertValid();

        JsonElement initial = ReadStep(run, goal);
        Assert.NotEqual("done", initial.GetProperty("status").GetString());
        AssertWaiting(initial, expectedState, clearAction);

        switch (state)
        {
            case null or "retired":
                JsonObject moved = PolicyFixture.Body(order);
                moved["placement"] = new JsonObject { ["kind"] = "backlog", ["key"] = "editorial" };
                run.Add("work-order", moved, supersedes: order.Id);
                break;
            case "accepted (earlier revision)":
                run.Accept(order);
                break;
            default:
                AddStatus(run, order, state == "active" ? "paused" : "active");
                break;
        }

        run.AssertValid();
        JsonElement cleared = ReadStep(run, goal);
        Assert.Empty(cleared.GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("done", cleared.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData(null)]
    public void ACurrentAcceptanceCountsTowardAnExceededMaximumWithoutAWaitingRow(string? state)
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope goal = EditorialGoal(run, state, max: 0);
        run.AssertValid();

        JsonElement next = ReadGoalNext(run, goal);
        JsonElement verdict = Assert.Single(EditorialStep(next.GetProperty("flow")).GetProperty("done").EnumerateArray());
        Assert.Equal("not-met", verdict.GetProperty("verdict").GetString());
        Assert.Contains($"1 current record matches ({run.Second.Id})", verdict.GetProperty("reason").GetString(), StringComparison.Ordinal);
        JsonElement initial = EditorialStep(next);
        Assert.NotEqual("done", initial.GetProperty("status").GetString());
        Assert.Empty(initial.GetProperty("waitingWork").EnumerateArray());

        JsonObject moved = PolicyFixture.Body(run.Second);
        moved["placement"] = new JsonObject { ["kind"] = "backlog", ["key"] = "editorial" };
        run.Add("work-order", moved, supersedes: run.Second.Id);
        run.AssertValid();

        JsonElement cleared = ReadStep(run, goal);
        Assert.Empty(cleared.GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("done", cleared.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("accepted", null, null, "Accept the current revision")]
    [InlineData("accepted", 1, null, "Accept the current revision")]
    [InlineData("submitted", 1, 1, "submitted")]
    [InlineData("retired", 1, null, "retired")]
    public void AnUnmetMinimumShowsTheOrderThatCanEnterTheCountedState(
        string state, int? min, int? max, string clearAction)
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope goal = EditorialGoal(run, state, min, max);
        run.AssertValid();

        JsonElement initial = ReadStep(run, goal);
        Assert.NotEqual("done", initial.GetProperty("status").GetString());
        AssertWaiting(initial, "planned", clearAction);

        if (state == "accepted")
        {
            run.Accept(run.Second);
        }
        else
        {
            AddStatus(run, run.Second, state);
        }

        JsonElement cleared = ReadStep(run, goal);
        Assert.Empty(cleared.GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("done", cleared.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("active", "Change the work state to active")]
    [InlineData("accepted", "Accept the current revision")]
    public void AnUnmetMinimumShowsTheRetiredOrderThatCanEnterTheCountedState(string state, string clearAction)
    {
        using var run = new ReleaseFlowFixture();
        AddStatus(run, run.Second, "retired");
        RecordEnvelope goal = EditorialGoal(run, state, min: 1);
        run.AssertValid();

        JsonElement initial = ReadStep(run, goal);
        Assert.NotEqual("done", initial.GetProperty("status").GetString());
        AssertWaiting(initial, "retired", clearAction);

        if (state == "accepted")
        {
            run.Accept(run.Second);
        }
        else
        {
            AddStatus(run, run.Second, state);
        }

        run.AssertValid();
        JsonElement cleared = ReadStep(run, goal);
        Assert.Empty(cleared.GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("done", cleared.GetProperty("status").GetString());
    }

    [Fact]
    public void AMinimumOfEarlierAcceptancesOmitsTheCurrentlyAcceptedOrder()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope goal = EditorialGoal(run, "accepted (earlier revision)", min: 1);
        run.AssertValid();

        JsonElement initial = ReadStep(run, goal);
        Assert.NotEqual("done", initial.GetProperty("status").GetString());
        Assert.Empty(initial.GetProperty("waitingWork").EnumerateArray());

        JsonObject revised = PolicyFixture.Body(run.Second);
        revised["intent"] = "Review the revised ending.";
        run.Add("work-order", revised, supersedes: run.Second.Id);

        JsonElement cleared = ReadStep(run, goal);
        Assert.Empty(cleared.GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("done", cleared.GetProperty("status").GetString());
    }

    [Fact]
    public void AMinimumOfEarlierAcceptancesNamesTheDistinctRevisionThatCanClearIt()
    {
        using var run = new ReleaseFlowFixture();
        JsonObject moved = PolicyFixture.Body(run.Second);
        moved["placement"] = new JsonObject { ["kind"] = "backlog", ["key"] = "editorial" };
        RecordEnvelope backlog = run.Add("work-order", moved, supersedes: run.Second.Id);
        RecordEnvelope equivalent = run.Add("work-order", PolicyFixture.Body(run.Second), supersedes: backlog.Id);
        RecordEnvelope goal = EditorialGoal(run, "accepted (earlier revision)", min: 1);
        run.AssertValid();
        Assert.Empty(ReadStep(run, goal).GetProperty("waitingWork").EnumerateArray());

        JsonObject revised = PolicyFixture.Body(equivalent);
        revised["intent"] = "Review the revised ending.";
        revised["placement"] = moved["placement"]!.DeepClone();
        RecordEnvelope changed = run.Add("work-order", revised, supersedes: equivalent.Id);
        revised["placement"] = PolicyFixture.Body(equivalent)["placement"]!.DeepClone();
        run.Add("work-order", revised, supersedes: changed.Id);
        run.AssertValid();

        using EstateService service = EstateService.OpenReadOnly(run.Estate.Root);
        service.FlowClock = new WorkerClock(run.Estate.Clock);
        NextResponse initial = service.GoalNext(goal.Id)!;
        StatusResponse initialStatus = service.Status();
        Assert.NotEqual("done", EditorialStep(initial.Json).GetProperty("status").GetString());
        Assert.Equal("not-met", EditorialVerdict(initial.Json));

        RecordEnvelope acceptance = run.Accept(equivalent);
        run.AssertValid();
        Assert.Equal(equivalent.Reference, acceptance.Subject);
        Assert.Contains(run.Estate.Load().Findings, finding => finding.Code == "record.subject-stale" && finding.Severity == Severity.Warning
            && finding.Location == acceptance.ExpectedPath);

        service.FlowClock = new WorkerClock(run.Estate.Clock);
        NextResponse cleared = service.GoalNext(goal.Id)!;
        Assert.Equal("done", EditorialStep(cleared.Json).GetProperty("status").GetString());
        Assert.Equal("met", EditorialVerdict(cleared.Json));
        Assert.Empty(EditorialStep(cleared.Json).GetProperty("waitingWork").EnumerateArray());
        Assert.DoesNotContain("WORK-2  Order WORK-2", cleared.Text, StringComparison.Ordinal);
        StatusResponse clearedStatus = service.Status();
        Assert.False(Assert.Single(clearedStatus.Json.GetProperty("runs").EnumerateArray()).TryGetProperty("waitingSteps", out _));
        Assert.Empty(clearedStatus.LiveWaitingWork!.Value.GetProperty("steps").EnumerateArray());

        string action = $"Accept the earlier revision {equivalent.Id}";
        JsonElement initialStep = EditorialStep(initial.Json);
        AssertWaiting(initialStep, "planned", action);
        Assert.Contains(action, initial.Text, StringComparison.Ordinal);
        JsonElement expectedRows = initialStep.GetProperty("waitingWork");
        JsonElement historicalStep = Assert.Single(Assert.Single(initialStatus.Json.GetProperty("runs").EnumerateArray())
            .GetProperty("waitingSteps").EnumerateArray());
        Assert.True(JsonElement.DeepEquals(expectedRows, historicalStep.GetProperty("waitingWork")));
        JsonElement liveStep = Assert.Single(initialStatus.LiveWaitingWork!.Value.GetProperty("steps").EnumerateArray());
        Assert.True(JsonElement.DeepEquals(expectedRows, liveStep.GetProperty("waitingWork")));
    }

    [Fact]
    public void AnUnmetMinimumCanHaveNoWaitingPlacement()
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope goal = EditorialGoal(run, state: null, min: 2);
        run.AssertValid();

        JsonElement step = ReadStep(run, goal);
        Assert.NotEqual("done", step.GetProperty("status").GetString());
        Assert.Empty(step.GetProperty("waitingWork").EnumerateArray());
    }

    private static void AddStatus(ReleaseFlowFixture run, RecordEnvelope order, string state) =>
        run.Add("work-status", new JsonObject
        {
            ["status"] = state, ["note"] = "Changed the state of the editorial work.",
        }, subject: order.Reference);

    private static RecordEnvelope EditorialGoal(ReleaseFlowFixture run, string? state, int? min = null, int? max = null)
    {
        JsonObject template = JsonNode.Parse("""
            {
              "format": "vericairn.template/1", "kind": "flow", "id": "example/editorial-bounds", "version": "1.0.0",
              "purpose": "Clear the assigned editorial review of a manuscript.",
              "subject": { "summary": "a manuscript", "fields": [{ "name": "manuscript", "type": "record", "recordType": "work-order" }] },
              "roles": [{ "id": "editor", "holder": "person", "brief": "Check the manuscript review." }],
              "steps": [{
                "key": "editorial-clearance", "title": "Editorial clearance", "kind": "operation", "role": "editor", "required": true,
                "action": "Check the count of reviews in scope.", "recovery": "Resolve the remaining editorial issues.",
                "done": [{ "type": "work-order", "fields": { "placement.carrier": "{subject.manuscript}", "key": "WORK-2" } }]
              }]
            }
            """)!.AsObject();
        JsonNode predicate = template["steps"]![0]!["done"]![0]!;
        if (state is not null) predicate["state"] = state;
        if (min is int lower) predicate["min"] = lower;
        if (max is int upper) predicate["max"] = upper;

        JsonObject body = run.GoalBody(ReleaseFlowFixture.Version);
        body["title"] = "Clear the manuscript";
        body["objective"] = "Complete the editorial review.";
        body["roles"] = new JsonArray(FlowFixture.Role("editor", run.Estate.OperatorId));
        body["plan"]!["flow"] = new JsonObject
        {
            ["pin"] = FlowFixture.Pin(FlowFixture.Install(run.Estate, template)),
            ["subject"] = new JsonObject { ["manuscript"] = PolicyFixture.Ref(run.Carrier, exact: false) },
        };
        RecordEnvelope goal = run.Add("goal", body, supersedes: run.Goal.Id);
        run.Add("goal-status", new JsonObject
        {
            ["status"] = "active", ["note"] = "Activated the editorial flow.",
        }, subject: goal.Reference);
        return goal;
    }

    private static JsonElement ReadStep(ReleaseFlowFixture run, RecordEnvelope goal) => EditorialStep(ReadGoalNext(run, goal));

    private static JsonElement ReadGoalNext(ReleaseFlowFixture run, RecordEnvelope goal)
    {
        using EstateService service = EstateService.OpenReadOnly(run.Estate.Root);
        return service.GoalNext(goal.Id)!.Json;
    }

    private static JsonElement EditorialStep(JsonElement next) =>
        Assert.Single(next.GetProperty("steps").EnumerateArray(), step => step.GetProperty("key").GetString() == "editorial-clearance");

    private static string? EditorialVerdict(JsonElement next) =>
        Assert.Single(EditorialStep(next.GetProperty("flow")).GetProperty("done").EnumerateArray()).GetProperty("verdict").GetString();

    private static void AssertWaiting(JsonElement step, string expectedState, string clearAction)
    {
        JsonElement waiting = Assert.Single(step.GetProperty("waitingWork").EnumerateArray());
        Assert.Equal("WORK-2", waiting.GetProperty("key").GetString());
        Assert.Equal(expectedState, waiting.GetProperty("state").GetString());
        Assert.Contains(clearAction, waiting.GetProperty("action").GetString(), StringComparison.Ordinal);
    }
}
