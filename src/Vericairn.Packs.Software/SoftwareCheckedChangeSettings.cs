// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>The Software Domain Pack's effective checked-change options for a repository.</summary>
internal sealed record SoftwareCheckedChangeSettings
{
    internal const string GuardStateSetting = "guard.state";
    internal const string GuardExemptBranchesSetting = "guard.exemptBranches";
    internal const string GuardTagsSetting = "guard.tags";
    internal const string WorkflowsSetting = "workflows";
    internal const string HostStatusSetting = SoftwareCheckedChangeDeclaration.HostStatusSetting;

    internal bool GuardEnabled { get; init; } = true;
    internal bool GuardTagsAllowed { get; init; }
    internal ImmutableArray<string> GuardExemptBranches { get; init; } = [];
    internal bool WorkflowChecksEnabled { get; init; } = true;
    internal string? WorkflowAllowList { get; init; }
    internal bool HostStatusRequired { get; init; } = true;

    internal static GuardRules GuardRules(CheckedChangeSettings settings)
    {
        SoftwareCheckedChangeSettings software = From(settings);
        return new(software.GuardEnabled ? null : GuardStateSetting,
            kind => kind == "refs/tags/" && software.GuardTagsAllowed ? GuardTagsSetting : null,
            (destination, target) => software.ExemptsBranch(destination, target) ? GuardExemptBranchesSetting : null);
    }

    internal static SoftwareCheckedChangeSettings From(CheckedChangeSettings settings)
    {
        JsonElement domain = settings.Domain.Value;
        JsonElement guard = Member(domain, "guard");
        JsonElement branches = Member(guard, "exemptBranches");
        JsonElement workflows = Member(domain, "workflows");
        return new()
        {
            GuardEnabled = Text(Member(guard, "state")) != "off" || !Approved(GuardStateSetting),
            GuardTagsAllowed = Text(Member(guard, "tags")) == "allowed" && Approved(GuardTagsSetting),
            GuardExemptBranches = branches.ValueKind == JsonValueKind.Array && Approved(GuardExemptBranchesSetting)
                ? [.. branches.EnumerateArray().Select(branch => branch.GetString()!)] : [],
            WorkflowChecksEnabled = Text(workflows) != "none" || !Approved(WorkflowsSetting),
            WorkflowAllowList = Text(Member(workflows, "allowList")),
            HostStatusRequired = Text(Member(domain, "hostStatus")) != "none" || !Approved(HostStatusSetting),
        };

        bool Approved(string setting) => settings.Relaxations.Any(approval => approval.Setting == setting);
    }

    internal bool ExemptsBranch(string branch, string target) => branch != target
        && GuardExemptBranches.Any(pattern => CheckedChangeSettingProfile.MatchesDestination(branch, pattern));

    private static JsonElement Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement member) ? member : default;

    private static string? Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;
}
