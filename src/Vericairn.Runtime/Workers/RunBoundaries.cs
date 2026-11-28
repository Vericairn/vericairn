// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>Restrictions intersect across all contributing execution policies.</summary>
internal sealed record RunBoundaries(string ToolSet, string RecordReach, bool Triage = false)
{
    internal bool Shellless(IAgentLauncher? launcher) => ToolSet != "standard" && launcher?.ShelllessToolSets == true;

    internal static RunBoundaries Resolve(IEnumerable<JsonElement> policies)
    {
        string tools = "standard";
        string reach = "estate";
        foreach (JsonElement policy in policies)
        {
            JsonElement restrictions = RunExposure.Child(policy, "restrictions");
            var next = RunExposure.Text(restrictions, "toolSet");
            // Edit and retrieval provide different capabilities. Their intersection is read-only.
            if (next is not null and not "standard" && next != tools)
                tools = tools == "standard" ? next : "read-only";
            if (RunExposure.Text(restrictions, "recordReach") == "brief") reach = "brief";
        }
        return new(tools, reach);
    }

    internal RunBoundaries ForAssignment(EstateModel model, RecordEnvelope assignment, JsonElement context)
    {
        var pins = RunExposure.References(assignment.Body).Concat(RunExposure.References(context));
        bool triage = Routing.RoleOf(model, assignment) == "triager" || pins.Any(pin =>
            pin.Type == "conversation" || model.ById.TryGetValue(pin.Id, out RecordEnvelope? record)
                && record.Type == "observation" && EstateModel.BodyString(record, "kind") == "conversation");
        if (triage) return this with { ToolSet = "read-only", Triage = true };
        return ToolSet == "standard" && AssignmentType.PermitsRetrieval(assignment)
            ? this with { ToolSet = "retrieval" } : this;
    }

    internal static RunBoundaries FromSelection(JsonObject selection) =>
        new(selection["toolSet"]?.GetValue<string>() ?? "standard", selection["recordReach"]?.GetValue<string>() ?? "estate",
            selection["triage"]?.GetValue<bool>() ?? false);

    internal void KeepIn(JsonObject selection)
    {
        selection["toolSet"] = ToolSet;
        selection["recordReach"] = RecordReach;
        if (Triage) selection["triage"] = true;
        else selection.Remove("triage");
        if (ToolSet == "retrieval") selection["retrieval"] = RetrievalAdmission.Public;
        else selection.Remove("retrieval");
    }
}
