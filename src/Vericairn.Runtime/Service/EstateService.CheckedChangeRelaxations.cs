// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record CheckedChangeRelaxationRow(string Repository, string RepositoryName, string? Declaration,
        string Setting, string? Reason, string? Decision, string? Policy = null);

    private IReadOnlyList<CheckedChangeRelaxationRow> ReadCheckedChangeRelaxations(EstateModel model, DateTimeOffset now, EstateModel? judged = null)
    {
        CommitMessages.Settings estate = CommitMessages.In(model, now);
        var rows = new List<CheckedChangeRelaxationRow>();
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var declaredDestinations = new List<(IGuardDestinationProvider Provider, JsonElement Location)>();
        foreach (RecordEnvelope product in model.Current("product"))
        {
            foreach (ProductChangeDeclaration declaration in ProductChanges.Read(product.Body) ?? [])
            {
                string repository = declaration.Repository;
                string name = model.ById.TryGetValue(repository, out RecordEnvelope? resource)
                    ? EstateModel.BodyString(resource, "name") ?? repository : repository;
                declared.Add(resource is null ? repository : model.Latest(resource).Id);
                if (resource is not null && Providers.GuardDestination(declaration.Provider) is { } provider)
                    declaredDestinations.Add((provider, GuardLocation(resource)));
                foreach (CheckedChangeRelaxation item in declaration.Settings.EffectiveRelaxations(estate))
                {
                    // A withheld decision still counts. The row uses only fields from the visible declaration.
                    if (item.Setting == CheckedChangeSettings.TrailerSetting && declaration.Settings.HasExactTrailer
                        && !ProductChanges.HasApprovedTrailerReplacement(judged ?? model, product, declaration)) continue;
                    rows.Add(new(repository, name, declaration.Key, item.Setting, SafeChangeRelaxationReason(item.Reason), item.Decision));
                }
                foreach (CommitMessages.WarningRelaxation warning in declaration.Settings.Messages(estate, declaration.Key).WarningRelaxations)
                    rows.Add(new(repository, name, declaration.Key, CheckedChangeSettings.BlockedTermsSetting, SafeChangeRelaxationReason(warning.Reason), warning.Decision, warning.Policy));
            }
        }
        if (!estate.WarningRelaxations.IsEmpty)
        {
            foreach (RecordEnvelope repository in model.Current("resource"))
            {
                if (EstateModel.BodyString(repository, "kind") != "repository" || declared.Contains(repository.Id)
                    || declaredDestinations.Any(entry => entry.Provider.LocationsMatch(GuardLocation(repository), entry.Location))) continue;
                string name = EstateModel.BodyString(repository, "name") ?? repository.Id;
                foreach (CommitMessages.WarningRelaxation warning in estate.WarningRelaxations)
                    rows.Add(new(repository.Id, name, null, CheckedChangeSettings.BlockedTermsSetting, SafeChangeRelaxationReason(warning.Reason), warning.Decision, warning.Policy));
            }
        }
        return [.. rows.OrderBy(row => row.Repository, StringComparer.Ordinal)
            .ThenBy(row => row.Setting, StringComparer.Ordinal).ThenBy(row => row.Policy, StringComparer.Ordinal)];
    }

    private static string? SafeChangeRelaxationReason(string? reason) =>
        reason is null ? null : SecretShapes.RedactOutput(reason);

    private static void AddCheckedChangeRelaxations(JsonObject json, IReadOnlyList<CheckedChangeRelaxationRow> rows)
    {
        if (rows.Count > 0) json["checkedChangeRelaxations"] = JsonSerializer.SerializeToNode(rows, ProtocolJson.Options);
    }

    private static string RenderCheckedChangeRelaxations(IReadOnlyList<CheckedChangeRelaxationRow> rows)
    {
        if (rows.Count == 0) return string.Empty;
        var text = new StringBuilder("\nChecked-change relaxations\n");
        foreach (CheckedChangeRelaxationRow row in rows)
        {
            text.Append("  ").Append(row.RepositoryName).Append(" (").Append(row.Repository).Append("), ").Append(row.Setting);
            if (row.Policy is string policy) text.Append(" [estate policy ").Append(policy).Append(']');
            if (row.Decision is string decision) text.Append(" [decision ").Append(decision).Append(']');
            text.Append("\n    ").Append(row.Reason ?? "No reason was recorded.").Append('\n');
        }
        return text.ToString();
    }
}
