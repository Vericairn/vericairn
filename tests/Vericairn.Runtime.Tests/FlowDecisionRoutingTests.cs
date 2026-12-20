// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Decision steps under goal step and goal decide (the estate's design/flow.md § 5; PROC-19): goal step gives a decision step to the
/// principal its role reaches, a person asked or an agent routed, with a brief naming its paths; the person decides with goal decide,
/// which records the result of the assignment with its paths, reasons and evidence by hash, refusing every problem before anything is
/// written; goal step then takes the path chosen; and a decision the flow requires of a person is never routed to, or decided by, an agent.
/// </summary>
public class FlowDecisionRoutingTests
{
    [Theory]
    [InlineData("none", "result.decision")]
    [InlineData("inside", "result.decision")]
    [InlineData("definition", "flow.template-link")]
    [InlineData("outside", "refused")]
    [InlineData("outside-at-admission", "refused")]
    public void AnExclusiveDecisionCannotBeStoredBesideATemplateLink(string linkTarget, string expected)
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run, Gate(), body => Roles(body, op, op));
        GoalStepResponse drafting = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
        Assert.True(drafting.Ok, drafting.Message);
        FlowStepRoutingTests.Done(run, drafting.Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
        GoalStepResponse asked = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
        Assert.True(asked.Ok, asked.Message);
        string attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(asked.Assignment!.Id, op, "the run's decision", "Decide."))).Id;
        int before = EstateLoader.EnumerateRecordFiles(run.Estate.Root).Count;
        var request = new ResultRequest(attempt, op, RunEstate.Json("""
            {"outcome":"completed","summary":"Decided.","outputs":[],"evidence":[],"checks":[],
             "limitations":[],"unresolvedEffects":[],"nextStep":"none",
             "decision":{"paths":["ship","drop"],"reasons":"Both paths.","evidence":[]}}
            """));

        using var outside = new TestEstate();
        outside.WriteFile("note.txt", "External fixture contents.");
        run.Estate.WriteFile("docs/note.txt", "An estate note.");
        const string path = "docs/templates/zz.json";
        string link = Path.Combine(run.Estate.Root, path);
        string refused = $"Refusing estate path \"{path}\": symbolic links and reparse points are not permitted.";
        switch (linkTarget)
        {
            case "inside":
                Link(link, "../note.txt");
                break;
            case "definition":
                link = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(link)!));
                File.Move(link, Path.Combine(run.Estate.Root, "docs", "retained.json"));
                Link(link, "../retained.json");
                break;
            case "outside":
                Link(link, Path.Combine(outside.Root, "note.txt"));
                Assert.Equal(refused, Assert.Throws<EstatePathRefusedException>(() => run.Service.Result(request)).Message);
                Assert.Equal(before, EstateLoader.EnumerateRecordFiles(run.Estate.Root).Count);
                File.Delete(link);
                // Once the load can proceed, the same submission still fails the transition rule.
                expected = "result.decision";
                break;
            case "outside-at-admission":
                run.Service.BeforeValidatingRecords = _ => Link(link, Path.Combine(outside.Root, "note.txt"));
                break;
        }

        WriteOutcome written;
        try
        {
            written = run.Service.Result(request);
        }
        finally
        {
            // Disposal reloads the estate to remove the fixture's device keys.
            if (linkTarget == "outside-at-admission") File.Delete(link);
        }
        Assert.False(written.Ok, "The invalid decision was stored.");
        Assert.Equal(before, EstateLoader.EnumerateRecordFiles(run.Estate.Root).Count);
        if (expected == "refused")
        {
            Assert.Equal(expected, written.Problem!.Code);
            Assert.Equal("Not written: " + refused, written.Problem.Message);
            FindingDto finding = Assert.Single(written.Problem.Findings);
            Assert.Equal(new FindingDto("error", "validation.interrupted", path,
                "Validation stopped while checking the proposed estate. Not written: " + refused), finding);
        }
        else
        {
            Assert.Equal("rejected", written.Problem!.Code);
            FindingDto finding = Assert.Single(written.Problem.Findings, f => f.Code == expected);
            string message = linkTarget == "definition" ? "docs/templates/" + Path.GetFileName(link) : "takes one path";
            Assert.Contains(message, finding.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("goal-status", "goal-status.unsettled")]
    [InlineData("assignment", "assignment.step")]
    [InlineData("operator-request", "operator-request.flow-step")]
    [InlineData("observation", "observation.flow-decision")]
    public void AFlowDependentRecordCannotBeWrittenWhenItsDefinitionIsLinked(string type, string ruleCode)
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string id = FlowStepRoutingTests.Run(run, Gate(), body => Roles(body, op, op));
        EstateModel model = run.Estate.Load();
        RecordEnvelope goal = model.ById[id];
        RecordEnvelope order = FlowRuns.Work(model, goal)!;
        string subject = type is "assignment" or "operator-request"
            ? $"work-order:{order.Id}:{order.ComputedHash}"
            : $"goal:{id}:{goal.ComputedHash}";
        JsonElement body = type switch
        {
            "goal-status" => RunEstate.Json("""
                {"status":"closed","note":"Close the run.","unsettled":[{"key":"nosuchstep","reason":"Deferred."}]}
                """),
            "assignment" => JsonSerializer.SerializeToElement(FlowFixture.AssignmentBody("nosuchstep", op, repository: run.Resource)),
            "operator-request" => JsonSerializer.SerializeToElement(StepRequest(op, id)),
            _ => JsonSerializer.SerializeToElement(new JsonObject
            {
                ["kind"] = FlowDecisions.ObservationKind,
                ["asOf"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
                ["summary"] = "Rule seven selected the path.",
                ["limitations"] = new JsonArray(),
                ["facts"] = new JsonObject { ["step"] = "gate", ["rule"] = "7", ["paths"] = new JsonArray("ship"), ["read"] = new JsonArray() },
            }),
        };
        var request = new NewRecordRequest(type, op, body, Subject: subject);
        WriteOutcome invalid = run.Service.NewRecord(request);
        Assert.False(invalid.Ok);
        Assert.Contains(invalid.Problem!.Findings, f => f.Code == ruleCode);

        TemplatePin pin = FlowRuns.Pin(goal)!;
        string template = TemplateFixture.TemplatePath(pin.Id, pin.Version);
        TemplateFixture.MakeUnavailable(run.Estate, template, "linked");
        AssertLinkedDefinitionRefusal(run, template, () => run.Service.NewRecord(request));
    }

    [Fact]
    public void ARunGoalCannotBeWrittenWhenItsDefinitionIsLinkedAtAdmission()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string id = FlowStepRoutingTests.Run(run, Gate(), body => Roles(body, op, op));
        RecordEnvelope goal = run.Estate.Load().ById[id];
        TemplatePin pin = FlowRuns.Pin(goal)!;
        string template = TemplateFixture.TemplatePath(pin.Id, pin.Version);
        JsonObject body = JsonNode.Parse(goal.Body.GetRawText())!.AsObject();
        body["title"] = "Revise the gate run";
        var request = new GoalProposeRequest(op, JsonSerializer.SerializeToElement(body), Supersedes: id);

        AssertLinkedDefinitionRefusal(run, template, () => run.Service.GoalPropose(request),
            () => TemplateFixture.MakeUnavailable(run.Estate, template, "linked"));
    }

    private static JsonObject StepRequest(string op, string goal)
    {
        const string command = "vericairn goal";
        return new JsonObject
        {
            ["to"] = op, ["askedBy"] = op, ["action"] = "Carry a reserved step.", ["why"] = "The step is next.",
            ["recommendation"] = "Run the command yourself.", ["consequence"] = "The step waits.",
            ["kind"] = "action", ["destination"] = "the step's reserved act",
            ["content"] = new JsonArray(new JsonObject
            {
                ["kind"] = "command", ["text"] = command, ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes(command)),
            }),
            ["flowStep"] = new JsonObject { ["goal"] = goal, ["key"] = "nosuchstep" },
        };
    }

    private static void AssertLinkedDefinitionRefusal(RunEstate run, string template, Func<WriteOutcome> write, Action? beforeValidation = null)
    {
        int before = EstateLoader.EnumerateRecordFiles(run.Estate.Root).Count;
        string? path = null;
        run.Service.BeforeValidatingRecords = records =>
        {
            path = Assert.Single(records).RelativePath;
            beforeValidation?.Invoke();
        };

        WriteOutcome refused = write();
        Assert.False(refused.Ok, "The write was admitted despite the unavailable flow.");
        Assert.Equal("rejected", refused.Problem!.Code);
        FindingDto finding = Assert.Single(refused.Problem.Findings, f => f.Code == "flow.template-link");
        Assert.Equal((path, "error"), (finding.Location, finding.Severity));
        Assert.Contains(template, finding.Message, StringComparison.Ordinal);
        Assert.Equal(before, EstateLoader.EnumerateRecordFiles(run.Estate.Root).Count);
    }

    private static void Link(string path, string target)
    {
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception error) when (OperatingSystem.IsWindows()
            && (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
        {
            Assert.Skip("Creating a file symlink needs Windows Developer Mode or the symbolic-link privilege.");
        }
    }

    [Fact]
    public void GoalStepAsksThePersonInTheRoleAndGoalDecideRecordsTheirDecisionBeforeGoalStepTakesThePath()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run, Gate(), body => Roles(body, op, op));
        GoalStepResponse drafting = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
        Assert.True(drafting.Ok, drafting.Message);
        RecordWritten lyrics = FlowStepRoutingTests.Done(run, drafting.Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);

        // Nothing holds the decision until goal step gives it to the approver; every refusal comes before anything is written.
        int before = run.Estate.Load().Records.Count;
        WriteOutcome early = run.Service.GoalDecide(goal, new GoalDecideRequest(op, "gate", ["ship"], "Ready."));
        Assert.False(early.Ok);
        Assert.Contains("No assignment holds step gate for this round", early.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(before, run.Estate.Load().Records.Count);

        GoalStepResponse asked = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
        Assert.True(asked.Ok, asked.Message);
        Assert.Equal(("ask", "gate", "person", op), (asked.Outcome, asked.Step, asked.Route, asked.Principal));
        RecordEnvelope question = run.Estate.Load().ById[asked.Ask!.Id];
        Assert.StartsWith("Will you decide gate Step gate, a step of goal Release the song, among its paths (ship, to step release; drop, to the end of the run)?", EstateModel.BodyString(question, "question"), StringComparison.Ordinal);
        Assert.StartsWith("Decide it from assignment", EstateModel.BodyString(question, "recommendation"), StringComparison.Ordinal);
        RecordEnvelope assignment = run.Estate.Load().ById[asked.Assignment!.Id];
        string criteria = assignment.Body.GetProperty("brief").GetProperty("reviewCriteria").EnumerateArray().First().GetString()!;
        Assert.Contains("Decide among its paths (ship, to step release; drop, to the end of the run), one of them", criteria, StringComparison.Ordinal);
        Assert.Contains($"vericairn goal decide {goal} --step gate --path <path>", criteria, StringComparison.Ordinal);

        WriteOutcome refused = run.Service.GoalDecide(goal, new GoalDecideRequest(op, "gate", ["ship", "drop"], " ", ["work-order:" + lyrics.Id]));
        Assert.False(refused.Ok);
        Assert.Contains("takes one path", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("A decision records its reasons", refused.Problem.Message, StringComparison.Ordinal);
        Assert.Contains($"Evidence work-order:{lyrics.Id} is not a record of this estate of type work-order", refused.Problem.Message, StringComparison.Ordinal);

        WriteOutcome decided = run.Service.GoalDecide(goal, new GoalDecideRequest(op, "gate", ["ship"], "The lyrics are ready.", [lyrics.Id]));
        Assert.True(decided.Ok, decided.Problem?.Message);
        RecordEnvelope result = run.Estate.Load().ById[decided.Written!.Id];
        Assert.Equal(("result", op), (result.Type, result.By));
        Assert.Equal(lyrics.Hash, result.Body.GetProperty("decision").GetProperty("evidence")[0].GetProperty("hash").GetString());
        JsonElement gate = Step(run, goal, "gate");
        Assert.Equal(("done", "taken", "person"), (gate.GetProperty("state").GetString(), gate.GetProperty("decision").GetProperty("state").GetString(), gate.GetProperty("decision").GetProperty("decidedBy").GetString()));

        GoalStepResponse preview = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource) { Check = true });
        Assert.Equal("release", preview.Step);
        Assert.Contains(result.ComputedHash, preview.Exposure!.Value.GetRawText(), StringComparison.Ordinal);

        // goal step takes the path chosen; the path not chosen ends nothing, and a second decision is refused.
        GoalStepResponse next = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
        Assert.True(next.Ok, next.Message);
        Assert.Equal(("ask", "release"), (next.Outcome, next.Step));
        WriteOutcome again = run.Service.GoalDecide(goal, new GoalDecideRequest(op, "gate", ["drop"], "Changed my mind."));
        Assert.Contains("is not waiting on its decider", again.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void AnAgentInTheRoleIsRoutedToDecideAndADecisionTheFlowRequiresOfAPersonNeverIs()
    {
        using (var run = new RunEstate(recordFormat: 3))
        {
            string op = run.Estate.OperatorId;
            string goal = FlowStepRoutingTests.Run(run, Gate(), body => Roles(body, op, run.Estate.BuilderId));
            FlowStepRoutingTests.Done(run, run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)).Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
            JsonElement route = Route(run, goal, "gate");
            Assert.Equal(("agent", run.Estate.BuilderId), (route.GetProperty("state").GetString(), route.GetProperty("principal").GetString()));
        }

        using (var run = new RunEstate(recordFormat: 3))
        {
            string op = run.Estate.OperatorId;
            JsonObject flow = Gate();
            flow["steps"]![1]!["transition"]!["person"] = true;
            string goal = FlowStepRoutingTests.Run(run, flow, body => Roles(body, op, run.Estate.BuilderId, op));
            FlowStepRoutingTests.Done(run, run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)).Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
            JsonElement route = Route(run, goal, "gate");
            Assert.Equal(("person", op), (route.GetProperty("state").GetString(), route.GetProperty("principal").GetString()));
            Assert.Contains(route.GetProperty("candidates").EnumerateArray(), c => c.GetProperty("principal").GetString() == run.Estate.BuilderId && !c.GetProperty("available").GetBoolean()
                && c.GetProperty("reasons").EnumerateArray().Any(r => r.GetString()!.Contains("decision is a person's", StringComparison.Ordinal)));
            WriteOutcome agent = run.Service.GoalDecide(goal, new GoalDecideRequest(run.Estate.BuilderId, "gate", ["ship"], "The agent's choice."));
            Assert.Contains("Step gate's decision is a person's, as the flow requires", agent.Problem!.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UnderARuleThenTheRoleGoalStepRecordsTheRoundsKindAndGoalDecideRecordsItWithTheDecision()
    {
        // Review round 4, finding 1: the round's kind is on record before a principal decides it: goal step records that no rule held,
        // and goal decide, reaching a round whose kind is not on record, stores it first in the same batch as the decision.
        using (var run = new RunEstate(recordFormat: 3))
        {
            string op = run.Estate.OperatorId;
            string goal = FlowStepRoutingTests.Run(run, RuleThenRole(), body => Configured(body, op));
            FlowStepRoutingTests.Done(run, run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)).Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
            GoalStepResponse kind = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
            Assert.True(kind.Ok, kind.Message);
            Assert.Equal(("decided", "gate"), (kind.Outcome, kind.Step));
            Assert.Contains("round is its role's: no rule held", kind.Message, StringComparison.Ordinal);
            Assert.Equal("none", run.Estate.Load().ById[kind.Decision!.Id].Body.GetProperty("facts").GetProperty("rule").GetString());
            GoalStepResponse asked = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
            Assert.Equal(("ask", "gate", "person"), (asked.Outcome, asked.Step, asked.Route));
            WriteOutcome decided = run.Service.GoalDecide(goal, new GoalDecideRequest(op, "gate", ["ship"], "No rule settled it; ship."));
            Assert.True(decided.Ok, decided.Problem?.Message);
            Assert.Equal("done", Step(run, goal, "gate").GetProperty("state").GetString());
            Assert.Equal(0, run.Service.Check().Errors);
        }

        using (var run = new RunEstate(recordFormat: 3))
        {
            string op = run.Estate.OperatorId;
            string goal = FlowStepRoutingTests.Run(run, RuleThenRole(), body => Configured(body, op));
            FlowStepRoutingTests.Done(run, run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)).Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
            RecordEnvelope order = run.Estate.Load().Current("work-order").Single(w => EstateModel.BodyString(w, "key") == "SONG-1");
            RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("assignment", op, JsonSerializer.SerializeToElement(FlowFixture.AssignmentBody("gate", op, repository: run.Resource)), Subject: $"work-order:{order.Id}:{order.ComputedHash}")));
            Assert.DoesNotContain(run.Estate.Load().Current("observation"), o => EstateModel.BodyString(o, "kind") == FlowDecisions.ObservationKind);
            WriteOutcome decided = run.Service.GoalDecide(goal, new GoalDecideRequest(op, "gate", ["ship"], "No rule settled it; ship."));
            Assert.True(decided.Ok, decided.Problem?.Message);
            EstateModel model = run.Estate.Load();
            RecordEnvelope recorded = Assert.Single(model.Current("observation"), o => EstateModel.BodyString(o, "kind") == FlowDecisions.ObservationKind);
            Assert.Equal(("none", op), (recorded.Body.GetProperty("facts").GetProperty("rule").GetString(), recorded.By));
            Assert.Equal(recorded.AtTime, model.ById[decided.Written!.Id].AtTime);
            Assert.Equal("done", Step(run, goal, "gate").GetProperty("state").GetString());
            Assert.Equal(0, run.Service.Check().Errors);
        }
    }

    [Fact]
    public void ALaterChangeOfAStateARuleReadNeverBlocksAnUnrelatedWrite()
    {
        // Review round 4, finding 2: a rule over a derived state is checked when its decision is written; a later change of the state is
        // an ordinary write the boundary accepts, and the decision stays in effect. A new decision whose state does not hold is refused.
        using (var run = new RunEstate(recordFormat: 3))
        {
            string op = run.Estate.OperatorId;
            RecordWritten ship = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", op, Marker("SHIP"))));
            string goal = FlowStepRoutingTests.Run(run, Planned(), body => Configured(body, op, "rule"));
            FlowStepRoutingTests.Done(run, run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)).Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
            GoalStepResponse ruled = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource));
            Assert.Equal(("decided", "gate"), (ruled.Outcome, ruled.Step));
            Assert.Contains("its rule 1: path ship", ruled.Message, StringComparison.Ordinal);

            WriteOutcome started = run.Service.NewRecord(new NewRecordRequest("work-status", op, RunEstate.Json("""{"status":"active","note":"Started."}"""), Subject: "work-order:" + ship.Id));
            Assert.True(started.Ok, started.Problem?.Message);
            JsonElement gate = Step(run, goal, "gate");
            Assert.Equal(("done", "ship"), (gate.GetProperty("state").GetString(), gate.GetProperty("decision").GetProperty("paths")[0].GetString()));
            Assert.Equal(0, run.Service.Check().Errors);
        }

        using (var run = new RunEstate(recordFormat: 3))
        {
            string op = run.Estate.OperatorId;
            RecordWritten ship = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", op, Marker("SHIP"))));
            RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-status", op, RunEstate.Json("""{"status":"active","note":"Started."}"""), Subject: "work-order:" + ship.Id)));
            string goal = FlowStepRoutingTests.Run(run, Planned(), body => Configured(body, op, "rule"));
            FlowStepRoutingTests.Done(run, run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)).Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), null), op);
            EstateModel model = run.Estate.Load();
            FlowPosition.StepInstance pending = FlowPosition.Derive(model, model.ById[goal], DateTimeOffset.UtcNow).Steps.Single(s => s.Step.Key == "gate");
            Assert.Equal("default", pending.Decision!.Rule);
            JsonObject claimed = FlowDecisions.RuleBody(pending with { Decision = pending.Decision with { Paths = ["ship"], Rule = "1" } });
            WriteOutcome refused = run.Service.NewRecord(new NewRecordRequest("observation", op, JsonSerializer.SerializeToElement(claimed), Subject: $"goal:{goal}:{model.ById[goal].ComputedHash}"));
            Assert.False(refused.Ok);
            Assert.Contains(refused.Problem!.Findings, f => f.Code == FlowDecisions.StateCode);
        }
    }

    /// <summary>The gate flow decided by its role, which a venture may give a rule then the role: approved ships, else the role decides.</summary>
    internal static JsonObject RuleThenRole()
    {
        JsonObject flow = Gate();
        JsonObject transition = flow["steps"]![1]!["transition"]!.AsObject();
        transition["configurable"] = new JsonArray("rule", "rule-then-role");
        transition["rules"] = new JsonArray(new JsonObject { ["path"] = "ship", ["when"] = new JsonArray(FlowFixture.Marker("APPROVED")) });
        transition["default"] = "drop";
        return flow;
    }

    /// <summary>The gate flow whose rule ships while the work order SHIP is planned, a derived state.</summary>
    private static JsonObject Planned()
    {
        JsonObject flow = RuleThenRole();
        flow["steps"]![1]!["transition"]!["rules"]![0]!["when"] = new JsonArray(new JsonObject { ["type"] = "work-order", ["fields"] = new JsonObject { ["key"] = "SHIP" }, ["state"] = "planned" });
        return flow;
    }

    /// <summary>The run's roles, the operator writing and approving, and its gate's decider.</summary>
    internal static void Configured(JsonObject body, string op, string decider = "rule-then-role")
    {
        Roles(body, op, op);
        body["plan"]!["flow"]!["options"] = new JsonObject { ["decider.gate"] = decider };
    }

    private static JsonElement Marker(string key) => JsonSerializer.SerializeToElement(new JsonObject
    {
        ["key"] = key, ["kind"] = "ordinary", ["title"] = "Marker " + key, ["intent"] = "Stand in for an act's record.", ["scope"] = new JsonArray("marker"),
        ["exitQuestion"] = "Recorded?", ["inputs"] = new JsonArray(), ["deliverables"] = new JsonArray("marker"),
    });

    /// <summary>The gate flow, its release a work step goal step dispatches once the gate's decision takes its path.</summary>
    private static JsonObject Gate()
    {
        JsonObject flow = FlowFixture.Gate();
        JsonObject release = flow["steps"]![2]!.AsObject();
        release["kind"] = "work";
        release.Remove("done");
        release["outputs"] = new JsonArray(FlowFixture.FileItem("notes"));
        return flow;
    }

    /// <summary>The run's subject is its recording only; the writer and the approvers are the principals given.</summary>
    private static void Roles(JsonObject body, string writer, params string[] approvers)
    {
        body["plan"]!["flow"]!["subject"]!.AsObject().Remove("tracks");
        body["roles"] = new JsonArray(FlowFixture.Role("writer", writer), FlowFixture.Role("approver", approvers));
    }

    private static JsonElement Step(RunEstate run, string goal, string key) =>
        Assert.Single(run.Service.Goal(goal)!.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(), s => s.GetProperty("key").GetString() == key);

    private static JsonElement Route(RunEstate run, string goal, string key) =>
        Assert.Single(run.Service.GoalNext(goal)!.Json.GetProperty("steps").EnumerateArray(), s => s.GetProperty("key").GetString() == key).GetProperty("route");
}
