// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private RecordDraft WithGoalInstanceNames(EstateModel model, RecordDraft draft, bool fromRun, string? device = null)
    {
        if (draft.Type != "goal") return draft;

        DateTimeOffset at = draft.At ?? FlowClock.GetUtcNow();
        var proposal = new RecordEnvelope(draft.Type, draft.Id ?? Ulid.NewUlid(at).Value, RecordParser.FormatTimestamp(at),
            draft.By, draft.Subject, draft.Supersedes, draft.Body, string.Empty, string.Empty, [],
            draft.Format ?? model.Manifest?.RecordFormat ?? RecordFormats.Current);
        return draft with { Body = GoalInstanceNames(model, proposal, fromRun, device) };
    }

    // An outside-derived goal supplies instance counts. The runtime assigns the new names before signing.
    private JsonElement GoalInstanceNames(EstateModel model, RecordEnvelope candidate, bool fromRun, string? device = null)
    {
        if (!HasFlowInstanceNames(candidate)) return candidate.Body;
        bool agent = model.CurrentPrincipal(candidate.By) is { } principal && EstateModel.BodyString(principal, "kind") == "agent";
        if (McpActive || agent || fromRun || RunEnvironment.IsRunProcess) return OrdinalGoalInstanceNames(model, candidate);

        if (device is null && requestDevice.Value is { Closed: false, Signing: not null } requesting) device = requesting.Device;
        if (device is null)
        {
            var draft = new RecordDraft(candidate.Type, candidate.By, candidate.Body, candidate.Subject, candidate.Supersedes);
            if (ResolveSigner(model, draft, out var signer) is null) device = signer?.DeviceId;
        }
        return device is not null && runAdmission.Origins(model).AtWrite(candidate, [device]).Any(evidence => evidence.Reads)
            ? OrdinalGoalInstanceNames(model, candidate) : candidate.Body;
    }

    private static bool HasFlowInstanceNames(RecordEnvelope candidate) => candidate.Format >= 3
        && TJson.Object(TJson.Object(candidate.Body, "plan"), "flow").ValueKind == JsonValueKind.Object;

    private static JsonElement OrdinalGoalInstanceNames(EstateModel model, RecordEnvelope candidate)
    {
        if (FlowRuns.Resolve(model, candidate).Flow is not { } flow)
            return candidate.Body;

        RecordEnvelope? previous = candidate.Supersedes is { } id && model.ById.TryGetValue(id, out RecordEnvelope? record)
            && record.Type == "goal" ? record : null;
        if (candidate.Body.ValueKind != JsonValueKind.Object) return candidate.Body;
        JsonObject body = JsonNode.Parse(candidate.Body.GetRawText())!.AsObject();
        if (body["plan"]?["flow"]?["subject"] is not JsonObject subject) return candidate.Body;
        foreach (string field in flow.Steps.Select(step => step.Each).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (subject[field] is not JsonArray list) continue;
            string[] names = list.OfType<JsonValue>()
                .Select(value => value.TryGetValue(out string? text) ? text : null).OfType<string>().ToArray();
            HashSet<string> existing = previous is null ? [] : FlowRuns.Items(model, previous, field).ToHashSet(StringComparer.Ordinal);
            // Leave malformed fields to the ordinary validator.
            if (names.Length != list.Count || names.Any(name => !Patterns.Slug.IsMatch(name)
                    || name.Length > FlowRuns.MaxInstanceNameLength && !(previous is { Signatures.Count: > 0 } && existing.Contains(name)))
                || names.Distinct(StringComparer.Ordinal).Count() != list.Count)
                continue;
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
