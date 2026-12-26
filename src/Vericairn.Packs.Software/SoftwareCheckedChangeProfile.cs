// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;

namespace Vericairn.Records.Types;

// The Software Domain Pack owns the legacy record shape. Bare record readers only validate these
// fields and recognize which values require approval. The installed pack interprets the settings.
internal static partial class CheckedChangeSettingProfile
{
    internal const string WorkflowsSetting = "workflows";

    internal static (string? AllowList, bool OptedOut) WorkflowSettings(CheckedChangeSettings settings)
    {
        JsonElement domain = settings.Domain.Value;
        if (domain.ValueKind != JsonValueKind.Object || !domain.TryGetProperty(WorkflowsSetting, out JsonElement workflows))
            return (null, false);
        if (workflows.ValueKind == JsonValueKind.Object)
            return (workflows.GetProperty("allowList").GetString(), false);
        return (null, workflows.ValueEquals("none") && settings.Relaxations.Any(approval => approval.Setting == WorkflowsSetting));
    }

    private static partial Field[] ShippedFields() =>
    [
        new("guard", Members:
        [
            new("state", ["on", "off"], "off"),
            new("tags", ["refused", "allowed"], "allowed"),
            new("exemptBranches", Patterns: new(8, 200, "?[]~^",
                "Declare at most eight branch patterns, with * within a segment or ** across segments.",
                "A guard exemption must not match the declared target.")),
        ]),
        new(WorkflowsSetting, ["none"], "none", Members:
        [
            new("allowList", PathLength: 500, PathHint: "a normalized repository-relative allow-list path", Required: true),
        ]),
        new("hostStatus", ["required", "none"], "none"),
    ];
}
