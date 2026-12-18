// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class GoalNextPlacedWorkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoalNextDropsPlacedWorkAsItsCurrentRevisionsAreAccepted(bool firstParty)
    {
        using var run = new ReleaseFlowFixture(firstParty);
        RecordEnvelope active = run.Add("work-order", run.Order("WORK-0", placed: true));
        RecordEnvelope paused = run.Add("work-order", run.Order("WORK-3", placed: true));
        RecordEnvelope submitted = run.Add("work-order", run.Order("WORK-4", placed: true));
        run.Add("work-order", run.Order("OTHER-1"));
        StatusOf(run, active, "active");
        StatusOf(run, paused, "paused");
        StatusOf(run, submitted, "submitted");
        JsonObject assignment = FlowFixture.AssignmentBody("active-work", run.Estate.BuilderId);
        assignment.Remove("step");
        assignment["brief"]!["permittedChanges"] = new JsonArray("fixture");
        run.Add("assignment", assignment, subject: active.Reference);
        RecordEnvelope secondOperator = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Second Operator", ["roles"] = new JsonArray("operator"),
        });
        AskAbout(run, paused, run.Reviewer);
        AskAbout(run, run.Second, secondOperator.Id);
        run.AssertValid();

        JsonElement step = PlacedWork(run);
        Assert.NotEqual("done", step.GetProperty("status").GetString());
        Assert.Equal(
            [("WORK-0", "Order WORK-0", "active"), ("WORK-1", "Order WORK-1", "planned"), ("WORK-2", "Order WORK-2", "planned"),
             ("WORK-3", "Order WORK-3", "paused"), ("WORK-4", "Order WORK-4", "submitted")],
            Waiting(step).Select(Work));
        Assert.Equal(
            [(run.Estate.BuilderId, "Test Builder"), (run.Estate.OperatorId, "Test Operator"), (secondOperator.Id, "Second Operator"),
             (null, null), (run.Estate.OperatorId, "Test Operator")],
            Waiting(step).Select(Principal));

        run.Accept(run.First);
        step = PlacedWork(run);
        Assert.NotEqual("done", step.GetProperty("status").GetString());
        Assert.Equal(["WORK-0", "WORK-2", "WORK-3", "WORK-4"], Waiting(step).Select(w => w.GetProperty("key").GetString()));

        run.Accept(active);
        run.Accept(run.Second);
        run.Accept(paused);
        run.Accept(submitted);
        step = PlacedWork(run);
        Assert.Empty(Waiting(step));
        Assert.Equal("done", step.GetProperty("status").GetString());
    }

    [Fact]
    public void GoalNextNamesAnUnassignedOrdersSponsorOnlyWithAssignmentAuthority()
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope sponsor = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Test Sponsor", ["roles"] = new JsonArray("contributor"),
        });
        RecordEnvelope basis = run.Add("decision", run.Records.DecisionBody());
        run.Add("authority", new JsonObject
        {
            ["grantee"] = sponsor.Id, ["scope"] = new JsonArray("spending"), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = basis.Id,
        });
        JsonObject releaseBody = run.GoalBody(ReleaseFlowFixture.Version);
        releaseBody["sponsor"] = sponsor.Id;
        RecordEnvelope releaseGoal = run.Add("goal", releaseBody, supersedes: run.Goal.Id);
        run.Estate.Add("goal-status", sponsor.Id, """{"status":"active","note":"The sponsor activated the release goal."}""", releaseGoal.Reference);

        JsonObject workGoal = run.GoalBody(ReleaseFlowFixture.Version);
        workGoal["sponsor"] = sponsor.Id;
        workGoal["title"] = "Carry the first order";
        workGoal["plan"]!.AsObject().Remove("flow");
        workGoal["plan"]!["workOrders"] = new JsonArray(run.First.Id);
        run.Add("goal", workGoal);
        run.AssertValid();

        Assert.Equal([(sponsor.Id, "Test Sponsor"), (null, null)], Waiting(Step(run, releaseGoal.Id, "placed-work")).Select(Principal));
    }

    [Fact]
    public void GoalNextReportsEarlierAcceptanceAtTheCurrentRevision()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.First);
        run.Accept(run.Second);
        JsonObject body = PolicyFixture.Body(run.First);
        body["title"] = "Order WORK-1, revised";
        RecordEnvelope revised = run.Add("work-order", body, supersedes: run.First.Id);

        JsonElement step = PlacedWork(run);
        Assert.NotEqual("done", step.GetProperty("status").GetString());
        JsonElement waiting = Assert.Single(Waiting(step));
        Assert.Equal(("WORK-1", "Order WORK-1, revised", "accepted (earlier revision)"), Work(waiting));
        Assert.Equal((run.Estate.OperatorId, "Test Operator"), Principal(waiting));

        run.Accept(revised);
        step = PlacedWork(run);
        Assert.Empty(Waiting(step));
        Assert.Equal("done", step.GetProperty("status").GetString());
    }

    [Fact]
    public void GoalNextExcludesTheCarrierPlacedInItself()
    {
        using var run = new ReleaseFlowFixture();
        JsonObject body = run.Order("REL-1", releasePlan: true, placed: true);
        run.Add("work-order", body, supersedes: run.Carrier.Id);
        run.AssertValid();

        Assert.Equal(["WORK-1", "WORK-2"], Waiting(PlacedWork(run)).Select(w => w.GetProperty("key").GetString()));

        run.Accept(run.First);
        run.Accept(run.Second);
        JsonElement step = PlacedWork(run);
        Assert.Empty(Waiting(step));
        Assert.Equal("done", step.GetProperty("status").GetString());
    }

    [Fact]
    public void GoalNextUsesTheBoundPredicateOfAnEditorialFlow()
    {
        using var run = new ReleaseFlowFixture();
        StatusOf(run, run.First, "active");
        StatusOf(run, run.Second, "active");
        JsonObject template = JsonNode.Parse("""
            {
              "format": "vericairn.template/1", "kind": "flow", "id": "example/editorial", "version": "1.0.0",
              "purpose": "Clear the assigned editorial review of a manuscript.",
              "subject": { "summary": "a manuscript", "fields": [{ "name": "manuscript", "type": "record", "recordType": "work-order" }] },
              "roles": [{ "id": "editor", "holder": "person", "brief": "Check the manuscript review." }],
              "steps": [{
                "key": "editorial-clearance", "title": "Editorial clearance", "kind": "operation", "role": "editor", "required": true,
                "action": "Confirm the substantive review is accepted.", "recovery": "Resolve the remaining editorial issues.",
                "done": [{ "type": "work-order", "fields": { "placement.carrier": "{subject.manuscript}", "key": "WORK-2" }, "state": "active", "max": 0 }]
              }]
            }
            """)!.AsObject();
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
        run.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activated the editorial flow." }, subject: goal.Reference);
        run.AssertValid();

        JsonElement step = Step(run, goal.Id, "editorial-clearance");
        Assert.Equal(("WORK-2", "Order WORK-2", "active"), Work(Assert.Single(Waiting(step))));

        run.Accept(run.Second);
        step = Step(run, goal.Id, "editorial-clearance");
        Assert.Empty(Waiting(step));
        Assert.Equal("done", step.GetProperty("status").GetString());
    }

    private static void StatusOf(ReleaseFlowFixture run, RecordEnvelope order, string state) =>
        run.Add("work-status", new JsonObject { ["status"] = state, ["note"] = "The state of the placed work." }, subject: order.Reference);

    private static void AskAbout(ReleaseFlowFixture run, RecordEnvelope subject, string addressee) =>
        run.Add("ask", new JsonObject
        {
            ["to"] = addressee, ["goal"] = run.Goal.Id, ["question"] = "Can the placed work proceed?",
            ["recommendation"] = "Proceed with the work.", ["consequence"] = "The work waits.", ["state"] = "open",
        }, subject: subject.Reference);

    private static JsonElement PlacedWork(ReleaseFlowFixture run) => Step(run, run.Goal.Id, "placed-work");

    private static JsonElement Step(ReleaseFlowFixture run, string goal, string key)
    {
        using EstateService service = EstateService.OpenReadOnly(run.Estate.Root);
        return Assert.Single(service.GoalNext(goal)!.Json.GetProperty("steps").EnumerateArray(), step => step.GetProperty("key").GetString() == key);
    }

    private static JsonElement.ArrayEnumerator Waiting(JsonElement step) => step.GetProperty("waitingWork").EnumerateArray();

    private static (string? Key, string? Title, string? State) Work(JsonElement work) =>
        (work.GetProperty("key").GetString(), work.GetProperty("title").GetString(), work.GetProperty("state").GetString());

    private static (string? Id, string? Name) Principal(JsonElement work) =>
        (work.GetProperty("waitsOn").GetString(), work.GetProperty("waitsOnName").GetString());
}
