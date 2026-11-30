// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Standing agents carried one occurrence per goal step (from 0.9.4, GOAL-07; the estate's design/standing-agents.md §§ 5 to 7, 10 and
/// 12): goal due at an explicit time, each occurrence carried once as one assignment naming its key with its run, a key held by one
/// assignment whoever records it and whatever callers race, the period's caps deferring with one ask, three failed runs pausing the agent
/// with an ask, and a lapsed, paused or future-dated agent dispatching nothing. Every harness is the stand-in.
/// </summary>
[Collection("home")]
public partial class StandingAgentRoutingTests
{
    [Theory]
    [InlineData(false, "Research the widget")]
    [InlineData(false, "research")]
    [InlineData(true, "Research the widget")]
    [InlineData(true, "research")]
    public void AStandingAgentWithOnlyProseScopeIsRefused(bool activate, string scope)
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        JsonObject body = StandingBody(run, scope: new JsonArray(scope));
        JsonElement proposal = JsonSerializer.SerializeToElement(body);
        string? legacy = activate ? RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("goal", op, proposal))).Id : null;

        WriteOutcome refused = legacy is null ? run.Service.GoalPropose(new GoalProposeRequest(op, proposal))
            : run.Service.GoalActivate(legacy, new GoalActionRequest(op));

        Assert.False(refused.Ok);
        Assert.Equal("flow.permitted-paths", refused.Problem!.Code);
        Assert.Equal("plan.standing.research", Assert.Single(refused.Problem.Findings).Location);
    }

    [Theory]
    [InlineData(null, null, "research", "path:research")]
    [InlineData("research/notes/**", "research/**", "research", "path:research/notes/**")]
    [InlineData("research", "research/notes/**", "research/**", "path:research/notes/**")]
    [InlineData("research/**", "research", "research/notes/**", "path:research/notes/**")]
    public void AStandingAgentsBriefUsesTheNarrowestTypedPath(string? stepPath, string? goalPath, string orderPath, string expected)
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        JsonObject body = StandingBody(run, scope: new JsonArray("draft", $"path:{orderPath}", "Research the widget"), stepPath: stepPath);
        if (goalPath is not null)
        {
            body["plan"]!["standing"]!["paths"] = new JsonArray(goalPath);
        }

        // A goal recorded by an earlier runtime may already have been proposed before typed permissions were checked.
        string goal = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("goal", op, JsonSerializer.SerializeToElement(body)))).Id;
        RunEstate.Ok(run.Service.GoalActivate(goal, new GoalActionRequest(op)));

        GoalStepResponse response = Step(run, goal, "typed-standing-scope");
        Assert.True(response.Ok, response.Message);
        RecordEnvelope assignment = run.Estate.Load().ById[response.Assignment!.Id];
        Assert.Equal(expected, Assert.Single(assignment.Body.GetProperty("brief").GetProperty("permittedChanges").EnumerateArray()).GetString());
        Assert.Equal("observed-success", run.Settled(response.Run!.Run).Status);
    }

    [Fact]
    public void AnActiveStandingAgentRefusesDispatchAfterTheOrderPathsBecomeDisjoint()
    {
        using var run = new RunEstate(recordFormat: 3);
        string goal = Standing(run);
        string order = run.Estate.Load().ById[goal].Body.GetProperty("plan").GetProperty("workOrders")[0].GetString()!;
        ReviseStandingOrder(run, order, new JsonArray("path:elsewhere/**"));

        GoalStepResponse check = run.Service.GoalStep(goal, new GoalStepRequest(run.Estate.OperatorId, run.Resource) { Check = true });
        Assert.False(check.Ok);
        Assert.Equal("flow.permitted-paths", check.Problem!.Code);

        NextResponse next = run.Service.GoalNext(goal)!;
        JsonElement card = Assert.Single(next.Json.GetProperty("runCards").EnumerateArray());
        Assert.Equal(check.Step, card.GetProperty("step").GetString());
        Assert.Equal(check.Problem.Code, card.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Equal(check.Problem.Message, card.GetProperty("reason").GetString());

        GoalStepResponse refused = Step(run, goal, "standing-disjoint-revision");

        Assert.False(refused.Ok);
        Assert.Equal("flow.permitted-paths", refused.Problem!.Code);
        Assert.Null(refused.Assignment);
        Assert.Null(refused.Ask);
        Assert.Null(refused.Run);
        Assert.DoesNotContain(run.Estate.Load().OfType("assignment"), a => StandingAgents.KeyOf(a) is not null);
        Assert.False(File.Exists(run.Report("standing-disjoint-revision")));
    }

    [Theory]
    [InlineData("path:research/**", "path:research/notes/**")]
    [InlineData("elsewhere", "path:research/notes/**")]
    [InlineData("path:research/notes/drafts/**", "path:research/notes/drafts/**")]
    public void AStandingOrderRevisionCanNarrowOnlyWithTypedPaths(string scope, string expected)
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        JsonObject body = StandingBody(run, scope: new JsonArray("path:research/notes/**"));
        string goal = RunEstate.Ok(run.Service.GoalPropose(new GoalProposeRequest(op, JsonSerializer.SerializeToElement(body)))).Id;
        RunEstate.Ok(run.Service.GoalActivate(goal, new GoalActionRequest(op)));
        ReviseStandingOrder(run, body["plan"]!["workOrders"]![0]!.GetValue<string>(), new JsonArray(scope, "Research the widget"));

        GoalStepResponse step = Step(run, goal, "standing-revised-scope");

        Assert.True(step.Ok, step.Message);
        RecordEnvelope assignment = run.Estate.Load().ById[step.Assignment!.Id];
        Assert.Equal(expected, Assert.Single(assignment.Body.GetProperty("brief").GetProperty("permittedChanges").EnumerateArray()).GetString());
        Assert.Equal("observed-success", run.Settled(step.Run!.Run).Status);
    }

    [Fact]
    public void AStandingOccurrenceRoutedToAPersonCanCarryProseScope()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        const string prose = "Research the widget";
        JsonObject body = StandingBody(run, holder: op, scope: new JsonArray("research", prose));
        string goal = RunEstate.Ok(run.Service.GoalPropose(new GoalProposeRequest(op, JsonSerializer.SerializeToElement(body)))).Id;
        RunEstate.Ok(run.Service.GoalActivate(goal, new GoalActionRequest(op)));

        GoalStepResponse step = Step(run, goal, "standing-person-scope");

        Assert.True(step.Ok, step.Message);
        Assert.Equal(("ask", "person", op), (step.Outcome, step.Route, step.Principal));
        Assert.Null(step.Run);
        RecordEnvelope assignment = run.Estate.Load().ById[step.Assignment!.Id];
        Assert.Equal(prose, Assert.Single(assignment.Body.GetProperty("brief").GetProperty("permittedChanges").EnumerateArray()).GetString());
    }

    [Fact]
    public void DirectRunOfAHeldStandingAssignmentRefusesItsOutdatedPaths()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run);
        GoalStepResponse first = Step(run, goal, "standing-before-narrowing");
        Assert.True(first.Ok, first.Message);
        Assert.Equal("observed-success", run.Settled(first.Run!.Run).Status);
        RecordEnvelope held = run.Estate.Load().ById[first.Assignment!.Id];
        ReviseStandingOrder(run, held.Subject!.Id, new JsonArray("path:research/notes/**"));

        RunResponse direct = run.Service.RunStart(new RunStartRequest(held.Id, "claude-code", run.Estate.BuilderId, op, run.Resource, goal,
            WallMinutes: 10, Settings: Command(run, "standing-after-narrowing")));
        Assert.False(direct.Ok);
        Assert.Contains("flow.permitted-paths", direct.Message, StringComparison.Ordinal);
        Assert.Contains($"vericairn work takeover {held.Id} --by <person>", direct.Message, StringComparison.Ordinal);
    }

    // One assignment per occurrence, and one sponsor ask at the period cap.
    [Trait("Journey", "D07-A")]
    [Trait("Journey", "D07-E")]
    [Fact]
    public void AStandingAgentCarriesEachOccurrenceOnceAsOneAssignmentWithinItsPeriodCaps()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run, period: new JsonObject { ["unit"] = "months", ["runs"] = 1, ["wallMinutes"] = 120 });

        // goal due: the latest daily tick is due, the earlier ones coalesced into it.
        GoalDueResponse due = run.Service.GoalDue(goal)!;
        Assert.Equal(("vericairn.due/1", "active"), (due.Json.GetProperty("format").GetString(), due.Json.GetProperty("state").GetString()));
        JsonElement occurrence = Assert.Single(due.Json.GetProperty("occurrences").EnumerateArray());
        string key = occurrence.GetProperty("key").GetString()!;
        Assert.Equal(("due", "daily"), (occurrence.GetProperty("state").GetString(), occurrence.GetProperty("trigger").GetString()));
        Assert.EndsWith("/interval-2", key, StringComparison.Ordinal);
        Assert.Contains("Occurrences", due.Text, StringComparison.Ordinal);

        // goal step: one assignment naming the occurrence, its brief carrying the flow's never line, its run on the occurrence's branch.
        GoalStepResponse first = Step(run, goal, "first");
        Assert.True(first.Ok, first.Message);
        Assert.Equal(("run", key, "agent", run.Estate.BuilderId), (first.Outcome, first.Step, first.Route, first.Principal));
        RecordEnvelope assignment = run.Estate.Load().ById[first.Assignment!.Id];
        Assert.Equal(key, assignment.Body.GetProperty("occurrence").GetProperty("key").GetString());
        Assert.Equal("daily", assignment.Body.GetProperty("occurrence").GetProperty("trigger").GetString());
        Assert.Contains(assignment.Body.GetProperty("brief").GetProperty("prohibitedEffects").EnumerateArray(), p => p.GetString() == "never publish anything outside the estate");
        Assert.Equal("observed-success", run.Settled(first.Run!.Run).Status);
        Assert.StartsWith("work/res-1-daily-", AgentRuns.Find(run.Estate.Load(), first.Run.Run)!.Target("branch"), StringComparison.Ordinal);

        // Whoever records it, a second assignment of the key is refused, and an assignment of the standing work naming none is too.
        JsonObject duplicate = JsonNode.Parse(assignment.Body.GetRawText())!.AsObject();
        duplicate.Remove("routedWith");
        WriteOutcome twice = run.Service.NewRecord(new NewRecordRequest("assignment", op, JsonSerializer.SerializeToElement(duplicate), $"work-order:{assignment.Subject!.Id}:{assignment.Subject.Hash}"));
        Assert.False(twice.Ok);
        Assert.Contains(twice.Problem!.Findings, f => f.Code == "standing.duplicate");
        duplicate.Remove("occurrence");
        WriteOutcome bare = run.Service.NewRecord(new NewRecordRequest("assignment", op, JsonSerializer.SerializeToElement(duplicate), $"work-order:{assignment.Subject.Id}:{assignment.Subject.Hash}"));
        Assert.Contains(bare.Problem!.Findings, f => f.Code == "assignment.occurrence");

        // Its result settles it: goal step has nothing to carry, and the period's one run is spent.
        FlowStepRoutingTests.Done(run, assignment.Id, ("findings", FlowFixture.Hash('a'), "text/markdown"));
        GoalDueResponse settled = run.Service.GoalDue(goal)!;
        Assert.Equal("settled", Assert.Single(settled.Json.GetProperty("occurrences").EnumerateArray()).GetProperty("state").GetString());
        Assert.Equal(1, settled.Json.GetProperty("period").GetProperty("spent").GetProperty("runs").GetInt32());
        GoalStepResponse nothing = Step(run, goal, "nothing");
        Assert.Equal("none", nothing.Outcome);
        Assert.Contains("no due occurrence", nothing.Message, StringComparison.Ordinal);

        // A request is an occurrence of its own; the period's cap defers it and tells the sponsor once in the period.
        GoalStepResponse requested = Step(run, goal, "request", occurrence: "request");
        Assert.True(requested.Ok, requested.Message);
        Assert.Equal(("ask", "deferred"), (requested.Outcome, requested.Route));
        Assert.Contains("Standing agent Research the widget has reached its caps for the period", requested.Message, StringComparison.Ordinal);
        RecordEnvelope ask = run.Estate.Load().ById[requested.Ask!.Id];
        Assert.StartsWith(StandingAgents.PeriodAsk, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        GoalStepResponse again = Step(run, goal, "request-again", occurrence: "request");
        Assert.Equal("none", again.Outcome);
        Assert.Contains($"ask {ask.Id} already told its sponsor", again.Message, StringComparison.Ordinal);

        // A person takes the occurrence over under its key.
        string person = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("principal", op, RunEstate.Json("""{"kind":"human","name":"Test Researcher","roles":["contributor"]}""")))).Id;
        TakeoverResponse taken = run.Service.WorkTakeover(new TakeoverRequest(assignment.Id, op, person));
        Assert.True(taken.Ok, taken.Message);
        Assert.Equal(key, run.Estate.Load().ById[taken.Assignment!.Id].Body.GetProperty("occurrence").GetProperty("key").GetString());
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void ACommunityResearcherCarriesAndRecordsResultsForTwoMonthlyOccurrences()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string op = run.Estate.OperatorId;
        string researcher = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("principal", op,
            RunEstate.Json("""{"kind":"human","name":"Researcher","roles":["contributor"]}""")))).Id;
        DateTimeOffset anchor = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds());
        string goal = Standing(run, holder: researcher, until: RecordParser.FormatTimestamp(anchor.AddMonths(3)),
            triggers: new JsonArray(StandingFlows.Monthly(firstAt: RecordParser.FormatTimestamp(anchor))));
        var clock = new WorkerClock(anchor);
        run.Service.FlowClock = clock;
        run.Service.AuthoringClock = clock;
        run.Service.PresenceHost = StandInSessions.Host([], clock: clock);

        string first = Carry(0);
        clock.Advance(anchor.AddMonths(1) - clock.GetUtcNow());
        string next = Carry(1);
        Assert.NotEqual(first, next);
        Assert.Equal(2, run.Estate.Load().OfType("assignment").Count(a => StandingAgents.KeyOf(a) is not null));
        Assert.Equal(0, run.Service.Check().Errors);

        string Carry(int interval)
        {
            JsonElement due = Assert.Single(run.Service.GoalDue(goal)!.Json.GetProperty("occurrences").EnumerateArray(),
                row => row.GetProperty("state").GetString() == "due");
            string key = due.GetProperty("key").GetString()!;
            Assert.EndsWith($"/interval-{interval}", key, StringComparison.Ordinal);
            GoalStepResponse step = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)
            {
                Occurrence = key, Now = RecordParser.FormatTimestamp(clock.GetUtcNow()),
            });
            Assert.True(step.Ok, step.Message);
            Assert.Equal(("ask", "person", key, researcher), (step.Outcome, step.Route, step.Step, step.Principal));
            Assert.Equal(key, StandingAgents.KeyOf(run.Estate.Load().ById[step.Assignment!.Id]));

            clock.Advance(TimeSpan.FromSeconds(1));
            RecordWritten attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(step.Assignment.Id, researcher, "The widget inventory", "Read the current evidence.",
                At: RecordParser.FormatTimestamp(clock.GetUtcNow()))));
            JsonObject result = PolicyFixture.ResultBody();
            result["outputs"] = new JsonArray(new JsonObject { ["name"] = "findings", ["hash"] = FlowFixture.Hash('a'), ["mediaType"] = "text/markdown" });
            clock.Advance(TimeSpan.FromSeconds(1));
            RecordWritten written = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("result", researcher, PolicyFixture.Element(result),
                $"attempt:{attempt.Id}:{attempt.Hash}", At: RecordParser.FormatTimestamp(clock.GetUtcNow()))));
            Assert.Equal((key, "settled"), StandingDutyJourneyTests.Occurrence(run, goal, key));

            // D07-A: a second step for the same key is refused because that occurrence's result is waiting for review.
            GoalStepResponse replay = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource)
            {
                Occurrence = key, Now = RecordParser.FormatTimestamp(clock.GetUtcNow()),
            });
            Assert.Equal(("none", key), (replay.Outcome, replay.Step));
            Assert.Contains($"it is settled, its result {written.Id} ", replay.Message, StringComparison.Ordinal);
            Assert.Null(replay.Assignment);
            return key;
        }
    }

    [Fact]
    public void CallersRacingForOneOccurrenceRecordOneAssignmentOfItsKey()
    {
        using var run = new RunEstate(recordFormat: 3);
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 3, ["concurrency"] = 2 });
        string key = Assert.Single(run.Service.GoalDue(goal)!.Json.GetProperty("occurrences").EnumerateArray()).GetProperty("key").GetString()!;
        using var start = new Barrier(2);
        GoalStepResponse[] responses = new GoalStepResponse[2];
        Thread[] callers = [.. Enumerable.Range(0, 2).Select(i => new Thread(() =>
        {
            start.SignalAndWait(TestContext.Current.CancellationToken);
            responses[i] = Step(run, goal, "race-" + i, occurrence: key, branch: "work/race-" + i);
        }))];
        foreach (Thread caller in callers) caller.Start();
        foreach (Thread caller in callers) Assert.True(caller.Join(TestTiming.HangTimeoutMilliseconds), "A caller did not return.");

        // Exactly one assignment names the key, and exactly one caller started a run; the other was refused or found it held.
        EstateModel model = run.Estate.Load();
        RecordEnvelope held = Assert.Single(model.OfType("assignment"), a => StandingAgents.KeyOf(a) == key);
        Assert.Single(responses, r => r.Outcome == "run");
        GoalStepResponse other = Assert.Single(responses, r => r.Outcome != "run");
        Assert.True(other.Problem?.Findings.Any(f => f.Code == "standing.duplicate") == true || other.Message.Contains("Nothing to dispatch", StringComparison.Ordinal)
            || other.Message.Contains("standing.duplicate", StringComparison.Ordinal) || other.Message.Contains("is held by assignment", StringComparison.Ordinal), other.Message);
        foreach (GoalStepResponse started in responses.Where(r => r.Outcome == "run"))
        {
            run.Settled(started.Run!.Run!);
        }

        Assert.Equal(held.Id, Assert.Single(AgentRuns.All(model), r => r.Goal is not null && model.Chain(model.Latest(model.ById[goal])).Contains(r.Goal)).Assignment);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    [Trait("Journey", "D07-E")]
    public void AnEventBurstWaitsForConcurrencyAndDefersAtTheOpenOutputCap()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string op = run.Estate.OperatorId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 3, ["concurrency"] = 1 },
            triggers: new JsonArray(new JsonObject
            {
                ["key"] = "bugs", ["kind"] = "event", ["recordType"] = "work-order", ["fields"] = new JsonObject { ["title"] = "Open bug" },
            }), outputs: new JsonObject { ["open"] = 1 });
        EstateModel model = run.Estate.Load();
        RecordEnvelope activated = Assert.Single(GoalRules.Statuses(model, model.ById[goal]));
        // Event records must postdate activation at record timestamp precision.
        var clock = new FixedClock(activated.AtTime.AddSeconds(1));
        run.Service.FlowClock = clock;
        run.Service.PresenceHost = StandInSessions.Host([], clock: clock);
        run.Service.WorkerOptions = run.Service.WorkerOptions with { Clock = clock };
        string eventAt = RecordParser.FormatTimestamp(clock.GetUtcNow());
        for (int i = 1; i <= 3; i++)
        {
            RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", op, RunEstate.Json($$"""
                {"key":"BUG-{{i}}","kind":"ordinary","title":"Open bug","intent":"Inspect the reported bug.",
                 "scope":["Inspect the widget"],"exitQuestion":"Was the bug inspected?","inputs":[],"deliverables":["Findings"]}
                """), At: eventAt)));
        }

        JsonElement[] due = [.. run.Service.GoalDue(goal)!.Json.GetProperty("occurrences").EnumerateArray()];
        Assert.Equal(3, due.Length);
        Assert.All(due, occurrence => Assert.Equal("due", occurrence.GetProperty("state").GetString()));
        string firstKey = due[0].GetProperty("key").GetString()!;
        string[] heldKeys = [.. due.Skip(1).Select(occurrence => occurrence.GetProperty("key").GetString()!)];
        // The operator's unattended key must be off the worker before admitting the stand-in.
        GoalStepResponse first = RunEstate.WithFixtureKeysOffWorker(
            () => Step(run, goal, "hold-first-event", firstKey, "ack-stop"), run.OperatorDevice);
        Assert.True(first.Ok, first.Message);
        Assert.Equal("run", first.Outcome);
        string running = first.Run!.Run;
        run.WaitUntil(() => run.Row(running).Observed && File.Exists(run.Report("hold-first-event")));
        AssertHeld("its concurrency of 1");

        // The event clock can be ahead of wall time. Date the fixture ask on the run's record clock.
        RecordEnvelope dispatched = AgentRuns.Find(run.Estate.Load(), running)!.Latest;
        string ask = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("ask", run.Estate.BuilderId, JsonSerializer.SerializeToElement(new
        {
            to = op, goal, state = "open",
            question = "Which bug should be investigated first?", recommendation = "Start with the first report.",
            consequence = "The remaining reports wait.",
            raisedBy = new { goal, occurrence = firstKey, assignment = first.Assignment!.Id, run = running },
        }), At: dispatched.At))).Id;
        Assert.True(run.Service.RunStop(running, new RunStopRequest(op, "Stop the first stand-in.", 5)).Ok);
        run.Settled(running);
        AssertHeld("1 of its outputs are open, its cap of 1");
        Assert.Contains(run.Estate.Load().OfType("ask"), record => record.Id == ask && EstateModel.BodyString(record, "state") == "open");
        Assert.Equal(0, run.Service.Check().Errors);

        void AssertHeld(string reason)
        {
            foreach (string key in heldKeys)
            {
                Assert.Equal((key, "deferred"), StandingDutyJourneyTests.Occurrence(run, goal, key));
                GoalStepResponse held = Step(run, goal, "held", key);
                Assert.Equal("none", held.Outcome);
                Assert.Contains(reason, held.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(run.Estate.Load().OfType("assignment"), assignment => StandingAgents.KeyOf(assignment) == key);
            }
        }
    }

    [Fact]
    [Trait("Journey", "D07-E")]
    public void ResumingCoalescesScheduleTicksAndKeepsEveryMonthlyDutyOwed()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string op = run.Estate.OperatorId;
        RecordEnvelope policy = StandingDutyJourneyTests.DeclareDuty(run);
        DateTimeOffset first = policy.AtTime;
        string goal = Standing(run, until: RecordParser.FormatTimestamp(first.AddMonths(12)),
            triggers: new JsonArray(StandingFlows.Monthly(firstAt: RecordParser.FormatTimestamp(first)), StandingDutyJourneyTests.DutyTrigger(policy)));
        RunEstate.Ok(run.Service.GoalPause(goal, new GoalActionRequest(op)));
        run.Service.FlowClock = new WorkerClock(first.AddMonths(2).AddDays(4));
        GoalDueResponse paused = run.Service.GoalDue(goal)!;
        Assert.Equal("paused", paused.Json.GetProperty("state").GetString());
        Assert.Null(Step(run, goal, "while-paused").Assignment);
        RunEstate.Ok(run.Service.GoalResume(goal, new GoalActionRequest(op)));

        GoalDueResponse resumed = run.Service.GoalDue(goal)!;
        Assert.Equal("active", resumed.Json.GetProperty("state").GetString());
        JsonElement[] occurrences = [.. resumed.Json.GetProperty("occurrences").EnumerateArray()];
        Assert.All(occurrences, occurrence => Assert.Equal("due", occurrence.GetProperty("state").GetString()));
        JsonElement tick = Assert.Single(occurrences, occurrence => occurrence.GetProperty("trigger").GetString() == "monthly");
        Assert.EndsWith("/interval-2", tick.GetProperty("key").GetString(), StringComparison.Ordinal);
        string[] debts = [.. occurrences.Where(occurrence => occurrence.GetProperty("trigger").GetString() == "maintenance")
            .Select(occurrence => occurrence.GetProperty("key").GetString()!).Order(StringComparer.Ordinal)];
        Assert.Equal(Enumerable.Range(0, 3).Select(number =>
            $"duty/{policy.Id}:{run.Estate.Estate.Id}:{{\"kind\":\"interval\",\"number\":{number}}}"), debts);
        Assert.DoesNotContain(run.Estate.Load().OfType("assignment"), assignment => StandingAgents.KeyOf(assignment) is not null);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    // Three failures pause dispatch and ask the sponsor.
    [Trait("Journey", "D07-E")]
    [Fact]
    public void ThreeFailedRunsInARowPauseTheAgentWithAnAskAndTheSponsorsAnswerLetsItGoOn()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse failing = Step(run, goal, "fail-" + i, scenario: "claude-fails");
            Assert.True(failing.Ok, failing.Message);
            Assert.Equal("known-failure", run.Settled(failing.Run!.Run).Status);
        }

        GoalDueResponse held = run.Service.GoalDue(goal)!;
        Assert.Equal("held", held.Json.GetProperty("state").GetString());
        Assert.Equal(3, held.Json.GetProperty("failures").GetProperty("consecutive").GetInt32());

        // goal step asks the sponsor, once, and dispatches nothing while the ask waits; the run's own intent is refused too.
        GoalStepResponse asking = Step(run, goal, "ask");
        Assert.True(asking.Outcome == "ask", asking.Message);
        Assert.Equal(("ask", "attention"), (asking.Outcome, asking.Route));
        GoalStepResponse waiting = Step(run, goal, "wait");
        Assert.Equal("none", waiting.Outcome);
        Assert.Contains("paused by its failures", waiting.Message, StringComparison.Ordinal);

        // The agent that carried the failed runs records a decision answering the pause's ask in the sponsor's name: refused, and the pause holds.
        JsonObject answer = new()
        {
            ["title"] = "Go on", ["statement"] = "Let the researcher go on.", ["summary"] = "The failures were the stand-in's.", ["synthesis"] = "The operator answers the pause.",
            ["effects"] = new JsonArray("the agent goes on"), ["affects"] = new JsonArray(), ["decidedBy"] = op, ["decidedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            ["stake"] = "low", ["notAuthorized"] = new JsonArray("spending"), ["answers"] = new JsonArray(asking.Ask!.Id),
        };
        WriteOutcome own = run.Service.NewRecord(new NewRecordRequest("decision", run.Estate.BuilderId, JsonSerializer.SerializeToElement(answer)));
        Assert.False(own.Ok);
        Assert.Contains(own.Problem!.Findings, f => f.Code == "standing.own-output" && f.Severity == "error");
        Assert.Equal(("held", 3), (run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString(), run.Service.GoalDue(goal)!.Json.GetProperty("failures").GetProperty("consecutive").GetInt32()));

        // The sponsor's answer lets it go on.
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("decision", op, JsonSerializer.SerializeToElement(answer))));
        Assert.Equal("active", run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString());
        GoalStepResponse resumed = Step(run, goal, "resumed");
        Assert.Equal("run", resumed.Outcome);
        run.Settled(resumed.Run!.Run);
    }

    [Fact]
    public void TheCarriersOwnCompletedResultAfterThreeFailedRunsLeavesThePauseHeldUntilTheSponsorAnswers()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string builder = run.Estate.BuilderId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? assignment = null;
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse failing = Step(run, goal, "fail-" + i, scenario: "claude-fails");
            Assert.True(failing.Ok, failing.Message);
            Assert.Equal("known-failure", run.Settled(failing.Run!.Run).Status);
            assignment ??= failing.Assignment!.Id;
        }

        (string, int) Due() => (run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString()!, run.Service.GoalDue(goal)!.Json.GetProperty("failures").GetProperty("consecutive").GetInt32());
        Assert.Equal(("held", 3), Due());
        JsonElement Completed() => JsonSerializer.SerializeToElement(new JsonObject
        {
            ["outcome"] = "completed", ["summary"] = "Researched after all.", ["outputs"] = new JsonArray(), ["evidence"] = new JsonArray(), ["checks"] = new JsonArray(),
            ["limitations"] = new JsonArray(), ["unresolvedEffects"] = new JsonArray(), ["nextStep"] = "Review the findings.",
        });

        // The builder, which carried the failed runs, records its own attempt and a completed result through the service: both are written,
        // as the claim another principal reviews that they are, and the pause holds with its three failures.
        string attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(assignment!, builder, "research repository, a work branch", "Research again."))).Id;
        RunEstate.Ok(run.Service.Result(new ResultRequest(attempt, builder, Completed())));
        Assert.Equal(("held", 3), Due());

        // So do an attempt and a result it records through records new.
        RecordEnvelope carried = run.Estate.Load().ById[assignment!];
        RecordWritten again = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("attempt", builder, RunEstate.Json($$"""{"startedAt":"{{RecordParser.FormatTimestamp(DateTimeOffset.UtcNow)}}","workspace":"research repository, a work branch","note":"Research once more."}"""),
            Subject: $"assignment:{carried.Id}:{carried.ComputedHash}")));
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("result", builder, Completed(), Subject: $"attempt:{again.Id}:{again.Hash}")));
        Assert.Equal(("held", 3), Due());

        // goal step asks the sponsor and dispatches nothing; the sponsor's answer ends the pause.
        GoalStepResponse asking = Step(run, goal, "ask");
        Assert.True(asking.Outcome == "ask", asking.Message);
        JsonObject answer = new()
        {
            ["title"] = "Go on", ["statement"] = "Let the researcher go on.", ["summary"] = "The failures were the stand-in's.", ["synthesis"] = "The operator answers the pause.",
            ["effects"] = new JsonArray("the agent goes on"), ["affects"] = new JsonArray(), ["decidedBy"] = op, ["decidedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            ["stake"] = "low", ["notAuthorized"] = new JsonArray("spending"), ["answers"] = new JsonArray(asking.Ask!.Id),
        };
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("decision", op, JsonSerializer.SerializeToElement(answer))));
        Assert.Equal(("active", 0), Due());
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void ACleanExitWithNoResultEndsNoFailuresAndARunWhoseResultTheWorkerSawEndsThem()
    {
        using var run = new RunEstate(recordFormat: 3);
        string builder = run.Estate.BuilderId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 12 });
        (string, int) Due() => (run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString()!, run.Service.GoalDue(goal)!.Json.GetProperty("failures").GetProperty("consecutive").GetInt32());
        string? Seen(string id) => TJson.Text(TJson.Object(AgentRuns.Find(run.Estate.Load(), id)!.Latest.Body, "observed"), "reference");

        // Two runs fail; then the builder's harness exits cleanly having recorded no result. The worker names no result in its settlement,
        // and the run ends neither failure.
        for (int i = 0; i < 2; i++)
        {
            GoalStepResponse failing = Step(run, goal, "fail-" + i, scenario: "claude-fails");
            Assert.True(failing.Ok, failing.Message);
            Assert.Equal("known-failure", run.Settled(failing.Run!.Run).Status);
        }

        GoalStepResponse clean = Step(run, goal, "clean");
        Assert.True(clean.Ok, clean.Message);
        Assert.Equal("observed-success", run.Settled(clean.Run!.Run).Status);
        Assert.Null(Seen(clean.Run.Run));
        Assert.Equal(("active", 2), Due());

        // In the next run the builder records its attempt and a completed result while the run is in flight; the worker sees that result at
        // the run's exit and names it in its settlement, and the run ends the failures before it.
        GoalStepResponse working = Step(run, goal, "working", scenario: "silent-recovery");
        Assert.True(working.Run is not null, working.Message);
        run.WaitUntil(() => run.Row(working.Run!.Run).Status == "dispatched", "the run to be dispatched");
        string carried = AgentRuns.Find(run.Estate.Load(), working.Run!.Run)!.Assignment!;
        string attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(carried, builder, "research repository, a work branch", "Research."))).Id;
        string result = RunEstate.Ok(run.Service.Result(new ResultRequest(attempt, builder, JsonSerializer.SerializeToElement(new JsonObject
        {
            ["outcome"] = "completed", ["summary"] = "Researched.", ["outputs"] = new JsonArray(), ["evidence"] = new JsonArray(), ["checks"] = new JsonArray(),
            ["limitations"] = new JsonArray(), ["unresolvedEffects"] = new JsonArray(), ["nextStep"] = "Review the findings.",
        })))).Id;
        File.WriteAllText(run.Report("working") + ".recover", "release");
        File.WriteAllText(run.Report("working") + ".finish", "release");
        Assert.Equal("observed-success", run.Settled(working.Run!.Run).Status);
        Assert.Equal(result, Seen(working.Run.Run));
        Assert.Equal(("active", 0), Due());
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void TheCarriersRevisionOfItsFailedRunsSettlementLeavesThePauseHeldAndNothingRouted()
    {
        using var run = new RunEstate(recordFormat: 3);
        string builder = run.Estate.BuilderId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? third = null;
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse failing = Step(run, goal, "fail-" + i, scenario: "claude-fails");
            Assert.True(failing.Ok, failing.Message);
            Assert.Equal("known-failure", run.Settled(failing.Run!.Run).Status);
            third = failing.Run.Run;
        }

        (string, int) Due() => (run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString()!, run.Service.GoalDue(goal)!.Json.GetProperty("failures").GetProperty("consecutive").GetInt32());
        Assert.Equal(("held", 3), Due());
        RecordEnvelope settled = AgentRuns.Find(run.Estate.Load(), third!)!.Latest;

        // Through the service, the builder, which carried the failed runs, revises the third run's settlement: refused.
        JsonObject canceled = JsonNode.Parse(settled.Body.GetRawText())!.AsObject();
        canceled["status"] = "canceled";
        WriteOutcome refused = run.Service.NewRecord(new NewRecordRequest("operation", builder, JsonSerializer.SerializeToElement(canceled), Supersedes: settled.Id));
        Assert.False(refused.Ok);
        Assert.Equal(("held", 3), Due());

        // Written by hand, its revisions to canceled, to uncertain and to an observed success take back no failure: goal due reads the agent
        // held with three failures after each, and goal step starts no run.
        string latest = settled.Id;
        run.Estate.SetClock(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds()));
        foreach (string status in new[] { "canceled", "uncertain", "observed-success" })
        {
            JsonObject revised = JsonNode.Parse(settled.Body.GetRawText())!.AsObject();
            revised["status"] = status;
            latest = run.Estate.Add("operation", builder, revised.ToJsonString(), supersedes: latest).Id;
            Assert.Equal(("held", 3), Due());
            GoalStepResponse step = Step(run, goal, "after-" + status);
            Assert.Null(step.Run);
        }
    }

    [Fact]
    public void ACarriersDivergentRevisionOfItsFailedRunLeavesThePauseHeldAndNothingRouted()
    {
        using var run = new RunEstate(recordFormat: 3);
        string builder = run.Estate.BuilderId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? third = null;
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse failing = Step(run, goal, "fail-" + i, scenario: "claude-fails");
            Assert.True(failing.Ok, failing.Message);
            Assert.Equal("known-failure", run.Settled(failing.Run!.Run).Status);
            third = failing.Run.Run;
        }

        (string, int) Due() => (run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString()!, run.Service.GoalDue(goal)!.Json.GetProperty("failures").GetProperty("consecutive").GetInt32());
        Assert.Equal(("held", 3), Due());
        AgentRuns.Run failed = AgentRuns.Find(run.Estate.Load(), third!)!;
        RecordEnvelope intent = failed.Intent;
        RecordEnvelope settled = failed.Revisions.First(r => EstateModel.BodyString(r, "status") == "known-failure");
        RecordEnvelope dispatched = run.Estate.Load().ById[settled.Supersedes!];
        var signer = new Vericairn.Records.Signing.StoreSigner(new Vericairn.Records.Signing.FileKeyStore(Vericairn.Records.Signing.VericairnHome.Path()), run.BuilderDevice);
        RecordEnvelope Fork(RecordEnvelope superseded, RecordEnvelope successor, string status)
        {
            JsonObject body = JsonNode.Parse(successor.Body.GetRawText())!.AsObject();
            body["status"] = status;
            run.Estate.SetClock(superseded.AtTime.AddSeconds(-1));
            return run.Estate.Add("operation", builder, body.ToJsonString(), supersedes: superseded.Id, id: StandingAgentTests.Below(successor.Id), signer: signer);
        }

        // Written by hand, the builder's record superseding the third run's intent beside its dispatched revision, sorting before it; then one
        // superseding the dispatched revision beside the settlement as a success; then its own reconciliation keeping that one: after each,
        // goal due reads the agent held with three failures and goal step starts no run.
        Fork(intent, dispatched, "canceled");
        Assert.Equal(("held", 3), Due());
        Assert.Null(Step(run, goal, "after-intent-fork").Run);
        RecordEnvelope kept = Fork(dispatched, settled, "observed-success");
        Assert.NotEqual(settled.Id, run.Estate.Load().SupersededBy[dispatched.Id]);
        Assert.Equal(("held", 3), Due());
        Assert.Null(Step(run, goal, "after-settlement-fork").Run);
        run.Estate.SetClock(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds()));
        run.Estate.Add("reconciliation", builder, new JsonObject { ["kept"] = kept.Id, ["withdrawn"] = new JsonArray(settled.Id), ["note"] = "Keep the builder's revision." }.ToJsonString(), dispatched.Reference, signer: signer);
        Assert.Equal(kept.Id, run.Estate.Load().SupersededBy[dispatched.Id]);
        Assert.Equal(("held", 3), Due());
        Assert.Null(Step(run, goal, "after-reconciliation").Run);
    }

    [Fact]
    public void ARecordReusingAnIdentifierOfAFailedRunLeavesThePauseHeldAndNothingRouted()
    {
        // From 0.9.4 (FIX-156), through the worker: after three failed runs, the builder writes by hand a record carrying the identifier of the
        // third run's settlement, as an observed success, dated in the month before so that its path sorts first, or in the month after; then
        // one carrying its intent's identifier naming no goal. After each, goal due reads the agent held with three failures, and goal step
        // starts no run; removing the copy reads the run again.
        using var run = new RunEstate(recordFormat: 3);
        string builder = run.Estate.BuilderId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? third = null;
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse failing = Step(run, goal, "fail-" + i, scenario: "claude-fails");
            Assert.True(failing.Ok, failing.Message);
            Assert.Equal("known-failure", run.Settled(failing.Run!.Run).Status);
            third = failing.Run.Run;
        }

        JsonElement Due() => run.Service.GoalDue(goal)!.Json;
        (string, int) Pause() => (Due().GetProperty("state").GetString()!, Due().GetProperty("failures").GetProperty("consecutive").GetInt32());
        Assert.Equal(("held", 3), Pause());
        AgentRuns.Run failed = AgentRuns.Find(run.Estate.Load(), third!)!;
        RecordEnvelope intent = failed.Intent;
        RecordEnvelope settled = failed.Revisions.First(r => EstateModel.BodyString(r, "status") == "known-failure");
        var signer = new Vericairn.Records.Signing.StoreSigner(new Vericairn.Records.Signing.FileKeyStore(Vericairn.Records.Signing.VericairnHome.Path()), run.BuilderDevice);
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        RecordEnvelope Reusing(RecordEnvelope original, JsonObject body, DateTimeOffset at)
        {
            run.Estate.SetClock(at);
            RecordEnvelope copy = run.Estate.Add("operation", builder, body.ToJsonString(), original.Subject, original.Supersedes, id: original.Id, signer: signer);
            Assert.NotEqual(original.ExpectedPath, copy.ExpectedPath);
            return copy;
        }

        void Remove(RecordEnvelope copy) => File.Delete(Path.Combine(run.Estate.Root, copy.ExpectedPath.Replace('/', Path.DirectorySeparatorChar)));
        foreach (int months in new[] { -1, 1 })
        {
            JsonObject success = JsonNode.Parse(settled.Body.GetRawText())!.AsObject();
            success["status"] = "observed-success";
            RecordEnvelope copy = Reusing(settled, success, now.AddMonths(months));
            Assert.Equal(("held", 3), Pause());
            Assert.Contains("record.duplicate-id", Due().GetProperty("reason").GetString(), StringComparison.Ordinal);
            Assert.Null(Step(run, goal, "after-settlement-" + months).Run);
            Remove(copy);
            Assert.Equal(("held", 3), Pause());
        }

        JsonObject elsewhere = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        elsewhere["target"]!.AsObject().Remove("goal");
        elsewhere["status"] = "canceled";
        Reusing(intent, elsewhere, now.AddMonths(-1));
        Assert.Equal(("held", 3), Pause());
        Assert.Null(Step(run, goal, "after-intent").Run);
    }

    /// <summary>
    /// Leaves a record of a runtime's estate unread, written by hand by the builder (FIX-156's review): a copy of its identifier dated in the
    /// month before or the month after the record's own, a decision carrying it, or two new files sharing a fresh identifier that both
    /// supersede it. Returns the files written, for removal.
    /// </summary>
    internal static IReadOnlyList<RecordEnvelope> LeaveUnread(RunEstate run, RecordEnvelope original, string shape)
    {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        string body = original.Body.GetRawText();
        string builder = run.Estate.BuilderId;
        switch (shape)
        {
            case "earlier":
            case "later":
                run.Estate.SetClock(original.AtTime.AddMonths(shape == "earlier" ? -1 : 1));
                return [run.Estate.Add(original.Type, builder, body, original.Subject, original.Supersedes, id: original.Id)];
            case "other-type":
                run.Estate.SetClock(now);
                var decision = new JsonObject
                {
                    ["title"] = "A decision", ["statement"] = "Nothing.", ["summary"] = "Nothing.", ["synthesis"] = "Nothing.", ["effects"] = new JsonArray("nothing"), ["affects"] = new JsonArray(),
                    ["decidedBy"] = run.Estate.OperatorId, ["decidedAt"] = RecordParser.FormatTimestamp(now), ["stake"] = "low", ["notAuthorized"] = new JsonArray("spending"),
                };
                return [run.Estate.Add("decision", builder, decision.ToJsonString(), id: original.Id)];
            default:
                string fresh = Vericairn.Records.Identity.Ulid.NewUlid(now).Value;
                run.Estate.SetClock(now);
                RecordEnvelope first = run.Estate.Add(original.Type, builder, body, original.Subject, original.Id, id: fresh);
                run.Estate.SetClock(now.AddMonths(1));
                return [first, run.Estate.Add(original.Type, builder, body, original.Subject, original.Id, id: fresh)];
        }
    }

    /// <summary>The builder's device and its admission in a runtime's estate.</summary>
    internal static RecordEnvelope BuilderRecord(RunEstate run, string target)
    {
        EstateModel model = run.Estate.Load();
        return target == "device" ? model.ById[run.BuilderDevice] : Assert.Single(model.OfType("admission"), a => a.Subject?.Id == run.BuilderDevice);
    }

    /// <summary>Adopts history checkpoints by the operator, anchoring exactly the plan its check read.</summary>
    internal static void Adopt(RunEstate run)
    {
        string plan = run.Service.HistoryCheckpoint(new HistoryCheckpointRequest(null, Adopt: true, Check: true)).Checkpoint!.PlanHash!;
        (HistoryCheckpointResponse? adopted, Problem? refused) = run.Service.HistoryCheckpoint(new HistoryCheckpointRequest(run.Estate.OperatorId, Adopt: true, ExpectPlan: plan));
        Assert.True(adopted?.Written is not null, refused?.Message);
    }

    /// <summary>The sponsor's answer to an ask, decided at the time given.</summary>
    internal static JsonObject AnswerBody(RunEstate run, string ask, DateTimeOffset decidedAt) => new()
    {
        ["title"] = "Go on", ["statement"] = "Let the researcher go on.", ["summary"] = "The failures were the stand-in's.", ["synthesis"] = "The operator answers the pause.",
        ["effects"] = new JsonArray("the agent goes on"), ["affects"] = new JsonArray(), ["decidedBy"] = run.Estate.OperatorId, ["decidedAt"] = RecordParser.FormatTimestamp(decidedAt),
        ["stake"] = "low", ["notAuthorized"] = new JsonArray("spending"), ["answers"] = new JsonArray(ask),
    };

    /// <summary>
    /// Three runs of the standing agent exit cleanly after the builder recorded a blocked result in each, and goal step asks the sponsor about
    /// the failures; returns the goal and the ask. Each launch takes place with the operator's unattended fixture key off the worker.
    /// </summary>
    internal static (string Goal, string Ask) PausedByThreeFailures(RunEstate run)
    {
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? assignment = null;
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse step = RunEstate.WithFixtureKeysOffWorker(() => Step(run, goal, "blocked-" + i), run.OperatorDevice);
            Assert.True(step.Run is not null, step.Message);
            Assert.Equal("observed-success", run.Settled(step.Run!.Run).Status);
            assignment ??= step.Assignment!.Id;
            Blocked(run, assignment);
        }

        GoalStepResponse asking = Step(run, goal, "ask");
        Assert.True(asking.Outcome == "ask", asking.Message);
        return (goal, asking.Ask!.Id);
    }

    [Fact]
    public void LeavingADevicesClosingUnreadLeavesThePauseHeldAndNothingRouted()
    {
        // FIX-159, the Reviewer's second probe of FIX-156, through the worker: three runs fail and goal step asks the sponsor. The operator's second
        // device is admitted, history is adopted and the device is revoked, which writes its closing first. A decision answering the pause's ask,
        // signed with that device and dated before the closing but written after it, counts for nothing while the closing is read. Leaving the
        // closing unread, by any of the four shapes, made it count before 0.9.4's fix, ending the pause. Now goal due reads the agent held with three
        // failures, goal step starts no run and names the duplicate, and removing the files reads the estate as before.
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string op = run.Estate.OperatorId;
        (string goal, string ask) = PausedByThreeFailures(run);
        string second = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(op, "Operator's second laptop", "file"))).Id;
        RecordWritten admitted = RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(second, op, "A second laptop.")));
        Assert.True(run.Estate.Load().ById.ContainsKey(admitted.Id), admitted.Path);
        RecordEnvelope admission = run.Estate.Load().ById[admitted.Id];
        // The answer is dated a second after the admission, so its device stands at its time: the clock passes that second before the closing.
        DateTimeOffset answeredAt = admission.AtTime.AddSeconds(1);
        Assert.True(SpinWait.SpinUntil(() => DateTimeOffset.UtcNow > answeredAt.AddSeconds(1), TestTiming.HangTimeout), "the clock passes the answer's time");
        Adopt(run);
        WriteOutcome revoked = run.Service.DeviceRevoke(new RevokeRequest(second, op, "The second laptop was lost."));
        Assert.True(revoked.Ok, revoked.Problem?.Message);
        RecordEnvelope closing = run.Estate.Load().ById[revoked.Checkpoint!.Written!.Id];
        Assert.True(answeredAt < closing.AtTime, $"{answeredAt} precedes the closing at {closing.At}");
        run.Estate.SetClock(answeredAt.AddSeconds(-1));
        var key = new Vericairn.Records.Signing.StoreSigner(new Vericairn.Records.Signing.FileKeyStore(Vericairn.Records.Signing.VericairnHome.Path()), second);
        RecordEnvelope answer = run.Estate.Add("decision", op, AnswerBody(run, ask, answeredAt).ToJsonString(), signer: key);
        Assert.Equal(answeredAt, answer.AtTime);

        JsonElement Due() => run.Service.GoalDue(goal)!.Json;
        (string, int) Pause() => (Due().GetProperty("state").GetString()!, Due().GetProperty("failures").GetProperty("consecutive").GetInt32());
        EstateModel before = run.Estate.Load();
        Assert.False(before.Counts(before.ById[answer.Id]));
        Assert.Contains(before.Findings, f => f.Code == "history.after-closing");
        Assert.Equal(("held", 3), Pause());
        foreach (string shape in new[] { "earlier", "later", "other-type", "fresh-pair" })
        {
            IReadOnlyList<RecordEnvelope> written = LeaveUnread(run, closing, shape);
            EstateModel model = run.Estate.Load();
            Assert.True(model.IsUnreadable(closing.Id), shape);
            Assert.False(model.Counts(model.ById[answer.Id]), $"{shape}: the answer counts");
            Assert.True(("held", 3) == Pause(), $"{shape}: {Pause()}");
            Assert.Contains("record.duplicate-id", Due().GetProperty("reason").GetString(), StringComparison.Ordinal);
            GoalStepResponse step = Step(run, goal, "after-closing-" + shape);
            Assert.Null(step.Run);
            Assert.Contains(step.Problem!.Findings, f => f.Code == "record.duplicate-id");
            foreach (RecordEnvelope file in written)
            {
                File.Delete(Path.Combine(run.Estate.Root, file.ExpectedPath.Replace('/', Path.DirectorySeparatorChar)));
            }

            Assert.Equal(("held", 3), Pause());
        }
    }

    [Fact]
    public void LeavingTheChartersRequirementUnreadLeavesThePauseHeldAndNothingRouted()
    {
        // FIX-159, the Reviewer's first probe of FIX-156, through the worker: three runs fail and goal step asks the sponsor; history is adopted and the
        // charter requires signatures. An unsigned decision in the operator's name answering the pause's ask counts for nothing. Leaving the charter
        // or its required revision unread, by any of the four shapes, made it count before 0.9.4's fix, ending the pause. Now the answer still counts
        // for nothing: goal due reads the agent held with three failures (the operator's signed records, which rest on the charter's operator, are
        // read against it), goal step starts no run, and removing the files reads the estate as before. Leaving the goal itself unread, goal due says
        // its state and counts are not established rather than reporting no such goal.
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string op = run.Estate.OperatorId;
        (string goal, string ask) = PausedByThreeFailures(run);
        Adopt(run);
        string charter = run.Estate.Estate.Id;
        string revision = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("estate", op, RunEstate.Json($$$"""{"name":"Test Estate","slug":"test-estate","purpose":"Exercise the record format.","operator":"{{{op}}}","recordFormat":3,"policies":{"signatures":"required","releaseAcceptance":["operator"]}}"""), Supersedes: charter))).Id;
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        run.Estate.SetClock(now);
        RecordEnvelope answer = run.Estate.Add("decision", op, AnswerBody(run, ask, now).ToJsonString());

        JsonElement Due() => run.Service.GoalDue(goal)!.Json;
        (string, int) Pause() => (Due().GetProperty("state").GetString()!, Due().GetProperty("failures").GetProperty("consecutive").GetInt32());
        EstateModel before = run.Estate.Load();
        Assert.False(before.Counts(before.ById[answer.Id]));
        Assert.Equal(("held", 3), Pause());
        foreach (string target in new[] { "charter", "revision" })
        {
            foreach (string shape in new[] { "earlier", "later", "other-type", "fresh-pair" })
            {
                IReadOnlyList<RecordEnvelope> written = LeaveUnread(run, run.Estate.Load().ById[target == "charter" ? charter : revision], shape);
                EstateModel model = run.Estate.Load();
                Assert.True(model.IsUnreadable(charter) && model.IsUnreadable(revision), $"{target}, {shape}");
                Assert.False(model.Counts(model.ById[answer.Id]), $"{target}, {shape}: the unsigned answer counts");
                Assert.True(("held", 3) == Pause(), $"{target}, {shape}: {Pause()}");
                Assert.Contains("record.duplicate-id", Due().GetProperty("reason").GetString(), StringComparison.Ordinal);
                Assert.Null(Step(run, goal, $"after-{target}-{shape}").Run);
                foreach (RecordEnvelope file in written)
                {
                    File.Delete(Path.Combine(run.Estate.Root, file.ExpectedPath.Replace('/', Path.DirectorySeparatorChar)));
                }

                Assert.Equal(("held", 3), Pause());
            }
        }

        foreach (string shape in new[] { "earlier", "later", "other-type", "fresh-pair" })
        {
            IReadOnlyList<RecordEnvelope> written = LeaveUnread(run, run.Estate.Load().ById[goal], shape);
            GoalDueResponse? due = run.Service.GoalDue(goal);
            Assert.True(due is not null, $"goal, {shape}: goal due reports no such goal");
            string problem = due!.Json.GetProperty("problem").GetString()!;
            Assert.Contains("not established", problem, StringComparison.Ordinal);
            Assert.Contains("record.duplicate-id", problem, StringComparison.Ordinal);
            Assert.Null(Step(run, goal, $"after-goal-{shape}").Run);
            foreach (RecordEnvelope file in written)
            {
                File.Delete(Path.Combine(run.Estate.Root, file.ExpectedPath.Replace('/', Path.DirectorySeparatorChar)));
            }

            Assert.Equal(("held", 3), Pause());
        }
    }

    [Fact]
    public void LeavingTheCarriersDeviceOrAdmissionUnreadLeavesThePauseHeldAndNothingRouted()
    {
        // FIX-156's review, through the worker: three runs exit cleanly after the builder, signing with its admitted device, recorded a blocked
        // result in each. The builder then leaves its own device or admission unread by hand, in each of four ways, so that its signed results
        // stop counting: goal due reads the agent held with three failures all the same and goal step starts no run; removing the files reads
        // the estate as before.
        using var run = new RunEstate(recordFormat: 3);
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? assignment = null;
        for (int i = 0; i < 3; i++)
        {
            GoalStepResponse step = Step(run, goal, "clean-" + i);
            Assert.True(step.Run is not null, step.Message);
            Assert.Equal("observed-success", run.Settled(step.Run!.Run).Status);
            assignment ??= step.Assignment!.Id;
            Blocked(run, assignment);
        }

        JsonElement Due() => run.Service.GoalDue(goal)!.Json;
        (string, int) Pause() => (Due().GetProperty("state").GetString()!, Due().GetProperty("failures").GetProperty("consecutive").GetInt32());
        Assert.Equal(("held", 3), Pause());
        Assert.Equal(0, run.Service.Check().Errors);
        foreach (string target in new[] { "device", "admission" })
        {
            foreach (string shape in new[] { "earlier", "later", "other-type", "fresh-pair" })
            {
                RecordEnvelope original = BuilderRecord(run, target);
                IReadOnlyList<RecordEnvelope> written = LeaveUnread(run, original, shape);
                Assert.True(run.Estate.Load().IsUnreadable(original.Id), $"{target}, {shape}");
                Assert.True(("held", 3) == Pause(), $"{target}, {shape}: {Pause()}");
                Assert.Contains("record.duplicate-id", Due().GetProperty("reason").GetString(), StringComparison.Ordinal);
                Assert.Null(Step(run, goal, $"after-{target}-{shape}").Run);
                foreach (RecordEnvelope file in written)
                {
                    File.Delete(Path.Combine(run.Estate.Root, file.ExpectedPath.Replace('/', Path.DirectorySeparatorChar)));
                }

                Assert.Equal(("held", 3), Pause());
            }
        }

        Assert.Equal(0, run.Service.Check().Errors);
    }

    // Pause stops dispatch, and an unanswered term lapses at its until time.
    [Trait("Journey", "D07-E")]
    [Trait("Journey", "D07-F")]
    [Fact]
    public void ALapsedOrPausedAgentDispatchesNothingAndATimeAheadOfTheClockIsRefused()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        DateTimeOffset until = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(10).ToUnixTimeSeconds());
        string goal = Standing(run, until: RecordParser.FormatTimestamp(until));

        GoalStepResponse ahead = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource) { Now = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddDays(1)) });
        Assert.Equal("refused", ahead.Problem!.Code);
        Assert.Contains("later than this runtime's clock", ahead.Message, StringComparison.Ordinal);

        // Read before its first tick, nothing is due; an unreadable time and a goal that is not a standing agent say so.
        Assert.Empty(run.Service.GoalDue(goal, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddDays(-5)))!.Json.GetProperty("occurrences").EnumerateArray());
        Assert.True(run.Service.GoalDue(goal, "soon")!.Json.TryGetProperty("problem", out _));
        Assert.False(run.Service.GoalDue(run.Goal)!.Json.GetProperty("standing").GetBoolean());
        Assert.Null(run.Service.GoalDue("01M7ASMJ43WMQ5VDASDYVZ7BGV"));

        // Paused, it dispatches nothing; resumed, it does.
        RunEstate.Ok(run.Service.GoalPause(goal, new GoalActionRequest(op)));
        Assert.Equal("paused", run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString());
        Assert.Equal("refused", Step(run, goal, "paused").Problem!.Code);
        RunEstate.Ok(run.Service.GoalResume(goal, new GoalActionRequest(op)));

        // Past its until time, it returns to its sponsor: nothing is dispatched.
        run.Service.FlowClock = new FixedClock(until.AddMinutes(1));
        Assert.Equal("lapsed", run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString());
        GoalStepResponse lapsed = Step(run, goal, "lapsed");
        Assert.Equal("refused", lapsed.Problem!.Code);
        Assert.Contains("is lapsed", lapsed.Message, StringComparison.Ordinal);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void BlockedResultsOfRunsThatExitCleanlyPauseTheAgentAndADirectRunIsRefusedThenAsGoalStepIs()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run, budget: new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 6 });
        string? assignment = null;
        for (int i = 0; i < 3; i++)
        {
            // Each run's harness exits 0 and its agent's result is blocked: every result is recorded, the earlier intents staying valid.
            GoalStepResponse step = Step(run, goal, "clean-" + i);
            Assert.True(step.Run is not null, step.Message);
            Assert.Equal("observed-success", run.Settled(step.Run!.Run).Status);
            assignment ??= step.Assignment!.Id;
            Blocked(run, assignment);
        }

        GoalDueResponse held = run.Service.GoalDue(goal)!;
        Assert.Equal(("held", 3), (held.Json.GetProperty("state").GetString(), held.Json.GetProperty("failures").GetProperty("consecutive").GetInt32()));
        Assert.Equal(0, run.Service.Check().Errors);

        // A run started outside goal step is refused at its intent while the pause holds.
        RunResponse direct = run.Service.RunStart(new RunStartRequest(assignment!, "claude-code", run.Estate.BuilderId, op, run.Resource, WallMinutes: 10, Settings: Command(run, "direct")));
        Assert.False(direct.Ok);
        Assert.Contains("failed in a row", direct.Message, StringComparison.Ordinal);
        Assert.Equal(("ask", "attention"), (Step(run, goal, "ask").Outcome, "attention"));
    }

    [Fact]
    public void ASettledOccurrenceIsNotRunAgainByADirectRunStart()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run);
        GoalStepResponse first = Step(run, goal, "first");
        Assert.True(first.Ok, first.Message);
        run.Settled(first.Run!.Run);
        FlowStepRoutingTests.Done(run, first.Assignment!.Id, ("findings", FlowFixture.Hash('a'), "text/markdown"));
        RunResponse again = run.Service.RunStart(new RunStartRequest(first.Assignment.Id, "claude-code", run.Estate.BuilderId, op, run.Resource, WallMinutes: 10, Settings: Command(run, "again")));
        Assert.False(again.Ok);
        Assert.Contains("is settled", again.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(run.Report("again")));
    }

    [Fact]
    public void AReconciliationKeepingAStrandedAssignmentNeverReleasesASettledOccurrenceForASecondRun()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run);
        GoalStepResponse first = Step(run, goal, "first");
        Assert.True(first.Ok, first.Message);
        run.Settled(first.Run!.Run);
        FlowStepRoutingTests.Done(run, first.Assignment!.Id, ("findings", FlowFixture.Hash('a'), "text/markdown"));
        EstateModel model = run.Estate.Load();
        RecordEnvelope holder = model.ById[first.Assignment.Id];
        RecordEnvelope order = model.Current("work-order").Single(o => EstateModel.BodyString(o, "key") == "RES-1");

        // An assignment of the same key routed with a run and stored without it holds nothing, so the write boundary accepts it beside the holder.
        JsonObject body = JsonNode.Parse(holder.Body.GetRawText())!.AsObject();
        body["routedWith"] = "run";
        string stranded = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("assignment", op, JsonSerializer.SerializeToElement(body), $"work-order:{order.Id}:{order.ComputedHash}"))).Id;
        RecordEnvelope strandedRecord = run.Estate.Load().ById[stranded];

        // It is no duplicate, so the operator's reconciliation keeping it and withdrawing the holder is refused and nothing is recorded; one
        // keeping the holder is refused too, each assignment judged on its own revisions, not on the kept one's it would be withdrawn into.
        WriteOutcome released = run.Service.NewRecord(new NewRecordRequest("reconciliation", op, RunEstate.Json($$"""{"kept":"{{stranded}}","withdrawn":["{{holder.Id}}"],"note":"Keep the stranded one."}"""), $"assignment:{stranded}:{strandedRecord.ComputedHash}"));
        Assert.False(released.Ok);
        Assert.Contains(released.Problem!.Findings, f => f.Code == "reconciliation.occurrence");
        WriteOutcome kept = run.Service.NewRecord(new NewRecordRequest("reconciliation", op, RunEstate.Json($$"""{"kept":"{{holder.Id}}","withdrawn":["{{stranded}}"],"note":"Keep the holder."}"""), $"assignment:{stranded}:{strandedRecord.ComputedHash}"));
        Assert.False(kept.Ok);
        Assert.Contains(kept.Problem!.Findings, f => f.Code == "reconciliation.occurrence" && f.Message.Contains("is held by 1 of the assignments named", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Estate.Load().OfType("reconciliation"), r => r.Subject?.Id == stranded);

        // The occurrence stays settled: goal step dispatches no second run of it, and the estate has no errors.
        GoalStepResponse again = Step(run, goal, "again");
        Assert.Null(again.Run);
        Assert.False(File.Exists(run.Report("again")));
        Assert.Equal("settled", Assert.Single(run.Service.GoalDue(goal)!.Json.GetProperty("occurrences").EnumerateArray(), o => o.GetProperty("key").GetString() == StandingAgents.KeyOf(holder)).GetProperty("state").GetString());
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void ABackdatedNowNeverDispatchesALapsedAgentsOccurrenceToAPerson()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        DateTimeOffset until = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(10).ToUnixTimeSeconds());
        string goal = Standing(run, until: RecordParser.FormatTimestamp(until), holder: op);
        run.Service.FlowClock = new FixedClock(until.AddMinutes(1));
        GoalStepResponse backdated = run.Service.GoalStep(goal, new GoalStepRequest(op, run.Resource) { Now = RecordParser.FormatTimestamp(until.AddMinutes(-1)) });
        Assert.Equal("refused", backdated.Problem?.Code);
        Assert.Contains("whatever time --now names", backdated.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Estate.Load().OfType("assignment"), a => StandingAgents.KeyOf(a) is not null);
    }

    // Pause requests run stops when asked, and stop retires the work order.
    [Trait("Journey", "D07-E")]
    [Fact]
    public void PausingWithStopRunsAndStoppingAStandingAgentAskItsRunsToStopAndStoppingRetiresItsWork()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run);
        GoalStepResponse first = Step(run, goal, "running", scenario: "ack-stop");
        Assert.True(first.Ok, first.Message);
        run.WaitUntil(() => run.Row(first.Run!.Run).Observed && File.Exists(run.Report("running")), "the run and its stand-in to be ready");
        WriteOutcome paused = run.Service.GoalPause(goal, new GoalActionRequest(op) { StopRuns = true });
        Assert.True(paused.Ok, paused.Problem?.Message);
        Assert.Contains(paused.Notices!, n => n.Contains(first.Run!.Run, StringComparison.Ordinal));
        Assert.Equal("known-failure", run.Settled(first.Run!.Run).Status);
        RunEstate.Ok(run.Service.GoalResume(goal, new GoalActionRequest(op)));

        // The sponsor asked that run to stop: its known failure is not the agent's, so the failure pause counts nothing.
        Assert.Equal(0, run.Service.GoalDue(goal)!.Json.GetProperty("failures").GetProperty("consecutive").GetInt32());

        GoalStepResponse second = Step(run, goal, "running-again", scenario: "ack-stop");
        Assert.True(second.Ok, second.Message);
        run.WaitUntil(() => run.Row(second.Run!.Run).Observed && File.Exists(run.Report("running-again")), "the second run and its stand-in to be ready");
        WriteOutcome stopped = run.Service.GoalStop(goal, new GoalActionRequest(op, "The widget was withdrawn."));
        Assert.True(stopped.Ok, stopped.Problem?.Message);
        Assert.Contains(stopped.Notices!, n => n.StartsWith("Work order RES-1 is retired", StringComparison.Ordinal));
        Assert.Equal("known-failure", run.Settled(second.Run!.Run).Status);
        Assert.Equal("stopped", run.Service.GoalDue(goal)!.Json.GetProperty("state").GetString());
        Assert.Equal("retired", Assert.Single(run.Service.Status().Json.GetProperty("workOrders").EnumerateArray(), w => w.GetProperty("key").GetString() == "RES-1").GetProperty("status").GetString());
    }

    // One renewal ask summarizes the period and the evaluation state before the term ends.
    [Trait("Journey", "D07-F")]
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheRenewalAskComesOnceBeforeTheUntilTimeAndDispatchesNothing(bool hasEvaluation)
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        // A term of six hours asks within its last three, half of it; the clock is controlled to an hour before its until time.
        DateTimeOffset until = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeSeconds());
        string goal = Standing(run, until: RecordParser.FormatTimestamp(until));
        const string summary = "The inventory needs one more source.";
        RecordEnvelope? evaluation = null;
        if (hasEvaluation)
        {
            RecordWritten written = RunEstate.Ok(run.Service.GoalEvaluate(goal, new GoalEvaluateRequest(run.Estate.BuilderId, summary)));
            evaluation = run.Estate.Load().ById[written.Id];
            Assert.Equal(summary, EstateModel.BodyString(evaluation, "summary"));
        }

        run.Service.FlowClock = new FixedClock(until.AddHours(-1));
        GoalStepResponse renewal = Step(run, goal, "renewal");
        Assert.True(renewal.Ok, renewal.Message);
        Assert.Equal(("ask", "attention"), (renewal.Outcome, renewal.Route));
        Assert.Null(renewal.Run);
        string? question = EstateModel.BodyString(run.Estate.Load().ById[renewal.Ask!.Id], "question");
        Assert.StartsWith(StandingAgents.RenewalAsk + " Research the widget before its until time", question, StringComparison.Ordinal);
        Assert.Contains("this period it has had", question, StringComparison.OrdinalIgnoreCase);
        if (evaluation is null)
        {
            Assert.Contains("it has no evaluation of this revision", question, StringComparison.Ordinal);
        }
        else
        {
            string outcome = EstateModel.BodyString(evaluation, "outcome")!;
            Assert.Contains($"its current evaluation {evaluation.Id} reads {outcome}: {summary}", question, StringComparison.Ordinal);
        }
        GoalStepResponse next = Step(run, goal, "after-renewal");
        Assert.True(next.Outcome == "run", next.Message);
        run.Settled(next.Run!.Run);
        Assert.Single(run.Estate.Load().OfType("ask"), a => a.Subject?.Id == goal);
    }

    [Fact]
    [Trait("Journey", "D07-F")]
    public void TheSponsorsAnswerIsFollowedByARevisedTermThatCanBeActivated()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        DateTimeOffset until = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeSeconds());
        string goal = Standing(run, until: RecordParser.FormatTimestamp(until), holder: op);
        run.Service.FlowClock = new FixedClock(until.AddHours(-1));
        GoalStepResponse renewal = Step(run, goal, "renewal");
        Assert.Equal("ask", renewal.Outcome);
        string ask = renewal.Ask!.Id;
        var answer = new JsonObject
        {
            ["title"] = "Renew the researcher", ["statement"] = "Renew for another month.", ["summary"] = "The research should continue.",
            ["synthesis"] = "Extend the term by a new goal revision.", ["effects"] = new JsonArray("extend the term"), ["affects"] = new JsonArray(),
            ["decidedBy"] = op, ["decidedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            ["stake"] = "low", ["notAuthorized"] = new JsonArray(), ["answers"] = new JsonArray(ask),
        };
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("decision", op, JsonSerializer.SerializeToElement(answer))));
        EstateModel model = run.Estate.Load();
        Assert.Equal("answered", Asks.State(model, model.ById[ask]).State);

        var revised = JsonNode.Parse(model.ById[goal].Body.GetRawText())!.AsObject();
        string renewedUntil = RecordParser.FormatTimestamp(until.AddMonths(1));
        revised["plan"]!["standing"]!["until"] = renewedUntil;
        string revision = RunEstate.Ok(run.Service.GoalPropose(new GoalProposeRequest(op, JsonSerializer.SerializeToElement(revised), goal))).Id;
        Assert.Equal(goal, run.Estate.Load().ById[revision].Supersedes);
        RunEstate.Ok(run.Service.GoalActivate(revision, new GoalActionRequest(op)));
        run.Service.FlowClock = new FixedClock(until.AddMinutes(1));
        JsonElement due = run.Service.GoalDue(goal)!.Json;
        Assert.Equal(("active", renewedUntil), (due.GetProperty("state").GetString(), due.GetProperty("until").GetString()));
    }

    [Fact]
    public void TheWriteBoundaryRefusesAConditionsOccurrenceThatDoesNotFailOverTheRecordsItNames()
    {
        using var run = new RunEstate(recordFormat: 3);
        string op = run.Estate.OperatorId;
        string goal = Standing(run, triggers: new JsonArray(new JsonObject { ["key"] = "no-open-bugs", ["kind"] = "condition", ["record"] = new JsonObject { ["type"] = "work-order", ["fields"] = new JsonObject { ["title"] = "Open bug" }, ["max"] = 0 } }));
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", op, RunEstate.Json("""{"key":"BUG-1","kind":"ordinary","title":"Open bug","intent":"Fix it.","scope":["path:fix/"],"exitQuestion":"Fixed?","inputs":[],"deliverables":["fix"]}"""))));
        JsonElement due = Assert.Single(run.Service.GoalDue(goal)!.Json.GetProperty("occurrences").EnumerateArray());
        RecordEnvelope order = run.Estate.Load().Current("work-order").Single(o => EstateModel.BodyString(o, "key") == "RES-1");
        JsonObject Body(string failing)
        {
            JsonObject item = JsonNode.Parse(due.GetProperty("item").GetRawText())!.AsObject();
            item["failing"] = failing;
            string key = due.GetProperty("key").GetString()!;
            return new JsonObject
            {
                ["contributor"] = run.Estate.BuilderId, ["brief"] = JsonNode.Parse(RunEstate.Brief.Replace("path:widget/", "path:research/", StringComparison.Ordinal)),
                ["occurrence"] = new JsonObject { ["key"] = key[..(key.LastIndexOf('-') + 1)] + failing, ["trigger"] = "no-open-bugs", ["revision"] = due.GetProperty("revision").GetString(), ["item"] = item },
            };
        }

        JsonObject madeUp = Body(FlowFixture.Hash('9'));
        madeUp["brief"]!["repository"] = run.Resource;
        WriteOutcome refused = run.Service.NewRecord(new NewRecordRequest("assignment", op, JsonSerializer.SerializeToElement(madeUp), $"work-order:{order.Id}:{order.ComputedHash}"));
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, f => f.Code == StandingAgents.BoundaryCode);
        JsonObject real = Body(due.GetProperty("item").GetProperty("failing").GetString()!);
        real["brief"]!["repository"] = run.Resource;
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("assignment", op, JsonSerializer.SerializeToElement(real), $"work-order:{order.Id}:{order.ComputedHash}")));
        Assert.Equal(0, run.Service.Check().Errors);
    }

    /// <summary>The builder's attempt and blocked result on an assignment.</summary>
    private static void Blocked(RunEstate run, string assignment)
    {
        string attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(assignment, run.Estate.BuilderId, "research repository, a work branch", "Research."))).Id;
        var body = new JsonObject
        {
            ["outcome"] = "blocked", ["summary"] = "Blocked on a source.", ["outputs"] = new JsonArray(), ["evidence"] = new JsonArray(), ["checks"] = new JsonArray(),
            ["limitations"] = new JsonArray(), ["unresolvedEffects"] = new JsonArray(), ["nextStep"] = "Find another source.",
        };
        RunEstate.Ok(run.Service.Result(new ResultRequest(attempt, run.Estate.BuilderId, JsonSerializer.SerializeToElement(body))));
    }

    private static Dictionary<string, string> Command(RunEstate run, string report) =>
        new(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("claude", run.Report(report)) };

    private static void ReviseStandingOrder(RunEstate run, string orderId, JsonArray scope)
    {
        RecordEnvelope order = run.Estate.Load().ById[orderId];
        JsonObject revision = JsonNode.Parse(order.Body.GetRawText())!.AsObject();
        revision["scope"] = scope;
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", run.Estate.OperatorId,
            JsonSerializer.SerializeToElement(revision), Supersedes: order.Id)));
    }

    /// <summary>A fixed clock, the runtime's controlled time.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// Installs the researcher flow and a standing agent of it the operator sponsors and activates: a daily schedule whose first tick was
    /// two days ago, the request trigger, the builder (or the holders given) in the researcher role; returns the goal's id.
    /// </summary>
    internal static string Standing(RunEstate run, JsonObject? period = null, JsonObject? budget = null, string? until = null, string? holder = null, JsonArray? triggers = null, string[]? holders = null, string role = "researcher", JsonObject? outputs = null, bool useRoster = false)
    {
        string op = run.Estate.OperatorId;
        JsonObject body = StandingBody(run, period, budget, until, holder, triggers, holders, role, outputs);
        if (useRoster) body.Remove("roles");
        string goal = RunEstate.Ok(run.Service.GoalPropose(new GoalProposeRequest(op, JsonSerializer.SerializeToElement(body)))).Id;
        RunEstate.Ok(run.Service.GoalActivate(goal, new GoalActionRequest(op)));
        return goal;
    }

    private static JsonObject StandingBody(RunEstate run, JsonObject? period = null, JsonObject? budget = null, string? until = null,
        string? holder = null, JsonArray? triggers = null, string[]? holders = null, string role = "researcher", JsonObject? outputs = null,
        JsonArray? scope = null, string? stepPath = null)
    {
        string op = run.Estate.OperatorId;
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("principal", op, RunEstate.Json("""{"kind":"agent","name":"Test Builder","roles":["builder"],"agent":{"vendor":"Anthropic","product":"Claude Code"}}"""), Supersedes: run.Estate.BuilderId)));
        bool duty = role == "duty-carrier";
        JsonObject researcher = StandingFlows.Researcher();
        if (stepPath is not null)
        {
            researcher["steps"]![0]!["paths"] = new JsonArray(stepPath);
        }

        TemplateDefinition flow = duty
            ? StandingRoleFlows.Definitions.Single(definition => definition.Id == StandingRoleFlows.DutyCarrier)
            : FlowFixture.Install(run.Estate, researcher);
        JsonObject orderBody = JsonNode.Parse("""{"key":"RES-1","kind":"ordinary","title":"Research the widget","intent":"Keep researching the widget.","scope":["path:research/"],"exitQuestion":"Is each occurrence's research recorded?","inputs":[],"deliverables":["cited findings"]}""")!.AsObject();
        if (scope is not null)
        {
            orderBody["scope"] = scope;
        }

        string order = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", op, JsonSerializer.SerializeToElement(orderBody)))).Id;
        DateTimeOffset first = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-2).AddMinutes(-5).ToUnixTimeSeconds());
        var body = new JsonObject
        {
            ["title"] = "Research the widget", ["objective"] = "Keep researching the widget between releases.",
            ["completion"] = new JsonArray(new JsonObject { ["record"] = FlowFixture.Marker("RESEARCHED") }), ["constraints"] = new JsonArray("nothing outside research/"),
            ["kind"] = "stewardship", ["sponsor"] = op, ["budget"] = budget ?? new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 3 },
            ["roles"] = new JsonArray(FlowFixture.Role(role, holders ?? [holder ?? run.Estate.BuilderId])),
            ["plan"] = new JsonObject
            {
                ["policy"] = "given", ["approval"] = "sponsor-approves", ["workOrders"] = new JsonArray(order),
                ["standing"] = new JsonObject
                {
                    ["pin"] = FlowFixture.Pin(flow), ["subject"] = new JsonObject { [duty ? "duties" : "topic"] = duty ? "Monthly maintenance" : "the widget" },
                    ["triggers"] = triggers ?? new JsonArray(
                        new JsonObject { ["key"] = "daily", ["kind"] = "schedule", ["unit"] = "days", ["every"] = 1, ["firstAt"] = RecordParser.FormatTimestamp(first) },
                        new JsonObject { ["key"] = "asked", ["kind"] = "request" }),
                    ["period"] = period ?? new JsonObject { ["unit"] = "months", ["runs"] = 10, ["wallMinutes"] = 300 },
                    ["until"] = until ?? RecordParser.FormatTimestamp(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds())),
                },
            },
            ["inputs"] = new JsonArray(),
        };
        if (outputs is not null) body["plan"]!["standing"]!["outputs"] = outputs;
        return body;
    }

    /// <summary>One goal step of a standing agent taken by the principal named, its run capped at ten minutes, with the stand-in.</summary>
    internal static GoalStepResponse StepAs(RunEstate run, string goal, string report, string by) =>
        run.Service.GoalStep(goal, new GoalStepRequest(by, run.Resource, Command(run, report), WallMinutes: 10));

    /// <summary>One goal step of a standing agent, its run capped at ten minutes, with the stand-in in a scenario.</summary>
    internal static GoalStepResponse Step(RunEstate run, string goal, string report, string? occurrence = null, string scenario = "claude", string? branch = null) =>
        run.Service.GoalStep(goal, new GoalStepRequest(run.Estate.OperatorId, run.Resource, new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting(scenario, run.Report(report)) }, WallMinutes: 10, Branch: branch)
        {
            Occurrence = occurrence,
        });
}
