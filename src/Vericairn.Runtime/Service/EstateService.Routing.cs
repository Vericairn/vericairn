// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

/// <summary>
/// Routing by roster from this machine (the estate's design/goals.md §§ 6, 7, 8 and 11): the next-eligible view of a goal with the
/// principal each eligible step reaches, read from the records and from what this machine offers, its coding-agent launchers, the
/// device keys its stores hold, and the custody guard over those keys; the one-step operation that takes a goal's next step, the
/// smallest form of Community's conductor, one step in sequence; and the hand-over of a step an agent holds to a person.
/// </summary>
public sealed partial class EstateService
{
    /// <inheritdoc />
    public NextResponse? GoalNext(string goal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? current = GoalView.Find(model, goal);
            if (current is null)
            {
                return null;
            }

            // From 0.9.4 (GOAL-07) a standing agent's steps are its occurrences, evaluated now and routed by the role of its flow's work step.
            if (StandingAgents.IsStanding(current))
            {
                StandingAgents.Agent agent = StandingAgents.Derive(model, current, FlowClock.GetUtcNow(), Duties(model, current, FlowClock.GetUtcNow()));
                NextEligible.StandingRoutes standing = NextEligible.Standing(model, agent, Machine(model));
                using JsonDocument rendered = JsonDocument.Parse(NextEligible.RenderJson(model, standing));
                return new NextResponse(NextEligible.RenderText(model, standing), rendered.RootElement.Clone());
            }

            // A run's steps are its flow's, routed by each step's role (design/flow.md § 6). From 0.9.4 (CODE-73) the overlaps of the goal's
            // work follow, and those a new assignment of its next step would have.
            if (FlowRuns.IsRun(current))
            {
                NextEligible.FlowRunRoutes flow = NextEligible.FlowRoutes(model, current, Machine(model));
                (string runOverlaps, JsonArray runJson) = GoalOverlaps(model, flow.Position.Work is { } work ? [work] : [],
                    flow.Position.Work is { } order && flow.Next is NextEligible.FlowStepRoute { Route.Assignment: null } step ? (order, step.Name, FlowPermissions.For(model, current, order, step.Step.Step)) : null);
                return new NextResponse(NextEligible.RenderText(model, flow) + runOverlaps, WithOverlaps(NextEligible.RenderJson(model, flow), runJson));
            }

            NextEligible.GoalRoutes routes = NextEligible.Routes(model, current, Machine(model));
            (string overlaps, JsonArray overlapJson) = GoalOverlaps(model, [.. GoalRules.Work(model, current)],
                routes.Next is NextEligible.GoalStep { Route.Assignment: null } next ? (next.Order, EstateModel.BodyString(next.Order, "key") ?? next.Order.Id, null) : null);
            return new NextResponse(NextEligible.RenderText(model, routes) + overlaps, WithOverlaps(NextEligible.RenderJson(model, routes), overlapJson));
        }
    }

    // The goal's routes in JSON, with its overlaps when there are any.
    private static JsonElement WithOverlaps(string routes, JsonArray overlaps)
    {
        JsonObject json = JsonNode.Parse(routes)!.AsObject();
        if (overlaps.Count > 0) json["overlaps"] = overlaps;
        using JsonDocument document = JsonDocument.Parse(json.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>
    /// The step the one-step operation takes: a work order of the goal's work, or a step of its run's flow, which is an assignment of
    /// the run's one work order naming the step (design/flow.md § 6).
    /// </summary>
    /// <param name="Order">The work order its assignment delegates.</param>
    /// <param name="Key">The step in words: the work order's key, or the flow step and item.</param>
    /// <param name="Title">Its title.</param>
    /// <param name="Route">Its route from this machine.</param>
    /// <param name="Flow">For a run, the run's position.</param>
    /// <param name="Step">For a run, the step instance.</param>
    /// <param name="Review">For a run, a review before hand-off of the step's items, which its assignment carries; null for the step itself.</param>
    /// <param name="Attention">For a run, the required attention its sponsor is asked about; null for a step to carry.</param>
    private sealed record Taken(RecordEnvelope Order, string Key, string Title, NextEligible.Route Route, FlowPosition.Position? Flow = null, FlowPosition.StepInstance? Step = null,
        FlowPosition.PendingReview? Review = null, FlowPosition.Attention? Attention = null)
    {
        /// <summary>From 0.9.4 (GOAL-07), for a standing agent, the agent as of the time it was evaluated at.</summary>
        public StandingAgents.Agent? Standing { get; init; }

        /// <summary>From 0.9.4 (GOAL-07), for a standing agent, the occurrence its assignment carries.</summary>
        public StandingAgents.Occurrence? Occurrence { get; init; }
    }

    /// <inheritdoc />
    public GoalStepResponse GoalStep(string goal, GoalStepRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By) || (request.Repository is not null && !Ulid.IsValid(request.Repository)))
        {
            return StepProblem(goal, "refused", "The recording principal and the repository are named by ULIDs; nothing was recorded.");
        }

        // The records a step signs together are announced before the first prompt once its route is known (FIX-124). From 0.9.4 (ID-16)
        // its route authors them completely in advance, so a person's assignment and ask share one presence check, listed by exact hash
        // in the step's presence session; the list is read at the step's first signature, once the route has filled it.
        List<RecordDraft> stepDrafts = [];
        using IDisposable? counted = request.Check ? null : SessionAction("goal step " + goal, null, GoalStepSession(goal, stepDrafts));
        AuthoredRecord? routed = null;
        RunStartRequest run;
        IReadOnlyList<string> notices = [];
        string key;
        NextEligible.Route route;
        string goalId;
        string agentName;
        lock (gate)
        {
            EstateModel model = session.Load();
            // From 0.9.4 (FIX-159): while the estate reports an error a goal's step records, asks, assigns and dispatches nothing, by
            // any route, and the refusal names the finding. It comes before the step's first signature, so its presence session, which
            // opens at that signature, never opens: the action's tally above only counts and announces nothing until then.
            if (ActingRefusal.BeforeActing(model, "taking a step of goal " + goal) is Problem erroneous)
            {
                return new GoalStepResponse(goal, "none", erroneous.Message, false, Problem: erroneous);
            }

            RecordEnvelope? current = GoalView.Find(model, goal);
            if (current is null)
            {
                return StepProblem(goal, "not-found", $"No goal has id {goal}.");
            }

            goalId = current.Id;
            if (!Routing.MayTakeStep(model, current, request.By, DateTimeOffset.UtcNow))
            {
                return StepProblem(goalId, "refused", $"{PrincipalName(model, request.By)} ({request.By}) does not take steps of goal {goalId}: a step is taken by an operator, by the goal's sponsor when the sponsor is a person, by a principal holding the 'local-engineering' scope, as the builder dispatches agents under the operator's authority, or by a dispatcher whose dispatch grant in force names the goal. Nothing was recorded.");
            }

            string status = GoalRules.Status(model, current);
            if (status != "active")
            {
                return StepProblem(goalId, "refused", $"Goal {goalId} is {status}: a step is taken only for an active goal, and nothing was recorded.");
            }

            if (request.Check && !FlowRuns.IsRun(current))
            {
                return StepProblem(goalId, "refused", "Goal step --check inspects a run of a flow. Nothing was recorded.");
            }

            Taken taken;
            if (StandingAgents.IsStanding(current))
            {
                // From 0.9.4 (GOAL-07): a standing agent carries one occurrence per call, evaluated again from the records now.
                (Taken? occurrence, GoalStepResponse? response) = StandingTaken(model, current, request);
                if (response is not null)
                {
                    return response;
                }

                taken = occurrence!;
            }
            else if (FlowRuns.IsRun(current))
            {
                NextEligible.FlowRunRoutes flow = NextEligible.FlowRoutes(model, current, Machine(model));
                if (flow.Position.Flow is null || flow.Position.Work is null)
                {
                    return StepProblem(goalId, "refused", $"Goal {goalId} is a run whose {flow.Position.Unavailable ?? "work order is missing"}: it is shown, and none of its steps is taken on this machine. Nothing was recorded.");
                }

                // The run's own required attention is asked of the sponsor first, and holds every dispatch until it is answered.
                if (flow.AttentionNext is NextEligible.AttentionRoute held)
                {
                    if (request.Check)
                    {
                        return new GoalStepResponse(goalId, "check", held.Route.Reason, true, Route: held.Route.State, Principal: held.Route.Principal);
                    }

                    return AttentionAsk(model, current, new Taken(flow.Position.Work, "the run", "the run's required attention", held.Route, flow.Position, null, null, held.Attention), request);
                }

                if (flow.Next is not NextEligible.FlowStepRoute step)
                {
                    return new GoalStepResponse(goalId, "none", NothingToTake(goalId, flow), true);
                }

                string title = step.Review is null ? step.Step.Step.Title : $"the review of {step.Review.What} of step {step.Step.Name} before it is handed on";
                taken = new Taken(flow.Position.Work, step.Name, title, step.Route!, flow.Position, step.Step, step.Review, step.Route!.State == "attention" ? step.Attention : null);
            }
            else
            {
                NextEligible.GoalRoutes routes = NextEligible.Routes(model, current, Machine(model));
                if (routes.Next is not NextEligible.GoalStep next)
                {
                    List<string> held = routes.Eligible.Select(s => $"{EstateModel.BodyString(s.Order, "key")} is {s.Route!.State}: {s.Route.Reason}").ToList();
                    return new GoalStepResponse(goalId, "none", held.Count == 0
                        ? $"Nothing to dispatch: goal {goalId} has no eligible step; what holds its planned steps is in vericairn goal next."
                        : $"Nothing to dispatch: every eligible step of goal {goalId} is held. {string.Join(" ", held)}", true);
                }

                string orderKey = EstateModel.BodyString(next.Order, "key") ?? next.Order.Id;
                taken = new Taken(next.Order, orderKey, EstateModel.BodyString(next.Order, "title") ?? orderKey, next.Route!);
            }

            route = taken.Route;
            key = taken.Key;
            FlowStep? routedStep = taken.Step?.Step ?? taken.Standing?.Step;
            if (routedStep is not null && route.State is not ("rule" or "request" or "attention"))
            {
                IReadOnlyList<string> paths = FlowPermissions.For(model, current, taken.Order, routedStep);
                if (route.State == "agent")
                {
                    if (route.Assignment is RecordEnvelope previous)
                    {
                        if (FlowPermissions.Carried(paths, previous) is not { } carriedPaths)
                        {
                            return StepProblem(goalId, FlowPermissions.Code, FlowPermissions.HeldMessage(previous, routedStep.Key), key, route);
                        }

                        paths = carriedPaths;
                    }
                    else if (paths.Count == 0)
                    {
                        return StepProblem(goalId, FlowPermissions.Code, FlowPermissions.Message(taken.Standing is null ? key : routedStep.Key), key, route);
                    }
                }

                if (request.Check)
                {
                    // The brief's permitted changes as routing would write them: a step no agent carries may carry the work order's prose.
                    return new GoalStepResponse(goalId, "check", route.Reason, true, key, route.State, route.Principal)
                        { PermittedChanges = paths.Count > 0 ? paths : FlowPermissions.Prose(taken.Order) };
                }
            }

            if (request.Check)
            {
                return new GoalStepResponse(goalId, "check", route.Reason, true, key, route.State, route.Principal);
            }

            if (route.State == "rule")
            {
                return RuleStep(model, current, taken, request);
            }

            if (route.State == "request")
            {
                return RequestStep(model, current, taken, request);
            }

            if (route.State != "agent")
            {
                return Ask(model, current, taken, request, stepDrafts);
            }

            // From 0.9.4 (GOAL-11): an agent reached through its live session is given the step, and nothing is launched.
            if (route.Session is string live)
            {
                return SessionStep(model, current, taken, request, live);
            }

            // An agent's step: refused before anything is recorded when the run could not start here.
            agentName = Routing.NameOf(model, route.Principal);
            var refusals = new List<string>();
            if (request.Repository is null)
            {
                refusals.Add("An agent's run is made in a workspace of a repository: name the repository resource whose clone is registered here.");
            }

            if (!route.CustodyAllows)
            {
                refusals.Add($"The worker launches nothing while a device of an operator or of the goal's sponsor can sign without its owner's presence on this machine (design/goals.md § 10): {string.Join(" ", route.Custody)} Or the goal's sponsor records a custody exception for the goal: vericairn goal custody-exception {goalId} --by <sponsor> --reason <why> --expires <time>.");
            }

            refusals.AddRange(route.Budget);
            if (refusals.Count > 0)
            {
                return StepProblem(goalId, "refused", $"{key} is routed to {agentName} through {route.Launcher}, and its run cannot start: {string.Join(" ", refusals)} Nothing was recorded.", key, route);
            }

            // Routing produces the assignment to the chosen agent when none holds the step: signed now and stored only with the run's
            // intent, after the worker's whole preflight. A step its assignment holds goes on with it.
            string carried = route.Assignment?.Id ?? string.Empty;
            if (route.Assignment is null)
            {
                string where = Latest(model, request.Repository!, "resource") is RecordEnvelope resource ? $"{EstateModel.BodyString(resource, "name") ?? resource.Id}, a work branch" : "the step's repository, a work branch";
                // From 0.9.4 (CODE-73): the brief names the run's repository, and an overlap a refuse-level concurrent-paths policy holds
                // records the step to run after the earlier assignment, alone, so that it holds the step and its run waits.
                (JsonObject routedBody, notices, IReadOnlyList<string> held) = Sequence(model, Routed(model, current, taken, where, "run"), request.Repository, key, taken.Order);
                if (held.Count > 0)
                {
                    return SequencedStep(model, current, taken, route, request, routedBody, held, notices, agentName, stepDrafts);
                }

                if (FixedStepAssignment(model, current, taken.Order, request.By, routedBody, withRunIntent: true) is not RecordDraft assigning)
                {
                    return StepOrderingProblem(goalId, key, route, "The worker cannot order its run intent after this step's dependencies in the current recorded second.");
                }

                ExpectPresence(request.By, [DescribeRecord(assigning, model), OperationSignature(global::Vericairn.Records.Types.OperationType.AgentRun, "not-started", "agent run of " + key)], "the step is routed to an agent");
                // Authored in advance and listed, the assignment is still a single signature: the run's intent is authored by the worker
                // after its preflight, so it is in no list, and each keeps its own check (design/presence-sessions.md § 5).
                stepDrafts.Add(assigning);
                (routed, Problem? refusal) = AuthorLocked(SessionDraft(assigning), model);
                if (routed is null)
                {
                    return StepAuthoringProblem(goalId, refusal!, key, route);
                }

                FindingList invalid = Invalid(LoadWith([routed]), [routed]);
                if (invalid.HasErrors)
                {
                    var problem = new Problem("rejected", $"Not recorded: the estate would be invalid with routing's assignment of {key} ({invalid.Errors} errors). Nothing was recorded.", ToFindings(invalid, "rejected").Findings);
                    return new GoalStepResponse(goalId, "none", problem.Message, false, key, route.State, route.Principal, Problem: problem);
                }

                carried = routed.Envelope.Id;
            }

            // An occurrence's runs share one work branch of its own, so that two occurrences never share a branch (GOAL-07).
            string? branch = request.Branch ?? (taken.Occurrence is StandingAgents.Occurrence carriedOccurrence ? OccurrenceBranch(taken.Order, carriedOccurrence) : null);
            run = new RunStartRequest(carried, route.Launcher!, route.Principal!, request.By, request.Repository!, goalId, branch, request.Base, request.WallMinutes, request.Settings, request.Configuration, request.Execution, request.Allocation, request.ContextPackage)
            { Search = request.Search };
        }

        // The run starts through the worker, whose preflight comes before anything is recorded and which judges the custody precondition
        // and the budget again when it records the intent, routing's assignment with it.
        RunResponse started = runDispatch.Start(run, routed, out RecordWritten? assignment);
        string assigned = assignment is null || started.Operation is null ? string.Empty : $"Routing assigned {key} to its agent (assignment {assignment.Id}), recorded with the run's intent. ";
        // The run's admission reports the overlaps of the assignment it carries (CODE-73); a step that did not start reports routing's.
        return new GoalStepResponse(goalId, started.Ok ? "run" : "none", $"{assigned}{key} is routed to the agent {agentName} [principal {route.Principal}] through {route.Launcher}: {route.Reason}. {started.Message}", started.Ok, key, route.State, route.Principal, assignment, null, started, started.Ok ? null : started.Problem)
        {
            Notices = !started.Ok && notices.Count > 0 ? notices : null,
        };
    }

    /// <inheritdoc />
    public TakeoverResponse WorkTakeover(TakeoverRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string person = request.Contributor ?? request.By;
        if (!Ulid.IsValid(request.Assignment) || !Ulid.IsValid(request.By) || !Ulid.IsValid(person))
        {
            return TakeoverProblem("refused", "The assignment, the recording principal and the person taking the step over are named by ULIDs; nothing was recorded.");
        }

        RecordWritten written;
        AgentRuns.Run[] flying;
        string personName;
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? held = Latest(model, request.Assignment, "assignment");
            if (held is null)
            {
                return TakeoverProblem("not-found", $"No assignment has id {request.Assignment}.");
            }

            string? agent = EstateModel.BodyString(held, "contributor");
            string agentKind = model.CurrentPrincipal(agent) is RecordEnvelope a ? EstateModel.BodyString(a, "kind") ?? "?" : "missing";
            RecordEnvelope? order = WorkView.OrderOfAssignment(model, held) is RecordEnvelope pinned ? model.Latest(pinned) : null;
            // A run's assignments hold its steps one by one: a hand-over takes over one step, from the assignment that holds that step.
            FlowRuns.StepRef? step = FlowRuns.StepOf(held);
            // From 0.9.4 (GOAL-07) a standing agent's assignments hold its occurrences one by one: a hand-over takes over one occurrence.
            string? occurrence = StandingAgents.KeyOf(held);
            // From 0.9.4 (ID-11) the assignment that holds the step now is the holder rule's.
            List<RecordEnvelope> assignments = order is null ? [] : Routing.Holding(model, order, step).Where(a => StandingAgents.KeyOf(a) == occurrence).ToList();
            string orderStatus = order is null ? "?" : EstateStatus.WorkItems(model).FirstOrDefault(i => i.Id == order.Id)?.Status ?? "planned";
            personName = PrincipalName(model, person);
            bool toPerson = GoalRules.IsPerson(model, person);
            // From 0.9.4 (GOAL-11) a person may hand the step to any principal the roster names for its role, citing the lapse ask.
            string? role = order is null ? null : Routing.RoleOf(model, held);
            RecordEnvelope? basis = request.Basis is null ? null : Latest(model, request.Basis, "ask");
            string? refusal = agentKind is not ("agent" or "service") ? $"Assignment {held.Id} is {PrincipalName(model, agent)}'s, not an agent's: a hand-over takes a step over from an agent."
                : order is null ? $"Assignment {held.Id} delegates no work order of this estate."
                : orderStatus is "accepted" or "retired" ? $"Work order {EstateModel.BodyString(order, "key")} is {orderStatus}: no step of it is left to take over."
                : assignments.Count == 0 || assignments[^1].Id != held.Id ? $"Assignment {held.Id} no longer holds {(step is null ? string.Empty : $"step {step} of ")}work order {EstateModel.BodyString(order, "key")}: assignment {(assignments.Count == 0 ? "none" : assignments[^1].Id)} does."
                : request.Basis is not null && (basis is null || !Routing.LapseAsk(model, basis, held))
                    ? $"Ask {request.Basis} is no standing lapse ask about assignment {held.Id}: a hand-over's basis is the ask the presence sweep recorded when the session holding it lapsed, still open, neither withdrawn nor answered."
                : request.Basis is not null && !LapseStands(model, held, basis!)
                    ? $"Ask {request.Basis} no longer stands for a lapse: the session holding assignment {held.Id} is live again, or this runtime keeps no presence that shows it lapsed, so the step stays with its holder."
                : request.Basis is not null && session.Manifest.RecordFormat < 3 ? "A hand-over citing a lapse ask records its basis, which needs record format 3; this estate writes an earlier format."
                : !toPerson && model.CurrentPrincipal(person) is null ? $"{person} is no principal of this estate."
                : !toPerson && request.Basis is null ? $"{personName} ({person}) is not a person: a step an agent holds goes to anyone but a person only by a hand-over citing the lapse ask about it (--basis <ask>)."
                : !toPerson && model.Chain(model.CurrentPrincipal(person)!)[0] == model.Chain(model.CurrentPrincipal(agent)!)[0] ? $"Assignment {held.Id} is already {personName}'s: a hand-over gives the step to another principal of its role."
                : !toPerson && !Routing.GoalsOf(model, order).Any(g => Routing.Principals(model, g, role ?? Routing.DefaultRole).Principals.Any(p => model.CurrentPrincipal(p) is { } named && model.Chain(named)[0] == model.Chain(model.CurrentPrincipal(person)!)[0]))
                    ? $"{personName} ({person}) is not a principal the roster names for the step's role, {role}: a hand-over gives the step to a person, or to a principal of its role."
                : !Routing.MayHandOver(model, request.By, person, order) ? $"{PrincipalName(model, request.By)} ({request.By}) does not record this hand-over: a hand-over is recorded by a person, the one taking the step over, the sponsor of its goal or an operator, and never by an agent."
                : null;
            if (refusal is not null)
            {
                return TakeoverProblem("refused", refusal + " Nothing was recorded.");
            }

            // The hand-over is the person's assignment: the agent's brief, with the agent's assignment among its sources.
            JsonObject brief = JsonNode.Parse(held.Body.GetProperty("brief").GetRawText())!.AsObject();
            JsonArray sources = brief["sources"] as JsonArray ?? [];
            sources.Add(new JsonObject { ["type"] = "assignment", ["id"] = held.Id, ["hash"] = held.ComputedHash });
            brief["sources"] = sources;
            // From 0.9.4 (CODE-73) the hand-over names the repository the agent's brief or runs named, as routing fills it.
            if (FillRepository(model, Element(brief), null, out _, order) is JsonElement filled)
            {
                brief = JsonNode.Parse(filled.GetRawText())!.AsObject();
            }

            string note = string.IsNullOrWhiteSpace(request.Note)
                ? $"Takes the step over from {PrincipalName(model, agent)}'s assignment {held.Id}: the hand-over to {personName}{(basis is null ? string.Empty : $", citing the lapse ask {basis.Id}")}."
                : request.Note.Trim();
            var body = new JsonObject { ["contributor"] = person, ["brief"] = brief, ["note"] = note.Length > 4000 ? note[..3999] + "…" : note };
            if (basis is not null)
            {
                body["basis"] = basis.Id;
            }
            if (step is not null)
            {
                // The person carries the same step from the same inputs the agent's brief pinned.
                body["step"] = JsonNode.Parse(held.Body.GetProperty("step").GetRawText());
            }

            if (occurrence is not null)
            {
                // The person carries the same occurrence, under the same key.
                body["occurrence"] = JsonNode.Parse(held.Body.GetProperty("occurrence").GetRawText());
            }

            WriteOutcome outcome = WriteLocked(new RecordDraft("assignment", request.By, Element(body), order!.Reference), model);
            if (!outcome.Ok)
            {
                return new TakeoverResponse("Not recorded: " + outcome.Problem!.Message, false, Problem: outcome.Problem);
            }

            written = outcome.Written!;
            IReadOnlyList<string> chain = model.Chain(held);
            flying = AgentRuns.All(model).Where(r => r.InFlight && r.Assignment is not null && chain.Contains(r.Assignment)).ToArray();
        }

        // Every run of the agent's assignment still in flight is asked to stop; each stop's facts are reported as observed.
        List<RunStopResponse> stops = flying.Select(r => RunStop(r.Id, new RunStopRequest(request.By, $"the step was taken over by {personName}"))).ToList();
        string stopped = stops.Count == 0 ? "No run of the agent's assignment was in flight." : string.Join(" ", stops.Select(s => s.Message));
        return new TakeoverResponse($"{personName} takes the step over by assignment {written.Id}, which carries the agent's brief and names its assignment {request.Assignment}. {stopped}", true, written, stops);
    }

    /// <summary>
    /// From 0.9.4 (GOAL-11; design/events-and-presence.md § 10): gives a step to an agent's live session: routing's assignment, with
    /// routedWith session, stored alone, which the session then holds. Nothing is launched; the session hears it through its subscription
    /// (the assignment's record event), and with no attempt within five minutes it counts as a lapse.
    /// </summary>
    private GoalStepResponse SessionStep(EstateModel model, RecordEnvelope goal, Taken step, GoalStepRequest request, string live)
    {
        NextEligible.Route route = step.Route;
        string key = step.Key;
        // From 0.9.4 (FIX-159): giving a step to a live session dispatches it, so while the estate reports an error nothing is recorded,
        // and no session is given the step to hold, as a run is neither admitted nor launched.
        if (ActingRefusal.BeforeActing(model, $"giving {key} to {PrincipalName(model, route.Principal)}'s live session {live}") is Problem invalid)
        {
            return new GoalStepResponse(goal.Id, "none", invalid.Message, false, key, route.State, route.Principal, Problem: invalid);
        }

        if (route.Assignment is RecordEnvelope holding)
        {
            // The step stays with the assignment that holds it, which the session now holds too.
            HoldForSessionLocked(live, model.Chain(holding)[0]);
            return new GoalStepResponse(goal.Id, "session", $"{key} stays with {PrincipalName(model, route.Principal)}'s assignment {holding.Id}, which its live session {live} now holds: {route.Reason}. Nothing was launched or recorded.", true, key, route.State, route.Principal);
        }

        string where = request.Repository is not null && Latest(model, request.Repository, "resource") is RecordEnvelope resource
            ? $"{EstateModel.BodyString(resource, "name") ?? resource.Id}, a work branch"
            : "the repositories its scope names, on a work branch, named without machine paths";
        (JsonObject body, IReadOnlyList<string> notices, _) = Sequence(model, Routed(model, goal, step, where, "session"), request.Repository, key, step.Order);
        WriteOutcome written = WriteLocked(new RecordDraft("assignment", request.By, Element(body), step.Order.Reference), model);
        if (!written.Ok)
        {
            return new GoalStepResponse(goal.Id, "none", "Not recorded: " + written.Problem!.Message, false, key, route.State, route.Principal, Problem: written.Problem);
        }

        HoldForSessionLocked(live, written.Written!.Id);
        string agent = PrincipalName(model, route.Principal);
        return new GoalStepResponse(goal.Id, "session",
            $"{key} is routed to {agent}'s live session {live} (assignment {written.Written.Id}, routedWith session): {route.Reason}. Nothing was launched; the session hears it through its subscription, and with no attempt within {PresenceVocabulary.SessionAttemptSeconds / 60} minutes it counts as a lapse.",
            true, key, route.State, route.Principal, written.Written)
        {
            Notices = notices.Count > 0 ? notices : null,
        };
    }

    private RecordDraft? FixedStepAssignment(EstateModel model, RecordEnvelope goal, RecordEnvelope order, string by, JsonObject body, bool withRunIntent = false)
    {
        RecordDraft draft = Fixed(new RecordDraft("assignment", by, Element(body), order.Reference), SessionNow());
        DateTimeOffset second = draft.At!.Value;
        string? prior = model.About(goal.Id, "goal-status").Append(goal).Append(order)
            .Where(record => record.AtTime == second).Select(record => record.Id).Max(StringComparer.Ordinal);
        if (prior is null || string.CompareOrdinal(draft.Id, prior) > 0)
        {
            return draft;
        }

        // Keep ordinary IDs process-monotonic when the next millisecond fits, preserving the draft's recorded second.
        long milliseconds = Ulid.Parse(prior).TimestampMilliseconds;
        if (milliseconds < DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return draft with { Id = Ulid.NewUlid(DateTimeOffset.FromUnixTimeMilliseconds(milliseconds + 1)).Value };
        }

        // Explicit IDs can exceed the date range. Allocate those successors without advancing the process generator.
        // The worker generates its intent ID separately. A fallback assignment could sort after that intent.
        return !withRunIntent && NextFreeStepId(model, prior) is string id ? draft with { Id = id } : null;
    }

    private static string? NextFreeStepId(EstateModel model, string prior)
    {
        byte[] bytes = Ulid.Parse(prior).ToBytes();
        UInt128 value = BinaryPrimitives.ReadUInt128BigEndian(bytes);
        while (value < UInt128.MaxValue)
        {
            BinaryPrimitives.WriteUInt128BigEndian(bytes, ++value);
            string id = Ulid.FromBytes(bytes).Value;
            if (!model.ById.ContainsKey(id)) return id;
        }

        return null;
    }

    /// <summary>
    /// Records what a step routed to a person, or to no one, asks: the person's assignment and ask, authored completely in advance into
    /// <paramref name="stepDrafts"/> so one presence check covers both (ID-16), or the sponsor's ask, a single write.
    /// </summary>
    private GoalStepResponse Ask(EstateModel model, RecordEnvelope goal, Taken step, GoalStepRequest request, List<RecordDraft> stepDrafts)
    {
        if (step.Attention is not null)
        {
            return AttentionAsk(model, goal, step, request);
        }

        string key = step.Key;
        NextEligible.Route route = step.Route;
        string title = step.Title;
        string goalTitle = EstateModel.BodyString(goal, "title") ?? goal.Id;
        if (route.Principal is null)
        {
            return StepProblem(goal.Id, "refused", $"{key} has no principal available and the estate names no one to ask: it has no charter operator. Nothing was recorded.", key, route);
        }

        RecordDraft? assigning = null;
        IReadOnlyList<string> notices = [];
        string question, recommendation, consequence;
        string[] options = [];
        if (route.State is "person" or "reserved")
        {
            // Routing produces the assignment to the chosen person, and the ask tells the person the step is theirs: the two are stored
            // together, or neither is. Both are authored completely before the first signature, the ask naming the assignment's id.
            // From 0.9.4 (CODE-73): the brief names its repository where it can, and an overlap a refuse-level policy holds records it after the earlier assignment.
            (JsonObject routedBody, notices, _) = Sequence(model, Routed(model, goal, step, "the repositories its scope names, on a work branch, named without machine paths", "ask"), request.Repository, key, step.Order);
            assigning = FixedStepAssignment(model, goal, step.Order, request.By, routedBody);
            if (assigning is null)
            {
                return StepOrderingProblem(goal.Id, key, route);
            }

            string id = assigning.Id!;
            // From 0.9.4 (PROC-19) a decision step its role decides is asked as a decision among its paths, recorded with goal decide.
            string? paths = step.Review is null && step.Step?.Step is { Decides: true, Transition: { } transition }
                ? string.Join("; ", transition.Paths.Select(p => $"{p.Name}, to {p.Leads}"))
                : null;
            question = paths is not null
                ? $"Will you decide {key} {title}, a step of goal {goalTitle}, among its paths ({paths})? It is assigned to you as its {route.Role} (assignment {id})."
                : step.Review is FlowPosition.PendingReview review
                ? $"Will you review {review.What} at {review.Hash}, of step {step.Step!.Name} of goal {goalTitle}, before it is handed on? It is assigned to you as its {route.Role} (assignment {id}), a{(review.Requirement.Independence == "independent" ? "n" : string.Empty)} {review.Requirement.Independence} review."
                : route.State == "reserved"
                ? $"{key} {title}, a step of goal {goalTitle}, is a reserved action, {Routing.Describe(route.Reserved!)}: will you carry it? It is assigned to you as its {route.Role} (assignment {id})."
                : $"Will you carry {key} {title}, the next step of goal {goalTitle}? It is assigned to you as its {route.Role} (assignment {id}).";
            string from = step.Step is null ? $"vericairn work brief {key}" : $"assignment {id}'s brief, which pins the step's inputs, with vericairn work brief {EstateModel.BodyString(step.Order, "key") ?? step.Order.Id}";
            recommendation = paths is not null
                ? $"Decide it from assignment {id}'s brief, and record the path with its reasons and evidence: vericairn goal decide {goal.Id} --step {key} --path <path> --reason <why> --evidence <record> --by {route.Principal}. Choosing a path performs nothing reserved; goal step then takes the steps it leads to."
                : step.Review is FlowPosition.PendingReview reviewing
                ? $"Review it from assignment {id}'s brief: record a review of {reviewing.Subject.Type} {reviewing.Subject.Id} at {reviewing.Hash} with outcome pass, findings or fail. Findings send the step back to its author; fail takes its failure route."
                : route.State == "reserved"
                ? $"Carry it yourself, from {from}: no agent carries a reserved action without a grant in force, and you hold it. Record an attempt on assignment {id} when you start and a result when you stop."
                : $"Carry it: record an attempt on assignment {id} when the work starts and a result when it stops; {from} is everything it needs.";
            consequence = paths is not null
                ? $"{key} waits for your decision, and the steps after it wait with it; the goal's other steps go on."
                : step.Review is not null
                ? $"Step {step.Step!.Name} is not handed on until it is reviewed, and what depends on it waits; the goal's other steps go on."
                : route.State == "reserved"
                ? $"{key} waits until you act, and nothing reserved is done for you; the goal's other steps go on."
                : $"{key} waits with you, and no other contributor is given it; the goal's other steps go on.";
        }
        else
        {
            Routing.Candidate? first = route.Candidates.Count > 0 ? route.Candidates[0] : null;
            string because = first is { Reasons.Count: > 0 } ? first.Reasons[0] : "it can carry the step";
            question = $"No principal is available to carry {key} {title}, a step of goal {goalTitle}, as its {route.Role}{(route.Reserved is null ? string.Empty : $", a reserved action ({Routing.Describe(route.Reserved)})")}: {route.Reason}. Assign someone, or change the roster?";
            recommendation = route.Assignment is RecordEnvelope holder && first is not null
                ? $"Take the step over yourself (vericairn work takeover {holder.Id} --by <person>), or make {first.Name} available again: {because}."
                : first is null
                    ? $"Name a principal for the {route.Role} role in the roster, or in the goal's own roles, and take the step again."
                    : $"Make {first.Name} available: {because}; or name another principal for the {route.Role} role.";
            consequence = $"{key} waits; the conductor never gives it to a contributor the roster does not name, and the goal's other steps go on.";
            options = ["assign someone", "change the roster"];
        }

        var ask = new JsonObject
        {
            ["to"] = route.Principal,
            ["question"] = Clip(question, 4000),
            ["recommendation"] = Clip(recommendation, 4000),
            ["consequence"] = Clip(consequence, 2000),
            ["goal"] = goal.Id,
            ["state"] = "open",
        };
        if (options.Length > 0)
        {
            ask["options"] = new JsonArray(options.Select(o => (JsonNode)o).ToArray());
        }

        if (assigning is not null)
        {
            ask["assignment"] = assigning.Id;
        }

        var draft = new RecordDraft("ask", request.By, Element(ask), new RecordReference("work-order", step.Order.Id, null));
        RecordWritten? assigned = null;
        RecordWritten asked;
        if (assigning is null)
        {
            WriteOutcome written = WriteLocked(draft, model);
            if (!written.Ok)
            {
                return new GoalStepResponse(goal.Id, "none", "Not recorded: " + written.Problem!.Message, false, key, route.State, route.Principal, Problem: written.Problem);
            }

            asked = written.Written!;
        }
        else
        {
            // The step's list, read at its first signature: the assignment and the ask, by exact hash, in the order they are signed.
            draft = Fixed(draft, assigning.At!.Value);
            if (string.CompareOrdinal(draft.Id, assigning.Id) <= 0)
            {
                if (NextFreeStepId(model, assigning.Id!) is not string id)
                {
                    return StepOrderingProblem(goal.Id, key, route);
                }

                draft = draft with { Id = id };
            }

            ExpectPresence(request.By, [DescribeRecord(assigning, model), new("ask", SubjectKey(model, step.Order.Reference), "records a question that waits on its principal")], "the step is routed to a person");
            stepDrafts.AddRange([assigning, draft]);
            (AuthoredRecord? assignment, Problem? refusal) = AuthorLocked(SessionDraft(assigning), model);
            if (assignment is null)
            {
                return StepAuthoringProblem(goal.Id, refusal!, key, route);
            }

            (AuthoredRecord? authored, refusal) = AuthorLocked(SessionDraft(draft), model);
            if (authored is null)
            {
                return StepAuthoringProblem(goal.Id, refusal!, key, route);
            }

            (IReadOnlyList<RecordWritten> stored, Problem? problem) = StoreTogetherLocked([assignment, authored], $"routing's assignment of {(step.Step is null ? "work order" : "step")} {key} to {PrincipalName(model, route.Principal)} and the ask that gives it to them", step.Order.Id);
            if (problem is not null)
            {
                assigned = stored.Count > 0 ? stored[0] : null;
                string what = assigned is null
                    ? "Nothing was recorded."
                    : $"Routing's assignment {assigned.Id} was stored and its ask was not: the assignment holds nothing of its step without its ask, routing takes the step again, and this machine reports the batch as a reconcile task (batch.incomplete).";
                return new GoalStepResponse(goal.Id, "none", $"{problem.Message} {what}", false, key, route.State, route.Principal, assigned, Problem: problem);
            }

            assigned = stored[0];
            asked = stored[1];
        }

        string whom = PrincipalName(model, route.Principal);
        string said = route.State switch
        {
            "person" when step.Review is not null => $"{key} is routed to a person: the review is assigned to {whom} (assignment {assigned!.Id}) and asked of them (ask {asked.Id}).",
            "reserved" => $"{key} is a reserved action: it is assigned to {whom}, who holds it (assignment {assigned!.Id}), and asked of them (ask {asked.Id}).",
            "person" => $"{key} is routed to a person: it is assigned to {whom} (assignment {assigned!.Id}) and asked of them (ask {asked.Id}).",
            _ => $"No principal is available for {key}: {whom} is asked to assign someone or change the roster (ask {asked.Id}); it is given to no one else.",
        };
        return new GoalStepResponse(goal.Id, "ask", $"{said} {route.Reason}. Waiting answers nothing: the ask is answered by a decision of {whom}.", true, key, route.State, route.Principal, assigned, asked)
        {
            Notices = notices.Count > 0 ? notices : null,
        };
    }

    /// <summary>
    /// Records a rule's decision, or a missed deadline's default, as the run derives it (from 0.9.4, PROC-19; design/flow.md § 5): a
    /// flow-decision observation of the goal's exact revision naming the step, the path, the rule that matched and each record it read by id
    /// and hash, signed by who takes the step; or, under a rule then the role, the round's kind when no rule held, after which the role
    /// decides. The position reads it from then on, its rules evaluated again only over the records it
    /// names, so no later record changes it; nothing is dispatched.
    /// </summary>
    private GoalStepResponse RuleStep(EstateModel model, RecordEnvelope goal, Taken step, GoalStepRequest request)
    {
        FlowPosition.StepInstance instance = step.Step!;
        // A single write, and an observation is outside § 10's allow-list: it is in no presence session's list and keeps its own check (ID-16).
        var draft = new RecordDraft("observation", request.By, Element(FlowDecisions.RuleBody(instance)), new RecordReference(goal.Type, goal.Id, goal.ComputedHash));
        WriteOutcome written = WriteLocked(draft, model);
        if (!written.Ok)
        {
            return new GoalStepResponse(goal.Id, "none", "Not recorded: " + written.Problem!.Message, false, step.Key, step.Route.State, null, Problem: written.Problem);
        }

        FlowPosition.StepDecision decision = instance.Decision!;
        if (decision.Rule == "none")
        {
            return new GoalStepResponse(goal.Id, "decided", $"{step.Key}'s round is its role's: no rule held as the records stood at {RecordParser.FormatTimestamp(decision.At ?? decision.Since)}, recorded in observation {written.Written!.Id}; goal step routes the step to its role next. Nothing was dispatched.",
                true, step.Key, step.Route.State, null) { Decision = written.Written };
        }

        return new GoalStepResponse(goal.Id, "decided", $"{step.Key} is decided by {(decision.Decider == "deadline" ? "its deadline's default" : decision.Rule == "default" ? "its rule's default" : "its rule " + decision.Rule)}: path {string.Join(", ", decision.Paths)}, recorded in observation {written.Written!.Id}; goal step takes the path next. Nothing was dispatched.",
            true, step.Key, step.Route.State, null) { Decision = written.Written };
    }

    /// <summary>
    /// Records the ask that required attention becomes (design/flow.md §§ 7 and 8): to who decides for the goal, its sponsor, about the
    /// record that raised it, with the recommendation its kind calls for; no assignment, and nothing is dispatched. Only what depends
    /// on a step's attention waits; the run's own attention holds every dispatch until the ask is answered.
    /// </summary>
    private GoalStepResponse AttentionAsk(EstateModel model, RecordEnvelope goal, Taken step, GoalStepRequest request)
    {
        FlowPosition.Attention attention = step.Attention!;
        NextEligible.Route route = step.Route;
        string key = step.Key;
        if (route.Principal is null)
        {
            return StepProblem(goal.Id, "refused", $"{key} raises required attention ({attention.Summary}), and the estate names no one who decides for goal {goal.Id}: it has no charter operator. Nothing was recorded.", key, route);
        }

        string goalTitle = EstateModel.BodyString(goal, "title") ?? goal.Id;
        bool run = step.Step is null;
        string holder = step.Step?.Assignment is RecordEnvelope held ? $"vericairn work takeover {held.Id} --by <person>" : "vericairn work takeover <assignment> --by <person>";
        string recommendation = attention.Kind switch
        {
            "uncertain" => $"Reconcile it by reading the outside state first: revise the result once each effect is settled, or reconcile the run under its original identity; nothing is retried before then. Then take the step again, or take it over yourself ({holder}).",
            "failed" => $"Read the failure, then decide: take the step over yourself ({holder}), revise the goal for another route, which needs a fresh activation, or end the goal. Answering this ask records the decision; it carries nothing out.",
            "exhausted" => $"Read its attempts, then decide: take the step over yourself ({holder}), or revise the goal with more attempts per step, which needs a fresh activation; no further run of it starts on its own.",
            "consecutive-failures" => "Read the failed steps, then decide: answer this ask to let the run go on, revise the goal, or end it.",
            "missed" => "Read why it was not taken by its deadline, then decide: answer this ask to have it run once, late, revise the goal for another timing, which needs a fresh activation, or end the goal.",
            _ => "End the goal as impossible, or revise it; answering this ask lets the run go on.",
        };
        var ask = new JsonObject
        {
            ["to"] = route.Principal,
            ["question"] = Clip($"{NextEligible.AttentionQuestion}{goalTitle}{(run ? string.Empty : $", step {key}")}: {attention.Summary}. How does the run go on?", 4000),
            ["recommendation"] = Clip(recommendation, 4000),
            ["consequence"] = Clip(run ? "Nothing more of the run is dispatched until this ask is answered." : $"{key} waits, and only what depends on it waits; the run's other steps go on.", 2000),
            ["goal"] = goal.Id,
            ["state"] = "open",
        };
        RecordEnvelope trigger = attention.Trigger;
        WriteOutcome written = WriteLocked(new RecordDraft("ask", request.By, Element(ask), new RecordReference(trigger.Type, trigger.Id, trigger.ComputedHash)), model);
        if (!written.Ok)
        {
            return new GoalStepResponse(goal.Id, "none", "Not recorded: " + written.Problem!.Message, false, key, route.State, route.Principal, Problem: written.Problem);
        }

        string whom = PrincipalName(model, route.Principal);
        return new GoalStepResponse(goal.Id, "ask", $"{(run ? "The run" : key)} raises required attention ({attention.Kind}): {attention.Summary}. {whom} is asked (ask {written.Written!.Id}), about {trigger.Type} {trigger.Id}; nothing was dispatched. Waiting answers nothing: the ask is answered by a decision of {whom}.",
            true, key, route.State, route.Principal, null, written.Written);
    }

    /// <summary>
    /// The assignment routing writes for the principal it chose: a brief from the work order, the goal and the route, with no machine
    /// path, marked with the record it is stored together with (run or ask), without which it holds nothing of its step.
    /// </summary>
    private static JsonObject RoutedAssignment(EstateModel model, RecordEnvelope goal, RecordEnvelope order, NextEligible.Route route, string workspace, string routedWith)
    {
        string key = EstateModel.BodyString(order, "key") ?? order.Id;
        // Every brief carries the reserved effects, a reserved step's too; the grant that lets a principal other than an operator carry
        // the step's own reserved action is named apart, so the brief says exactly what it covers.
        List<string> constraints = Strings(goal.Body, "constraints");
        constraints.Add(ReservedEffects);
        if (route.Reserved is string action && route.Principal is string carrier && !model.HasRole(carrier, Roles.Operator) && Routing.Grant(model, carrier, action, DateTimeOffset.UtcNow) is RecordEnvelope grant)
        {
            string until = EstateModel.BodyString(grant, "expires") is string expires ? $" until {expires}" : string.Empty;
            constraints.Add($"no {action} except under grant {grant.Id}, which gives it to {Routing.NameOf(model, carrier)}{until}");
        }

        List<string> scope = Strings(order.Body, "scope");
        List<string> deliverables = Strings(order.Body, "deliverables");
        string granted = string.Join(", ", Caps.Granted(goal.Body.TryGetProperty("budget", out JsonElement budget) ? budget : default).Where(g => g.Cap is not null).Select(g => $"{g.Unit} {g.Cap}"));
        var brief = new JsonObject
        {
            ["outcome"] = Clip($"{key} {EstateModel.BodyString(order, "title")}, until its exit question is answered yes: {EstateModel.BodyString(order, "exitQuestion")}", 4000),
            ["sources"] = new JsonArray(
                new JsonObject { ["type"] = "work-order", ["id"] = order.Id, ["hash"] = order.ComputedHash },
                new JsonObject { ["type"] = "goal", ["id"] = goal.Id, ["hash"] = goal.ComputedHash }),
            ["permittedChanges"] = new JsonArray(scope.Select(s => (JsonNode)Clip(s, 2000)).ToArray()),
            ["prohibitedEffects"] = new JsonArray(constraints.Select(c => (JsonNode)Clip(c, 2000)).ToArray()),
            ["workspace"] = new JsonArray(Clip(workspace, 500)),
            ["limits"] = new JsonArray(Clip($"within the budget goal {goal.Id} grants: {granted}", 2000)),
            ["expectedOutputs"] = new JsonArray(deliverables.Select(d => (JsonNode)Clip(d, 2000)).ToArray()),
            ["reviewCriteria"] = new JsonArray(Clip($"The exit question is answered yes: {EstateModel.BodyString(order, "exitQuestion")}", 2000)),
            ["recovery"] = $"Record an attempt when the work starts and a result when it stops; whoever continues starts from vericairn work brief {key}, never from a conversation.",
        };
        return new JsonObject { ["contributor"] = route.Principal, ["brief"] = brief, ["note"] = Clip($"Routed by roster ({route.Role}, from {route.Source.Description}): {route.Reason}.", 4000), ["routedWith"] = routedWith };
    }

    /// <summary>The reserved effects every routed brief prohibits (design/goals.md § 6, step 1), unless a grant in force covers one.</summary>
    private const string ReservedEffects = "nothing reserved to the operator (publication, spending, credentials, DNS, destructive operations, material product changes, milestone and release acceptance) unless a grant in force covers it";

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private static GoalStepResponse StepProblem(string goal, string code, string message, string? key = null, NextEligible.Route? route = null) =>
        new(goal, "none", message, false, key, route?.State, route?.Principal, Problem: new Problem(code, message, []));

    private static GoalStepResponse StepOrderingProblem(string goal, string key, NextEligible.Route route,
        string message = "There are too few unused record identifiers to order this step after its dependencies in the current recorded second.") =>
        StepAuthoringProblem(goal, new Problem("rejected", message, [new("error", "record.id-order", goal, message)]), key, route);

    private static GoalStepResponse StepAuthoringProblem(string goal, Problem refusal, string key, NextEligible.Route route)
    {
        string message = $"Not recorded: {refusal.Message} Nothing was recorded.";
        return new(goal, "none", message, false, key, route.State, route.Principal, Problem: refusal with { Message = message });
    }

    private static TakeoverResponse TakeoverProblem(string code, string message) => new(message, false, Problem: new Problem(code, message, []));

    /// <summary>
    /// What this machine offers routing now: the launchers its registry holds with the harness each starts, the device keys its stores
    /// hold, and the custody guard for an unattended run of a goal by an agent as the operating-system user this runtime runs as.
    /// </summary>
    private Routing.Machine Machine(EstateModel model)
    {
        IReadOnlyList<IDeviceKeyStore> stores = DeviceKeyStores.All();
        var held = new Dictionary<string, bool>(StringComparer.Ordinal);
        return new Routing.Machine(
            Providers.Launchers.Select(l => (l.Launcher, l.Harness)).ToList(),
            identity => held.TryGetValue(identity, out bool known) ? known : held[identity] = stores.Any(s => s.Has(identity)),
            (goal, agent) => CustodyGuard.Refusals(model, CustodyGuard.Guarded(model, goal, agent), stores, Environment.UserName),
            FlowClock.GetUtcNow())
        {
            // From 0.9.4 (GOAL-11): the live sessions registered here, for the session route.
            Sessions = LiveSessions(model),
        };
    }
}
