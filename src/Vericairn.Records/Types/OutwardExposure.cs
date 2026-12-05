// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

internal static class OutwardExposure
{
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
