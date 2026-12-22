// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>Derives edition authority from a decision and the two carrier statuses that carry it out.</summary>
internal sealed partial class ReleaseEditionAuthority
{
    internal sealed record Edition(string State, string? ActiveVersion, RecordEnvelope Decision);

    private sealed record CarrierStatus(RecordEnvelope Decision, string Product, string Version, string State);

    private sealed record Successor(string Version, RecordEnvelope Decision);

    private readonly EstateModel model;
    private readonly Dictionary<(string Product, string Version), Successor> retired = [];
    private readonly Dictionary<(string Product, string Version), RecordEnvelope> activated = [];

    private ReleaseEditionAuthority(EstateModel model) => this.model = model;

    internal static ReleaseEditionAuthority Read(EstateModel model)
    {
        var authority = new ReleaseEditionAuthority(model);
        if (model.Manifest is not { RecordFormat: >= 3 }) return authority;

        var decisions = model.OfType("work-status").Select(status => ReadStatus(model, status)).OfType<CarrierStatus>()
            .GroupBy(status => (status.Decision, status.Product))
            .OrderBy(group => group.Key.Decision.At, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Decision.Id, StringComparer.Ordinal);
        foreach (var group in decisions)
        {
            string[] earlier = group.Where(status => status.State == "retired").Select(status => status.Version)
                .Distinct(StringComparer.Ordinal).Take(2).ToArray();
            string[] successor = group.Where(status => status.State == "active").Select(status => status.Version)
                .Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (earlier.Length != 1 || successor.Length != 1 || earlier[0] == successor[0]) continue;

            var (decision, product) = group.Key;
            authority.retired[(product, earlier[0])] = new(successor[0], decision);
            authority.activated[(product, successor[0])] = decision;
        }

        return authority;
    }

    internal Edition? For(string? product, string? version)
    {
        if (product is null || version is null || (retired.Count == 0 && activated.Count == 0)) return null;
        product = LivingDocuments.ProductIdentity(model, product);
        if (!retired.TryGetValue((product, version), out Successor? first))
            return activated.TryGetValue((product, version), out RecordEnvelope? decision) ? new("active", version, decision) : null;

        // Keep the retirement and its evidence even when the chosen successor is itself retired later.
        var seen = new HashSet<string>(StringComparer.Ordinal) { version };
        string successor = first.Version;
        while (retired.TryGetValue((product, successor), out Successor? next))
        {
            if (!seen.Add(successor)) return new("retired", null, first.Decision);
            successor = next.Version;
        }

        return new("retired", successor, first.Decision);
    }

    private static CarrierStatus? ReadStatus(EstateModel model, RecordEnvelope status)
    {
        string? state = EstateModel.BodyString(status, "status");
        if (status.Format < 3 || !model.Counts(status) || state is not ("retired" or "active") ||
            status.Subject is not { Type: "work-order" } reference ||
            !model.ById.TryGetValue(reference.Id, out RecordEnvelope? carrier) ||
            (reference.Hash is not null && reference.Hash != carrier.ComputedHash) ||
            Plan(model, carrier) is not { } plan || !GoalRules.Before(carrier, status) ||
            EstateModel.BodyString(status, "note") is not { } note) return null;

        RecordEnvelope[] decisions = DecisionCitation().Matches(note).Select(match => match.Value).Distinct(StringComparer.Ordinal)
            .Select(id => model.ById.GetValueOrDefault(id)).OfType<RecordEnvelope>()
            .Where(decision => decision is { Type: "decision", Format: >= 3 } && model.Counts(decision)
                && GoalRules.Before(decision, status)
                && Affects(model, decision, carrier, plan)
                && EstateModel.BodyString(decision, "decidedBy") is string decider
                && PolicyAuthority.OperatorAt(model, decider, decision.At, decision)
                && FlowPosition.IsReservedAct(model, decision))
            .Take(2).ToArray();
        if (decisions.Length != 1 || !FlowPosition.IsReservedAct(model, status)) return null;

        return new(decisions[0], plan.Product, plan.Version, state);
    }

    private static bool Affects(EstateModel model, RecordEnvelope decision, RecordEnvelope carrier, (string Product, string Version) plan)
    {
        IReadOnlyList<string> revisions = model.Chain(carrier);
        return PolicyRecords.Items(PolicyRecords.Property(decision.Body, "affects")).Any(entry =>
            entry.ValueKind == JsonValueKind.String && entry.GetString() is string id
            && revisions.Contains(id, StringComparer.Ordinal) && model.ById.TryGetValue(id, out RecordEnvelope? affected)
            && GoalRules.Before(affected, decision) && Plan(model, affected) == plan);
    }

    private static (string Product, string Version)? Plan(EstateModel model, RecordEnvelope carrier)
    {
        if (carrier is not { Type: "work-order", Format: >= 3 } || !model.Counts(carrier)) return null;
        JsonElement plan = PolicyRecords.Property(carrier.Body, "releasePlan");
        return PolicyRecords.Text(plan, "product") is string product && PolicyRecords.Text(plan, "version") is string version
            && Patterns.SemanticVersion.IsMatch(version)
            && model.ById.TryGetValue(product, out RecordEnvelope? record) && record.Type == "product" && model.Counts(record)
            ? (LivingDocuments.ProductIdentity(model, product), version) : null;
    }

    // Work-status has a note rather than a decision field. Read exact decision ids from that existing field.
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])[0-7][0-9A-HJKMNP-TV-Z]{25}(?![\p{L}\p{N}_])")]
    private static partial Regex DecisionCitation();
}
