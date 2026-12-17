// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private NextResponse WithRunCards(EstateModel model, RecordEnvelope goal, string text, string routes, AgentRuns.Ledger ledger,
        IEnumerable<Taken> steps, string? exposureStep, int exposureOffset, JsonArray? overlaps = null)
    {
        JsonObject json = JsonNode.Parse(routes)!.AsObject();
        if (overlaps is { Count: > 0 }) json["overlaps"] = overlaps;
        if (McpActive) return new NextResponse(text, Element(json));

        HashSet<string>? activeReading = null;
        var cards = new JsonArray();
        Lazy<RecordEnvelope?> estateRepository = runAdmission.PreviewEstateRepository(model);
        var check = new GoalStepRequest(EstateModel.BodyString(goal, "sponsor") ?? goal.By) { Check = true };
        if (exposureStep is null)
        {
            foreach (Taken step in steps) cards.Add(Preview(step, null));
            var shown = new HashSet<string?>(StringComparer.Ordinal);
            foreach (AgentRuns.Run run in ledger.Runs.Reverse())
            {
                string? key = CardStep(model, run);
                if (shown.Add(key)) cards.Add(Recorded(run, key, null));
            }
        }
        else
        {
            // A run id selects that exact historical card. A step key selects its preview, then falls back to its latest run.
            AgentRuns.Run? run = ledger.Runs.LastOrDefault(candidate => candidate.Id == exposureStep);
            Taken? step = run is null ? steps.FirstOrDefault(candidate => candidate.Key == exposureStep) : null;
            run ??= step is null ? ledger.Runs.LastOrDefault(candidate => CardStep(model, candidate) == exposureStep) : null;
            if (step is not null) cards.Add(Preview(step, exposureOffset));
            else if (run is not null) cards.Add(Recorded(run, CardStep(model, run), exposureOffset));

            if (cards.Count != 0 && cards[0] is JsonObject selected && selected["exposure"] is JsonObject selectedExposure)
            {
                JsonElement exposure = Element(selectedExposure);
                text = $"Exposure for {exposureStep}\n" + string.Join('\n', RunExposurePresentation.Facts(exposure)) + "\n";
                if (RunExposure.Child(exposure, "nextFactOffset") is { ValueKind: JsonValueKind.Number } next)
                    text += $"Next page: goal next {goal.Id} --exposure-step {exposureStep} --exposure-offset {next.GetInt32()}\n";
            }
            else
            {
                text = $"No exposure facts are available for {exposureStep} in goal {goal.Id}.\n";
            }
        }

        if (cards.Count > 0) json["runCards"] = cards;
        return new NextResponse(text, Element(json));

        JsonObject Preview(Taken step, int? offset)
        {
            StepInspection inspection = InspectStep(model, goal, check, step, includeBasis: false, preview: true, previewOffset: offset, previewEstateRepository: estateRepository);
            string state = step.Route.State;
            FlowStep? routedStep = step.Step?.Step ?? step.Standing?.Step;
            Problem? pathProblem = state == "agent" && routedStep is not null
                ? StepPathProblem(model, goal, step, routedStep, out _) : null;
            Problem? problem = pathProblem ?? inspection.Problem;
            JsonObject? exposure = inspection.Exposure is { } inspected ? JsonNode.Parse(inspected.GetRawText())!.AsObject() : null;
            if (pathProblem is not null && exposure is not null) exposure["verdict"] = pathProblem.Code;
            else if (state is not ("person" or "agent") && exposure is not null) exposure["verdict"] = state;
            return new JsonObject
            {
                ["step"] = step.Key, ["title"] = step.Title, ["state"] = state,
                ["reason"] = problem?.Message ?? step.Route.Reason, ["exposure"] = exposure,
            };
        }

        JsonNode? Recorded(AgentRuns.Run run, string? key, int? offset)
        {
            activeReading ??= runAdmission.Origins(model).OpenReadingRuns(_ => false).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            RunExposureRow recorded = RunExposureStatus.Of(run);
            return JsonSerializer.SerializeToNode(new
            {
                step = key, run = run.Id, state = run.Status, recorded.Machine, openReading = activeReading.Contains(run.Id),
                exposure = RunExposureCard.Recorded(recorded.Exposure, offset), recorded.Signals,
            }, ProtocolJson.Options);
        }
    }

    private static string? CardStep(EstateModel model, AgentRuns.Run run)
    {
        if (run.Assignment is not { } id || !model.ById.TryGetValue(id, out RecordEnvelope? assignment)) return null;
        return StandingAgents.KeyOf(assignment) ?? FlowRuns.StepOf(assignment)?.ToString()
            ?? (WorkView.OrderOfAssignment(model, assignment) is { } order ? EstateModel.BodyString(order, "key") : null);
    }

    private static IEnumerable<Taken> GoalCardSteps(NextEligible.GoalRoutes routes) =>
        routes.Status != "active" ? [] : routes.Steps.Where(step => step.Route is { State: "agent" or "person" or "reserved" }).Select(step =>
        {
            string key = EstateModel.BodyString(step.Order, "key") ?? step.Order.Id;
            return new Taken(step.Order, key, EstateModel.BodyString(step.Order, "title") ?? key, step.Route!);
        });

    private static IEnumerable<Taken> FlowCardSteps(NextEligible.FlowRunRoutes routes) =>
        routes.Status != "active" || routes.Held || routes.Position.Work is not { } order ? [] : routes.Steps.Where(step => step.Dispatches)
            .Select(step => new Taken(order, step.Name, step.Step.Step.Title, step.Route!, routes.Position, step.Step, step.Review, step.Attention));

    private static IEnumerable<Taken> StandingCardSteps(NextEligible.StandingRoutes routes) =>
        routes.Failure is not null || routes.Agent.Order is not { } order ? [] : routes.Occurrences
            .Where(step => step.Route is { State: "agent" or "person" or "reserved" })
            .Select(step => new Taken(order, step.Occurrence.Occurrence.Key, step.Occurrence.Occurrence.Summary, step.Route!)
            { Standing = routes.Agent, Occurrence = step.Occurrence.Occurrence });
}
