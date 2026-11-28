// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private RecordDraft WithGoalInstanceNames(EstateModel model, RecordDraft draft, bool fromRun)
    {
        if (draft.Type != "goal") return draft;

        DateTimeOffset at = draft.At ?? FlowClock.GetUtcNow();
        var proposal = new RecordEnvelope(draft.Type, draft.Id ?? Ulid.NewUlid(at).Value, RecordParser.FormatTimestamp(at),
            draft.By, draft.Subject, draft.Supersedes, draft.Body, string.Empty, string.Empty, [],
            draft.Format ?? model.Manifest?.RecordFormat ?? RecordFormats.Current);
        return draft with { Body = GoalInstanceNames(model, proposal, fromRun) };
    }

    // Sessions, runs and unbound agents supply instance counts. Keep existing names when a proposal revises a signed goal.
    private JsonElement GoalInstanceNames(EstateModel model, RecordEnvelope candidate, bool fromRun)
    {
        bool agent = model.CurrentPrincipal(candidate.By) is { } principal && EstateModel.BodyString(principal, "kind") == "agent";
        if (candidate.Format < 3 || !(McpActive || agent || fromRun || RunEnvironment.IsRunProcess)
            || FlowRuns.Resolve(model, candidate).Flow is not { } flow)
            return candidate.Body;

        RecordEnvelope? previous = candidate.Supersedes is { } id && model.ById.TryGetValue(id, out RecordEnvelope? record)
            && record.Type == "goal" ? record : null;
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
