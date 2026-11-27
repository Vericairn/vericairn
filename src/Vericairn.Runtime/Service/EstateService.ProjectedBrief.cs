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
    // Work context normally includes the work order's other results and their reasons. A projected hand-off uses a different
    // frame: the carrying assignment, explicit unprojected sources, and only the typed values for its projected inputs.
    private BriefResponse ProjectedBrief(EstateModel model, IReadOnlyList<RecordFile> files, RecordEnvelope order, RecordEnvelope assignment,
        RecordEnvelope goal, FlowRuns.StepRef step, long? maxBytes, CommunicationProfile? profile, JsonObject? promptUse, bool checkBatches,
        IReadOnlyList<string>? searches)
    {
        if (McpActive && McpRun(model)?.Assignment != assignment.Id)
            return Refused("mcp.exposure", "mcp.exposure: The projected brief is available to its bound run.");

        if (model.Findings.HasErrors || checkBatches && InterruptedBatches(model).Count > 0)
            return Refused("incomplete-context", "Restore or reconcile the missing or invalid records before assembling the projected brief.");
        if (searches is { Count: > 0 })
            return Refused("mcp.exposure", "A projected brief takes explicit inputs and does not include estate searches.");
        if (CurrentProjections(model, goal, step, FlowClock.GetUtcNow()) is not { } projections)
            return Refused("incomplete-context", "The step could not establish every declared typed projection.");

        var originals = new List<ContextAssembly.Source>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, RecordFile> byPath = files.ToDictionary(file => file.Path, StringComparer.Ordinal);
        if (!Add(order) || !Add(assignment) || !Add(goal))
            return Refused("incomplete-context", "An exact carrying record is unavailable for the projected brief.");
        foreach (RecordReference pin in RunExposure.References(assignment.Body))
        {
            if (model.ById.TryGetValue(pin.Id, out RecordEnvelope? source) && source.Type == pin.Type &&
                (pin.Hash is null || pin.Hash == source.ComputedHash) && Add(source)) continue;
            return Refused("incomplete-context", "An explicit record source is unavailable for the projected brief.");
        }

        JsonObject basis = ContextSelection.Basis(model, "The exact carrying records and explicitly pinned inputs, with runtime-derived typed projections.", order);
        basis["projections"] = projections.DeepClone();
        if (promptUse is not null) basis["promptUse"] = promptUse.DeepClone();
        JsonElement brief = assignment.Body.GetProperty("brief");
        string lead = "Assignment brief\n" + JsonSerializer.Serialize(brief, ProtocolJson.Options)
            + "\nTyped inputs\n" + JsonSerializer.Serialize(projections, ProtocolJson.Options) + "\n";
        if (promptUse is not null) lead += SavedPrompts.Addendum(Element(promptUse));
        ContextResponse response = ContextAssembly.Select(basis, originals, lead, maxBytes, fullSelectedScope: true);
        if (response.Package is not { } package) return new BriefResponse(response.Text, Element(new JsonObject()), Problem: response.Problem);
        (string text, ContextTextMeasurement measured) = ContextRendering.Render(profile is null ? lead : CommunicationPresentation.Brief(lead, profile), package);
        ContextPackage machine = ContextAccounting.Measure(new JsonObject
        {
            ["brief"] = JsonNode.Parse(brief.GetRawText()),
            ["projections"] = projections,
            ["context"] = JsonSerializer.SerializeToNode(package, ProtocolJson.Options),
        }, null);
        return new BriefResponse(text, machine.Payload, measured,
            JsonMeasurement: new ContextTextMeasurement(machine.Hash, machine.Bytes, "exact canonical pretty UTF-8 of the projected brief"));

        bool Add(RecordEnvelope source)
        {
            if (!seen.Add(source.Id)) return true;
            if (!byPath.TryGetValue(source.ExpectedPath, out RecordFile? file) || McpWithholds(model, source)) return false;
            originals.Add(ContextAssembly.Record(source, file, true, "exact source of the assigned step"));
            return true;
        }
    }

    internal static JsonObject? CurrentProjections(EstateModel model, RecordEnvelope goal, FlowRuns.StepRef step, DateTimeOffset at)
    {
        FlowPosition.StepInstance? instance = FlowPosition.Derive(model, goal, at, deliver: false).Steps
            .SingleOrDefault(candidate => candidate.Ref == step);
        if (instance is null) return null;
        var values = new JsonObject();
        foreach (FlowPosition.Input input in instance.Inputs.Where(input => input.Projection is not null))
        {
            if (input.Projected is null) return null;
            values[input.Name] = input.Projected.DeepClone();
        }
        return values;
    }

    private static BriefResponse Refused(string code, string message) =>
        new(message, Element(new JsonObject()), Problem: new Problem(code, message, []));
}
