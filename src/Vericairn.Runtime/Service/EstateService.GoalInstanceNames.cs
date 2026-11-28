// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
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
        if (McpActive || fromRun || RunEnvironment.IsRunProcess) return OrdinalGoalInstanceNames(model, candidate);

        if (device is null && requestDevice.Value is { Closed: false, Signing: not null } requesting) device = requesting.Device;
        if (device is null)
        {
            var draft = new RecordDraft(candidate.Type, candidate.By, candidate.Body, candidate.Subject, candidate.Supersedes);
            if (ResolveSigner(model, draft, out var signer) is null) device = signer?.DeviceId;
        }
        return runAdmission.Origins(model).AtWrite(candidate, device is null ? [] : [device]).Any(evidence => evidence.Reads)
            ? OrdinalGoalInstanceNames(model, candidate) : candidate.Body;
    }

    private Problem? GoalInstanceNameStorageRefusal(EstateModel model, RecordEnvelope record)
    {
        // Exposure may change after preparation, or the device that signs may differ from the one that prepared the goal.
        return record is { Type: "goal", Signatures.Count: > 0 } && HasFlowInstanceNames(record)
            && runAdmission.Origins(model).AtWrite(record).Any(evidence => evidence.Reads)
            && !JsonElement.DeepEquals(record.Body, OrdinalGoalInstanceNames(model, record))
            ? new Problem("refused", "This outside-derived goal now needs ordinal instance names. Prepare or propose it again.", [])
            : null;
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
                    || name.Length > FlowRuns.MaxInstanceNameLength && !existing.Contains(name))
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
