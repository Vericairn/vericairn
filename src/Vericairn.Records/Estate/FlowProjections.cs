// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>The closed set of runtime-produced hand-offs. Their values never carry authority or context pins.</summary>
internal static class FlowProjections
{
    internal static readonly string[] Forms = ["path", "outcome", "disposition", "measure"];
    internal const int MaxMeasures = 8;

    internal static JsonObject? Of(FlowInput input, FlowPosition.StepInstance? producer, RecordEnvelope carrier)
    {
        JsonObject? value = input.Projection switch
        {
            "path" => Path(producer),
            "outcome" => Outcome(input, carrier),
            "disposition" => Disposition(carrier),
            "measure" => Measure(input.Measures, carrier),
            _ => null,
        };
        if (value is not null) value["form"] = input.Projection;
        return value;
    }

    private static JsonObject? Path(FlowPosition.StepInstance? producer) =>
        producer is { Decision: { State: "taken", Paths: [string path] }, Step.Transition: { } transition }
            && transition.Paths.Any(declared => declared.Name == path) ? new JsonObject { ["path"] = path } : null;

    private static JsonObject? Outcome(FlowInput input, RecordEnvelope carrier) =>
        carrier is { Type: "verification", Subject.Hash: string hash } && ContentHash.IsValid(hash)
            && EstateModel.BodyString(carrier, "outcome") is string outcome && VerificationType.Outcomes.Contains(outcome) ?
            new JsonObject { ["name"] = input.Output, ["outcome"] = outcome, ["subjectHash"] = hash } : null;

    private static JsonObject? Disposition(RecordEnvelope carrier)
    {
        if (carrier.Type != "observation" || EstateModel.BodyString(carrier, "kind") != SecurityReportRules.TriageKind) return null;
        string? disposition = TJson.Text(TJson.Object(carrier.Body, "facts"), "disposition");
        return disposition is not null && SecurityReportRules.Dispositions.Contains(disposition)
            ? new JsonObject { ["disposition"] = disposition, ["observation"] = carrier.Id, ["observationHash"] = carrier.ComputedHash }
            : null;
    }

    private static JsonObject? Measure(IReadOnlyList<FlowMeasure> measures, RecordEnvelope carrier)
    {
        if (measures.Count is < 1 or > MaxMeasures || carrier.Type != "observation") return null;
        JsonElement facts = TJson.Object(carrier.Body, "facts");
        if (facts.ValueKind != JsonValueKind.Object) return null;
        var values = new JsonObject();
        foreach (FlowMeasure measure in measures)
        {
            if (!facts.TryGetProperty(measure.Field, out JsonElement value) || value.ValueKind != JsonValueKind.Number
                || !value.TryGetInt64(out long number) || number < measure.Minimum || number > measure.Maximum || values.ContainsKey(measure.Field))
                return null;
            values[measure.Field] = number;
        }
        return new JsonObject { ["values"] = values, ["contentHash"] = carrier.ComputedHash };
    }
}
