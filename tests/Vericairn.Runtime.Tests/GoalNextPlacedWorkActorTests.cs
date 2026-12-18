// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.History;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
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

    [Fact]
    public void ClosingTheAssignedPublishersUnexpiredGrantClearsTheActor()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope publisher = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Assigned Publisher", ["roles"] = new JsonArray("contributor"),
        });
        DateTimeOffset expires = run.Estate.Clock.AddHours(1);
        RecordEnvelope grant = run.Add("authority", new JsonObject
        {
            ["grantee"] = publisher.Id, ["scope"] = new JsonArray(Scopes.Publication), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = run.Records.Decision.Id, ["expires"] = RecordParser.FormatTimestamp(expires),
        });
        JsonObject body = PolicyFixture.Body(run.First);
        body["role"] = "publisher";
        RecordEnvelope order = run.Add("work-order", body, supersedes: run.First.Id);
        Assign(run, order, publisher.Id);
        Checkpoint(run, "adoption");
        run.AssertValid();
        Assert.True(SignedHistory.Adopted(run.Estate.Load()));

        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", publisher.Id, "Assigned Publisher"));
        string canonicalBeforeClosing = service.Status().Json.GetRawText();

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("grant", grant.Id));
        RecordEnvelope after = run.Add("decision", run.Records.DecisionBody());
        run.AssertValid();
        Assert.True(after.AtTime < expires);
        EstateModel closed = run.Estate.Load();
        Assert.False(closed.HasRole(publisher.Id, Roles.Operator));
        Assert.False(closed.HasScopeAt(publisher.Id, Scopes.Publication, closed.ById[after.Id]));
        Assert.Contains(SignedHistory.Of(closed).Heads, head => head.Id == closing.Id);

        service.FlowClock = new WorkerClock(run.Estate.Clock.AddMinutes(1));
        string canonicalAfterClosing = service.Status().Json.GetRawText();
        Assert.NotEqual(canonicalBeforeClosing, canonicalAfterClosing);
        CheckActors(service, run.Goal, ("WORK-1", null, null));
        service.FlowClock = new WorkerClock(expires.AddMinutes(1));
        Assert.Equal(canonicalAfterClosing, service.Status().Json.GetRawText());
        CheckActors(service, run.Goal, ("WORK-1", null, null));
    }

    [Fact]
    public void ClosingTheAssignedFormerOperatorsRoleClearsTheActor()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        var contributor = new JsonObject
        {
            ["kind"] = "human", ["name"] = "Assigned Contributor", ["roles"] = new JsonArray(Roles.Operator, "contributor"),
        };
        RecordEnvelope person = run.Add("principal", contributor);
        var signer = run.Records.AdmitSigner(person.Id);
        Assign(run, run.First, person.Id);
        Checkpoint(run, "adoption");
        run.AssertValid();

        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", person.Id, "Assigned Contributor"));

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("role", person.Id));
        contributor["roles"] = new JsonArray("contributor");
        RecordEnvelope successor = run.Add("principal", contributor, supersedes: person.Id);
        run.AssertValid();
        EstateModel closed = run.Estate.Load();
        Assert.Equal(successor.Id, closed.CurrentPrincipal(person.Id)!.Id);
        Assert.True(closed.HasRole(person.Id, "contributor"));

        // Test the write on a separate in-memory record basis so the waiting projection reads the valid fixture.
        AuthoredRecord attempted = RecordAuthor.Create(new RecordDraft("work-status", person.Id,
            PolicyFixture.Element(new JsonObject { ["status"] = "active", ["note"] = "The assigned person starts." }),
            run.First.Reference, null, run.Estate.Clock.AddSeconds(1), null, run.Estate.RecordFormat), [signer]);
        EstateModel refused = EstateLoader.Load(run.Estate.Root, [.. EstateLoader.EnumerateRecordFiles(run.Estate.Root),
            new RecordFile(attempted.RelativePath, attempted.Bytes)]);
        Assert.Contains(refused.Findings, finding => finding.Code == "history.after-closing" &&
            finding.Location.StartsWith(attempted.RelativePath, StringComparison.Ordinal) && finding.Message.Contains(closing.Id, StringComparison.Ordinal));

        service.FlowClock = new WorkerClock(run.Estate.Clock.AddMinutes(1));
        CheckActors(service, run.Goal, ("WORK-1", null, null));
    }

    [Fact]
    public void AnUnrelatedAskDoesNotReplaceTheEligibleAssignee()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope assignee = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Assigned Contributor", ["roles"] = new JsonArray("contributor"),
        });
        RecordEnvelope secondOperator = run.Add("principal", new JsonObject
        {
            ["kind"] = "human", ["name"] = "Second Operator", ["roles"] = new JsonArray(Roles.Operator),
        });
        Assign(run, run.First, assignee.Id);
        RecordEnvelope workGoal = OrdinaryGoal(run);
        run.Add("ask", new JsonObject
        {
            ["to"] = secondOperator.Id, ["question"] = "Would an optional summary help?",
            ["recommendation"] = "Add the summary later.", ["consequence"] = "No optional summary.", ["state"] = "open",
        }, subject: run.First.Reference);
        run.AssertValid();

        EstateModel model = run.Estate.Load();
        NextEligible.GoalStep routed = Assert.Single(NextEligible.Routes(model, workGoal, Machine(run)).Steps);
        Assert.True(routed.Planned!.Eligible);
        Assert.Equal("assigned", routed.Route!.State);
        Assert.Equal(assignee.Id, routed.Route.Principal);
        Assert.Null(routed.Route.Ask);
        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", assignee.Id, "Assigned Contributor"));
    }

    private static void Assign(ReleaseFlowFixture run, RecordEnvelope order, string contributor)
    {
        JsonObject assignment = FlowFixture.AssignmentBody("carry-work", contributor);
        assignment.Remove("step");
        run.Add("assignment", assignment, subject: order.Reference);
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
