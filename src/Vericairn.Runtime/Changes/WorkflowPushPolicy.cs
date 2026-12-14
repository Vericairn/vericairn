// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Changes;

internal static class WorkflowPushPolicy
{
    internal const string DefaultAllowList = ".github/workflows/actions.allow";
    private const string Unavailable = "The workflow policy could not read the exact push range and committed head.";

    // ProductChanges validates the allow-list path and requires a recorded relaxation for the explicit opt-out.
    internal static string? Check(IPushAdapter adapter, string directory, PushPlan plan, ProductChangeDeclaration? declaration)
    {
        string allowList = DefaultAllowList;
        if (declaration is not null && declaration.Entry.TryGetProperty("settings", out JsonElement settings)
            && settings.TryGetProperty("workflows", out JsonElement workflows))
        {
            if (workflows.ValueKind == JsonValueKind.String && workflows.ValueEquals("none")) return null;
            allowList = workflows.GetProperty("allowList").GetString()!;
        }

        if (adapter is not IWorkflowPushSource source) return Unavailable;
        try { return source.CheckWorkflowPolicy(directory, plan, allowList); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
        { return Unavailable; }
    }
}
