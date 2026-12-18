// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

internal static class OutwardExposure
{
    internal const string LineageField = "effectLineage";
    internal const string ReplacesHold = "replaces-hold";
    internal const string PredecessorField = "effectPredecessor";
    internal const string PredecessorHashField = "effectPredecessorHash";

    /// <summary>
    /// The original requester of a held effect: the author of the first hold in its verified replacement lineage. Each followed link pins
    /// its counted predecessor hold by id and hash, keeps its action, provider and subject, and was written by the predecessor's author or
    /// by a person holding the operator role when it was written. A recovering operator authors and signs the replacement and its request;
    /// the requester does not change. A link that fails verification ends the walk at its own author.
    /// </summary>
    internal static string Requester(EstateModel model, RecordEnvelope operation)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(operation);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        RecordEnvelope current = operation;
        while (visited.Add(current.Id) && Pin(current, LineageField) == ReplacesHold
            && Pin(current, PredecessorField) is { } id && model.ById.TryGetValue(id, out RecordEnvelope? earlier)
            && earlier.ComputedHash == Pin(current, PredecessorHashField) && IsStop(earlier) && model.Counts(earlier)
            && EstateModel.BodyString(earlier, "action") == EstateModel.BodyString(current, "action")
            && EstateModel.BodyString(earlier, "provider") == EstateModel.BodyString(current, "provider")
            && earlier.Subject == current.Subject
            && (current.By == earlier.By
                || model.HasRoleAt(current.By, Roles.Operator, current) && GoalRules.IsPerson(model, current.By)))
            current = earlier;
        return current.By;
    }

    private static string? Pin(RecordEnvelope operation, string name) =>
        operation.Body.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object
        && target.TryGetProperty(name, out JsonElement pin) && pin.ValueKind == JsonValueKind.String ? pin.GetString() : null;

    internal static bool IsStop(RecordEnvelope operation) =>
        operation.Type == "operation" && operation.Supersedes is null
        && operation.Body.TryGetProperty("exposure", out JsonElement exposure) && exposure.ValueKind == JsonValueKind.Object
        && exposure.TryGetProperty("verdict", out JsonElement verdict) && verdict.ValueKind == JsonValueKind.String && verdict.ValueEquals("stop");

    internal static void Read(ValidationContext context)
    {
        if (!context.Body.Since(3, "exposure")) return;
        RecordEnvelope? previous = context.Find(context.Record.Supersedes);
        bool hasPrior = previous is not null && previous.Body.TryGetProperty("exposure", out _);
        BodyReader? exposure = context.Body.Nested("exposure", false);
        if (previous is not null && (exposure is null ? hasPrior
            : !hasPrior || !JsonElement.DeepEquals(previous.Body.GetProperty("exposure"), exposure.Element)))
            context.BodyError("operation.exposure", "An outward effect fixes its exposure at intent.");
        if (exposure is null) return;
        string? verdict = exposure.Enum("verdict", true, "pass", "stop");
        string? code = exposure.Enum("code", verdict == "stop", "operation.exposure", "operation.exposure-unknown", "operation.range-review");
        if (code == "operation.range-review" && EstateModel.BodyString(context.Record, "action") != "change-merge")
            context.BodyError("operation.range-review", "A repository range review holds a checked merge.");
        foreach (BodyReader fact in exposure.NestedArray("facts", true, allowEmpty: verdict == "pass") ?? [])
        {
            fact.Enum("kind", true, "holds", "reads", "sends");
            fact.Text("name", true, 120);
            fact.Text("source", true, 1000);
            fact.Enum("state", true, "present", "unknown", "absent");
            fact.Flag("unprobed", false);
            fact.NoOtherKeys();
        }
        exposure.NoOtherKeys();
        if (EstateModel.BodyString(context.Record, "action") == OperationType.AgentRun)
            context.BodyError("operation.exposure", "An agent run records its exposure in execution.");
    }
}
