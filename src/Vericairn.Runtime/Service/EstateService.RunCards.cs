// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private JsonElement WithRunCards(EstateModel model, RecordEnvelope goal, string routes, AgentRuns.Ledger ledger,
        IEnumerable<Taken> steps, JsonArray? overlaps = null)
    {
        JsonObject json = JsonNode.Parse(routes)!.AsObject();
        if (overlaps is { Count: > 0 }) json["overlaps"] = overlaps;
        if (McpActive) return Element(json);

        var cards = new JsonArray();
        // The workspace has no dispatch parameters. A launched route therefore shows unknown workspace facts
        // until a repository and configuration are supplied to the full goal step check.
        var check = new GoalStepRequest(EstateModel.BodyString(goal, "sponsor") ?? goal.By) { Check = true };
        foreach (Taken step in steps)
        {
            StepInspection inspection = InspectStep(model, goal, check, step, includeBasis: false, preview: true);
            JsonElement? exposure = inspection.Exposure;
            string state = step.Route.State;
            Problem? problem = inspection.Problem;
            if (state == "agent" && step.Step is { } instance)
                problem = StepPathProblem(model, goal, step, instance, out _) ?? problem;
            if (exposure is { } inspected)
            {
                JsonObject report = JsonNode.Parse(inspected.GetRawText())!.AsObject();
                if (problem is not null) report["verdict"] = problem.Code;
                else if (state is not ("person" or "agent")) report["verdict"] = state;
                exposure = Element(report);
            }

            string reason = problem?.Message ?? step.Route.Reason;
            if (state == "agent" && step.Route.Session is null)
                reason += " Run goal step --check with the intended repository and configuration for the complete preflight.";
            cards.Add(JsonSerializer.SerializeToNode(new { step = step.Key, step.Title, state, reason, exposure }, ProtocolJson.Options));
        }

        foreach (AgentRuns.Run run in ledger.Runs)
        {
            RecordEnvelope? assignment = run.Assignment is { } id ? model.ById.GetValueOrDefault(id) : null;
            string? step = assignment is null ? null : StandingAgents.KeyOf(assignment)
                ?? FlowRuns.StepOf(assignment)?.ToString() ?? (WorkView.OrderOfAssignment(model, assignment) is { } order ? EstateModel.BodyString(order, "key") : null);
            RunExposureRow recorded = RunExposureStatus.Of(run);
            cards.Add(JsonSerializer.SerializeToNode(new
            {
                step, run = run.Id, state = run.Status, recorded.Exposure, recorded.Signals,
            }, ProtocolJson.Options));
        }

        if (cards.Count > 0) json["runCards"] = cards;
        return Element(json);
    }

    private static IEnumerable<Taken> GoalCardSteps(NextEligible.GoalRoutes routes) =>
        routes.Steps.Select(step =>
        {
            string key = EstateModel.BodyString(step.Order, "key") ?? step.Order.Id;
            return new Taken(step.Order, key, EstateModel.BodyString(step.Order, "title") ?? key,
                step.Route ?? HeldCardRoute(Routing.RoleOf(step.Order), step.Status, $"The work order is {step.Status}.", step.Assignment));
        });

    private static IEnumerable<Taken> FlowCardSteps(NextEligible.FlowRunRoutes routes) =>
        routes.Position.Work is not { } order ? [] : routes.Steps.Select(step =>
            new Taken(order, step.Name, step.Step.Step.Title,
                step.Route ?? HeldCardRoute(step.Step.Step.Role, step.Step.State, string.Join(" ", step.Step.Reasons), step.Step.Assignment),
                routes.Position, step.Step, step.Review, step.Attention));

    private static IEnumerable<Taken> StandingCardSteps(NextEligible.StandingRoutes routes) =>
        routes.Agent.Order is not { } order ? [] : routes.Occurrences.Select(step =>
            new Taken(order, step.Occurrence.Occurrence.Key, step.Occurrence.Occurrence.Summary,
                step.Route ?? HeldCardRoute(routes.Agent.Step?.Role ?? string.Empty, step.Occurrence.State, "This occurrence has no current route.", step.Occurrence.Assignment))
            { Standing = routes.Agent, Occurrence = step.Occurrence.Occurrence });

    private static NextEligible.Route HeldCardRoute(string role, string state, string reason, RecordEnvelope? assignment) =>
        new(role, null, new Routing.Source(null, "no current route"), [], state, null, null, assignment, null, null, [], [], reason);
}
