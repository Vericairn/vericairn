// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.History;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class GoalNextPlacedWorkActorTests
{
    [Fact]
    public void AServiceAssignmentDoesNotNameTheServiceAsTheWaitingActor()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope servicePrincipal = run.Add("principal", new JsonObject
        {
            ["kind"] = "service", ["name"] = "Test Service", ["roles"] = new JsonArray("contributor"),
        });
        JsonObject assignment = FlowFixture.AssignmentBody("carry-work", servicePrincipal.Id);
        assignment.Remove("step");
        run.Add("assignment", assignment, subject: run.First.Reference);
        RecordEnvelope workGoal = OrdinaryGoal(run);
        run.AssertValid();

        EstateModel model = run.Estate.Load();
        NextEligible.Route route = Assert.Single(NextEligible.Routes(model, workGoal, Machine(run)).Steps).Route!;
        Routing.Candidate assigned = Assert.Single(route.Candidates);
        Assert.Equal(servicePrincipal.Id, assigned.Principal);
        Assert.Contains("a service principal carries no step", assigned.Reasons);
        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", null, null));
    }

    [Fact]
    public void AnAskBlockingTheOrderNamesItsOwnAddressee()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope secondOperator = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Second Operator", ["roles"] = new JsonArray("operator"),
        });
        RecordEnvelope otherOrder = run.Add("work-order", run.Order("OTHER-1"));
        RecordEnvelope ask = run.Add("ask", new JsonObject
        {
            ["to"] = secondOperator.Id, ["question"] = "Can the other order proceed?",
            ["recommendation"] = "Proceed with it.", ["consequence"] = "The placed work waits.", ["state"] = "open",
        }, subject: otherOrder.Reference);
        JsonObject body = PolicyFixture.Body(run.First);
        body["blockedBy"] = new JsonArray(PolicyFixture.Ref(ask, exact: false));
        run.Add("work-order", body, supersedes: run.First.Id);
        RecordEnvelope workGoal = OrdinaryGoal(run);
        run.AssertValid();

        EstateModel model = run.Estate.Load();
        NextEligible.GoalStep routed = Assert.Single(NextEligible.Routes(model, workGoal, Machine(run)).Steps);
        Assert.Equal(ask.Id, Assert.Single(routed.Planned!.Relations, relation => relation.Holds).Holder!.Id);
        Assert.Null(routed.Route);
        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", secondOperator.Id, "Second Operator"));
    }

    [Fact]
    public void ClosingTheSponsorsUnexpiredAssignmentGrantClearsTheActor()
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope sponsor = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Test Sponsor", ["roles"] = new JsonArray("contributor"),
        });
        run.Add("authority", Grant("spending"));
        DateTimeOffset expires = run.Estate.Clock.AddHours(1);
        JsonObject localEngineering = Grant("local-engineering");
        localEngineering["expires"] = RecordParser.FormatTimestamp(expires);
        RecordEnvelope grant = run.Add("authority", localEngineering);
        JsonObject body = run.GoalBody(ReleaseFlowFixture.Version);
        body["sponsor"] = sponsor.Id;
        RecordEnvelope goal = run.Add("goal", body, supersedes: run.Goal.Id);
        run.Estate.Add("goal-status", sponsor.Id, """{"status":"active","note":"The sponsor activated the release."}""", goal.Reference);
        Checkpoint(run, "adoption");
        run.AssertValid();
        Assert.True(SignedHistory.Adopted(run.Estate.Load()));
        Assert.False(Routing.DecidesForStep(run.Estate.Load(), sponsor.Id, run.First));

        using EstateService service = Open(run);
        CheckActors(service, goal, ("WORK-1", sponsor.Id, "Test Sponsor"), ("WORK-2", sponsor.Id, "Test Sponsor"));

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("grant", grant.Id));
        RecordEnvelope after = run.Add("decision", run.Records.DecisionBody());
        run.AssertValid();
        Assert.True(closing.AtTime < expires);
        EstateModel closed = run.Estate.Load();
        Assert.False(closed.HasScopeAt(sponsor.Id, "local-engineering", closed.ById[after.Id]));
        Assert.True(closed.HasScopeAt(sponsor.Id, "spending", closed.ById[after.Id]));
        service.FlowClock = new WorkerClock(run.Estate.Clock.AddMinutes(1));
        string canonical = service.Status().Json.GetRawText();
        CheckActors(service, goal, ("WORK-1", null, null), ("WORK-2", null, null));

        service.FlowClock = new WorkerClock(expires.AddMinutes(1));
        Assert.Equal(canonical, service.Status().Json.GetRawText());
        CheckActors(service, goal, ("WORK-1", null, null), ("WORK-2", null, null));

        JsonObject Grant(string scope) => new()
        {
            ["grantee"] = sponsor.Id, ["scope"] = new JsonArray(scope), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = run.Records.Decision.Id,
        };
    }

    private static EstateService Open(ReleaseFlowFixture run)
    {
        EstateService service = EstateService.OpenReadOnly(run.Estate.Root);
        service.FlowClock = new WorkerClock(run.Estate.Clock);
        return service;
    }

    private static RecordEnvelope OrdinaryGoal(ReleaseFlowFixture run)
    {
        JsonObject body = run.GoalBody(ReleaseFlowFixture.Version);
        body["title"] = "Carry the first order";
        body["plan"]!.AsObject().Remove("flow");
        body["plan"]!["workOrders"] = new JsonArray(run.First.Id);
        return run.Add("goal", body);
    }

    private static Routing.Machine Machine(ReleaseFlowFixture run) => new([], _ => false, (_, _) => [], run.Estate.Clock);

    private static void CheckActors(EstateService service, RecordEnvelope goal, params (string? Key, string? Id, string? Name)[] actors)
    {
        JsonElement next = service.GoalNext(goal.Id)!.Json.GetProperty("steps");
        JsonElement step = Assert.Single(next.EnumerateArray(), candidate => candidate.GetProperty("key").GetString() == "placed-work");
        StatusResponse status = service.Status();
        JsonElement recorded = Assert.Single(status.Json.GetProperty("runs").EnumerateArray());
        Assert.Equal("record-time", recorded.GetProperty("waitingStepsBasis").GetString());
        JsonElement liveStep = Assert.Single(status.LiveWaitingWork!.Value.GetProperty("steps").EnumerateArray());
        JsonElement recordedStep = Assert.Single(recorded.GetProperty("waitingSteps").EnumerateArray());
        foreach (JsonElement projection in new[] { step, liveStep, recordedStep })
        {
            Assert.Equal(actors, projection.GetProperty("waitingWork").EnumerateArray().Select(row =>
                (row.GetProperty("key").GetString(), row.GetProperty("waitsOn").GetString(), row.GetProperty("waitsOnName").GetString())));
        }
    }

    private static RecordEnvelope Checkpoint(ReleaseFlowFixture run, string trigger, (string Kind, string Id)? closes = null)
    {
        EstateModel model = run.Estate.Load();
        CheckpointDraft draft = SignedHistory.Prepare(model, trigger,
            trigger == "adoption" ? model.Records.Where(r => r.Signatures.Count == 0) : null, closes: closes);
        foreach (byte[] bytes in draft.Objects)
        {
            string path = Path.Combine(run.Estate.Root, EstateLayout.ObjectsDirectory, ContentHash.Sha256(bytes)[ContentHash.Prefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        return run.Add("history-checkpoint", JsonNode.Parse(draft.Body.GetRawText())!.AsObject());
    }
}
