// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // A new list from a reading step contributes its length, never the names it chose. Record the
    // runtime's names once, before signing, so current readers and upgraded readers use the same names.
    private JsonElement GoalInstanceNames(EstateModel model, RecordEnvelope candidate, RecordEnvelope? previous)
    {
        if (candidate.Format < 3 || McpRun(model) is not { } producer || producer.Principal != candidate.By
            || FlowRuns.Resolve(model, candidate).Flow is not { } flow)
            return candidate.Body;

        JsonElement exposure = RunExposure.Child(RunExposure.Child(producer.Intent.Body, "execution"), "exposure");
        if (!ExposureOrigins.Counted(exposure, "reads")
            && !ObservedMcpWrites.HasRead(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, producer.Id)))
            return candidate.Body;

        JsonObject body = JsonNode.Parse(candidate.Body.GetRawText())!.AsObject();
        if (body["plan"]?["flow"]?["subject"] is not JsonObject subject) return candidate.Body;
        foreach (string field in flow.Steps.Select(step => step.Each).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (subject[field] is not JsonArray list) continue;
            string[] names = list.OfType<JsonValue>()
                .Select(value => value.TryGetValue(out string? text) ? text : null).OfType<string>().ToArray();
            // Leave malformed fields to the ordinary validator.
            if (names.Length != list.Count || names.Any(name => name.Length > 100 || !Patterns.Slug.IsMatch(name))
                || names.Distinct(StringComparer.Ordinal).Count() != list.Count)
                continue;
            HashSet<string> existing = previous is null ? [] : FlowRuns.Items(model, previous, field).ToHashSet(StringComparer.Ordinal);
            int ordinal = 0;
            for (int index = 0; index < names.Length; index++)
            {
                if (existing.Contains(names[index])) continue;
                string name;
                do { name = "item-" + (++ordinal).ToString(CultureInfo.InvariantCulture); }
                while (existing.Contains(name));
                list[index] = name;
            }
        }
        return Element(body);
    }
}
