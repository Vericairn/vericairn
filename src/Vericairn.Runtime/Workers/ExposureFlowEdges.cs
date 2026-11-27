// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;

namespace Vericairn.Runtime.Workers;

/// <summary>Input edges carried by a flow's derived position, including the decision that led back to a step.</summary>
internal sealed class ExposureFlowEdges(EstateModel model)
{
    private readonly Dictionary<string, FlowPosition.Position> positions = new(StringComparer.Ordinal);

    internal IEnumerable<RecordReference> Inputs(RecordEnvelope record, RecordEnvelope? routedGoal)
    {
        if (FlowDecisions.Of(record) is { } decision)
            foreach (RecordReference evidence in decision.Evidence) yield return evidence;

        if (ProgressExposure.RetainedRecord(model, record) is { } progress) yield return progress;

        if (record.Type != "assignment" || FlowRuns.StepOf(record) is not { } reference) yield break;
        RecordEnvelope? goal = WorkView.OrderOfAssignment(model, record) is { } order
            ? FlowRuns.RunOf(model, order, record) : null;
        goal ??= routedGoal is not null && FlowRuns.IsRun(routedGoal) ? routedGoal : null;
        if (goal is null) yield break;

        FlowPosition.Position position = Position(goal);
        FlowPosition.StepInstance? instance = position.Find(reference);
        if (position.TransitionInputs.TryGetValue(reference.Work, out RecordEnvelope[]? selected))
            foreach (RecordEnvelope input in selected)
                if (instance?.Inputs.Any(projection => projection.Projection == "path" && projection.Projected is not null && projection.Carrier?.Id == input.Id) != true)
                    yield return input.Reference;

        if (position.Flow?.Step(reference.Key) is not { } consumer) yield break;
        foreach (FlowInput input in consumer.Inputs.Where(input => input.Step is not null && input.Projection is null))
        {
            if (position.Flow.Step(input.Step) is not { Kind: "flow" } producer) continue;
            FlowPosition.StepInstance? composed = position.Find(new FlowRuns.StepRef(producer.Key, producer.Each is null ? null : reference.Instance));
            if (composed is null) continue;
            // A sub-run is proposed by a person in this build. Follow the exact records satisfying the composed step's
            // completion and outputs, never an unrelated goal with the same template.
            IEnumerable<RecordReference> sources = composed.Done.SelectMany(check => check.Verdict.Read)
                .Concat(composed.Outputs.Where(output => output.Name == input.Output).Select(output => output.Carrier.Reference));
            foreach (RecordReference source in sources)
            {
                yield return source;
                if (ComposedGoal(goal, producer, source) is not { } child) continue;
                yield return child.Reference;
                foreach (FlowPosition.Output output in Position(child).Steps.SelectMany(step => step.Outputs))
                    yield return output.Carrier.Reference;
            }
        }
    }

    private FlowPosition.Position Position(RecordEnvelope goal)
    {
        if (!positions.TryGetValue(goal.Id, out FlowPosition.Position? position))
        {
            position = FlowPosition.Derive(model, goal, FlowStops.RecordedTime(model), deliver: false, includeTransitionInputs: true);
            positions.Add(goal.Id, position);
        }
        return position;
    }

    private RecordEnvelope? ComposedGoal(RecordEnvelope parent, FlowStep producer, RecordReference exact)
    {
        if (!model.ById.TryGetValue(exact.Id, out RecordEnvelope? source) || source.ComputedHash != exact.Hash) return null;
        RecordEnvelope? child = source.Type == "goal" ? source : source.Subject is { Type: "goal", Hash: not null } subject
            && model.ById.TryGetValue(subject.Id, out RecordEnvelope? pinned) && pinned.ComputedHash == subject.Hash ? pinned : null;
        if (child is null || model.Chain(parent).Contains(child.Id) || FlowRuns.Pin(child) is not { } pin) return null;
        var declared = RunExposure.Child(producer.Element, "flow");
        return pin.Id == RunExposure.Text(declared, "id") && pin.Version == RunExposure.Text(declared, "version")
            && pin.Hash == RunExposure.Text(declared, "hash") ? child : null;
    }
}
