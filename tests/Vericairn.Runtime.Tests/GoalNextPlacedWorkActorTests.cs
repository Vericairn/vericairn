// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.History;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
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
    public void ClosingTheSponsorsUnexpiredSpendingGrantClearsTheActor()
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope sponsor = Person(run, "Test Sponsor", "contributor");
        var signer = run.Records.AdmitSigner(sponsor.Id);
        DateTimeOffset expires = run.Estate.Clock.AddHours(1);
        run.Add("authority", Grant(Scopes.LocalEngineering));
        RecordEnvelope spending = run.Add("authority", Grant("spending"));
        RecordEnvelope goal = ActivateAs(run, sponsor.Id, signer);
        Checkpoint(run, "adoption");
        run.AssertValid();
        Assert.True(SignedHistory.Adopted(run.Estate.Load()));
        Assert.False(Routing.DecidesForStep(run.Estate.Load(), sponsor.Id, run.First));
        using EstateService service = Open(run);
        CheckActors(service, goal, ("WORK-1", sponsor.Id, "Test Sponsor"), ("WORK-2", sponsor.Id, "Test Sponsor"));

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("grant", spending.Id));
        RecordEnvelope after = run.Add("decision", run.Records.DecisionBody());
        run.AssertValid();
        Assert.True(run.Estate.Clock.AddMinutes(1) < expires);
        EstateModel closed = run.Estate.Load();
        Assert.True(closed.HasScopeAt(sponsor.Id, Scopes.LocalEngineering, closed.ById[after.Id]));
        Assert.False(closed.HasScopeAt(sponsor.Id, "spending", closed.ById[after.Id]));
        AssertActRefused(run, closing, signer, "assignment", sponsor.Id, OrdinaryAssignment(run.Estate.BuilderId), run.First.Reference);

        service.FlowClock = new WorkerClock(run.Estate.Clock.AddMinutes(1));
        CheckActors(service, goal, ("WORK-1", null, null), ("WORK-2", null, null));

        JsonObject Grant(string scope) => new()
        {
            ["grantee"] = sponsor.Id, ["scope"] = new JsonArray(scope), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = run.Records.Decision.Id,
            ["expires"] = RecordParser.FormatTimestamp(expires),
        };
    }

    [Fact]
    public void ClosingTheRootOperatorsUnexpiredSpendingGrantClearsTheAcceptanceActor()
    {
        using var run = new ReleaseFlowFixture();
        (RecordEnvelope work, RecordEnvelope spending, DateTimeOffset expires) = SubmittedWorkWithSpendingGrant(run);
        string root = run.Estate.OperatorId;
        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", root, "Test Operator"), ("WORK-2", root, "Test Operator"),
            ("WORK-4", root, "Test Operator"));

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("grant", spending.Id));
        DateTimeOffset observation = run.Estate.Clock.AddMinutes(1);
        run.AssertValid();
        Assert.True(observation < expires);
        AssertActRefused(run, closing, run.Records.OperatorSigner, "acceptance", root, new JsonObject
        {
            ["statement"] = "Accept the exact record.", ["basis"] = new JsonArray(), ["self"] = true,
        }, work.Reference);

        service.FlowClock = new WorkerClock(observation);
        CheckActors(service, run.Goal, ("WORK-1", null, null), ("WORK-2", null, null), ("WORK-4", null, null));
    }

    [Fact]
    public void TheRootOperatorsAnchoredAcceptanceStillClearsTheWaitingRow()
    {
        using var run = new ReleaseFlowFixture();
        (RecordEnvelope work, RecordEnvelope spending, _) = SubmittedWorkWithSpendingGrant(run);
        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("grant", spending.Id));
        RecordEnvelope acceptance = run.Accept(work);

        EstateModel refused = run.Estate.Load();
        Assert.False(refused.Counts(refused.ById[acceptance.Id]));
        Assert.Contains(refused.Findings, finding => finding.Code == "history.after-closing" &&
            finding.Location.StartsWith(acceptance.ExpectedPath, StringComparison.Ordinal) && finding.Message.Contains(closing.Id, StringComparison.Ordinal));

        Checkpoint(run, "manual", anchored: [acceptance]);
        run.AssertValid();
        EstateModel anchored = run.Estate.Load();
        Assert.True(anchored.Counts(anchored.ById[acceptance.Id]));
        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", null, null), ("WORK-2", null, null));
    }

    [Fact]
    public void ClosingTheSponsorsOperatorRoleClearsTheActor()
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope sponsor = Person(run, "Operator Sponsor", Roles.Operator);
        var signer = run.Records.AdmitSigner(sponsor.Id);
        RecordEnvelope goal = ActivateAs(run, sponsor.Id, signer);
        Checkpoint(run, "adoption");
        run.AssertValid();
        Assert.True(SignedHistory.Adopted(run.Estate.Load()));
        using EstateService service = Open(run);
        CheckActors(service, goal, ("WORK-1", sponsor.Id, "Operator Sponsor"), ("WORK-2", sponsor.Id, "Operator Sponsor"));

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("role", sponsor.Id));
        run.AssertValid();
        AssertActRefused(run, closing, signer, "assignment", sponsor.Id, OrdinaryAssignment(run.Estate.BuilderId), run.First.Reference);

        service.FlowClock = new WorkerClock(run.Estate.Clock.AddMinutes(1));
        CheckActors(service, goal, ("WORK-1", null, null), ("WORK-2", null, null));
    }

    [Fact]
    public void ClosingTheScopedAskAddresseeRoleClearsTheActor()
    {
        using var run = new ReleaseFlowFixture();
        run.Accept(run.Second);
        RecordEnvelope addressee = Person(run, "Ask Addressee", Roles.Operator);
        var signer = run.Records.AdmitSigner(addressee.Id);
        RecordEnvelope ask = run.Add("ask", new JsonObject
        {
            ["to"] = addressee.Id, ["goal"] = run.Goal.Id, ["question"] = "Can the first order proceed?",
            ["recommendation"] = "Proceed with it.", ["consequence"] = "The placed work waits.", ["state"] = "open",
        }, subject: run.First.Reference);
        Checkpoint(run, "adoption");
        run.AssertValid();
        Assert.True(SignedHistory.Adopted(run.Estate.Load()));
        using EstateService service = Open(run);
        CheckActors(service, run.Goal, ("WORK-1", addressee.Id, "Ask Addressee"));

        RecordEnvelope closing = Checkpoint(run, "closing", closes: ("role", addressee.Id));
        run.AssertValid();
        Assert.Equal(ask.Id, Assert.Single(OperatorAnswers.Answerable(run.Estate.Load(), addressee.Id)).Id);
        DateTimeOffset at = run.Estate.Clock.AddSeconds(1);
        JsonObject answer = OperatorAnswers.DecisionBody(ask, addressee.Id, Ulid.NewUlid(at).Value,
            RecordParser.FormatTimestamp(at), 1, "medium");
        AssertActRefused(run, closing, signer, "decision", addressee.Id, answer);

        service.FlowClock = new WorkerClock(run.Estate.Clock.AddMinutes(1));
        CheckActors(service, run.Goal, ("WORK-1", null, null));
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

        AssertActRefused(run, closing, signer, "work-status", person.Id,
            new JsonObject { ["status"] = "active", ["note"] = "The assigned person starts." }, run.First.Reference);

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

    private static (RecordEnvelope Work, RecordEnvelope Spending, DateTimeOffset Expires) SubmittedWorkWithSpendingGrant(ReleaseFlowFixture run)
    {
        RecordEnvelope work = run.Add("work-order", run.Order("WORK-4", placed: true));
        run.Add("work-status", new JsonObject { ["status"] = "submitted", ["note"] = "Waiting for acceptance." }, subject: work.Reference);
        DateTimeOffset expires = run.Estate.Clock.AddHours(1);
        RecordEnvelope spending = run.Add("authority", new JsonObject
        {
            ["grantee"] = run.Estate.OperatorId, ["scope"] = new JsonArray(Scopes.Spending), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = run.Records.Decision.Id,
            ["expires"] = RecordParser.FormatTimestamp(expires),
        });
        Checkpoint(run, "adoption");
        run.AssertValid();
        Assert.True(SignedHistory.Adopted(run.Estate.Load()));
        return (work, spending, expires);
    }

    private static RecordEnvelope Person(ReleaseFlowFixture run, string name, string role) =>
        run.Add("principal", new JsonObject { ["kind"] = "human", ["name"] = name, ["roles"] = new JsonArray(role) });

    private static RecordEnvelope ActivateAs(ReleaseFlowFixture run, string sponsor, IRecordSigner signer)
    {
        JsonObject body = run.GoalBody(ReleaseFlowFixture.Version);
        body["sponsor"] = sponsor;
        RecordEnvelope goal = run.Add("goal", body, supersedes: run.Goal.Id);
        run.Estate.Add("goal-status", sponsor, """{"status":"active","note":"The sponsor activated the release."}""",
            goal.Reference, signer: signer);
        return goal;
    }

    private static void AssertActRefused(ReleaseFlowFixture run, RecordEnvelope closing, IRecordSigner signer,
        string type, string by, JsonObject body, RecordReference? subject = null)
    {
        // Load the proposed act separately so the waiting projection still reads a valid estate.
        AuthoredRecord attempted = RecordAuthor.Create(new RecordDraft(type, by, PolicyFixture.Element(body),
            subject, null, run.Estate.Clock.AddSeconds(1), null, run.Estate.RecordFormat), [signer]);
        EstateModel refused = EstateLoader.Load(run.Estate.Root, [.. EstateLoader.EnumerateRecordFiles(run.Estate.Root),
            new RecordFile(attempted.RelativePath, attempted.Bytes)]);
        Assert.Contains(refused.Findings, finding => finding.Code == "history.after-closing" &&
            finding.Location.StartsWith(attempted.RelativePath, StringComparison.Ordinal) && finding.Message.Contains(closing.Id, StringComparison.Ordinal));
        Assert.False(refused.Counts(refused.ById[attempted.Envelope.Id]));
    }

    private static JsonObject OrdinaryAssignment(string contributor)
    {
        JsonObject assignment = FlowFixture.AssignmentBody("carry-work", contributor);
        assignment.Remove("step");
        return assignment;
    }

    private static void Assign(ReleaseFlowFixture run, RecordEnvelope order, string contributor) =>
        run.Add("assignment", OrdinaryAssignment(contributor), subject: order.Reference);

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
        Assert.All(new[] { step, liveStep, recordedStep }, projection =>
            Assert.Equal(actors, projection.GetProperty("waitingWork").EnumerateArray().Select(row =>
                (row.GetProperty("key").GetString(), row.GetProperty("waitsOn").GetString(), row.GetProperty("waitsOnName").GetString()))));
    }

    private static RecordEnvelope Checkpoint(ReleaseFlowFixture run, string trigger, (string Kind, string Id)? closes = null,
        IEnumerable<RecordEnvelope>? anchored = null)
    {
        EstateModel model = run.Estate.Load();
        CheckpointDraft draft = SignedHistory.Prepare(model, trigger,
            trigger == "adoption" ? model.Records.Where(r => r.Signatures.Count == 0) : anchored, closes: closes);
        foreach (byte[] bytes in draft.Objects)
        {
            string path = Path.Combine(run.Estate.Root, EstateLayout.ObjectsDirectory, ContentHash.Sha256(bytes)[ContentHash.Prefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        return run.Add("history-checkpoint", JsonNode.Parse(draft.Body.GetRawText())!.AsObject());
    }
}
