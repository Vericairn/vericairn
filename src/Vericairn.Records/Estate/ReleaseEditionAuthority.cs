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

    /// <summary>
    /// The fixed opening of a carrier status note: the decision it cites, and the note from the version it names. A version can hold the
    /// period that ends the opening, so only the version of a carrier it can name says where the named version stops.
    /// </summary>
    internal readonly record struct Opening(string Decision, string Named)
    {
        internal bool Names(string version) => Named.StartsWith(version + ".", StringComparison.Ordinal);
    }

    private sealed record CarrierStatus(RecordEnvelope Decision, string Product, string Version, string State, string OtherVersion);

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
            var active = group.Where(status => status.State == "active")
                .Select(status => (status.Version, status.OtherVersion)).ToHashSet();
            var pairs = group.Where(status => status.State == "retired" && status.Version != status.OtherVersion
                    && active.Contains((status.OtherVersion, status.Version)))
                .Select(status => (Earlier: status.Version, Successor: status.OtherVersion)).Distinct().Take(2).ToArray();
            if (pairs.Length != 1) continue;

            var (decision, product) = group.Key;
            var (earlier, successor) = pairs[0];
            authority.retired[(product, earlier)] = new(successor, decision);
            authority.activated[(product, successor)] = decision;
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
            ReadOpening(state, EstateModel.BodyString(status, "note")) is not { } opening) return null;

        if (!model.ById.TryGetValue(opening.Decision, out RecordEnvelope? decision)
            || decision is not { Type: "decision", Format: >= 3 } || !model.Counts(decision)
            || !GoalRules.Before(decision, status)) return null;

        // The decision affects both carriers, so the version it names is one of theirs: the longest, when one continues another.
        var affected = Affected(model, decision).ToArray();
        IReadOnlyList<string> revisions = model.Chain(carrier);
        if (!affected.Any(entry => entry.Plan == plan && revisions.Contains(entry.Id, StringComparer.Ordinal))
            || affected.Where(entry => entry.Plan.Product == plan.Product).Select(entry => entry.Plan.Version)
                .Where(opening.Names).MaxBy(version => version.Length) is not { } other
            || EstateModel.BodyString(decision, "decidedBy") is not string decider
            || !PolicyAuthority.OperatorAt(model, decider, decision.At, decision)
            || !FlowPosition.IsReservedAct(model, decision) || !FlowPosition.IsReservedAct(model, status)) return null;

        return new(decision, plan.Product, plan.Version, state, other);
    }

    /// <summary>Reads the opening of a retired or active status note, or null when the note has only its ordinary meaning.</summary>
    internal static Opening? ReadOpening(string? state, string? note)
    {
        if (note is null || state is not ("retired" or "active")) return null;
        Match citation = (state == "retired" ? RetiredCitation() : ActiveCitation()).Match(note);
        return citation.Success ? new(citation.Groups["decision"].Value, note[citation.Length..]) : null;
    }

    /// <summary>The typed release carriers a decision affects, as they were planned before it.</summary>
    private static IEnumerable<(string Id, (string Product, string Version) Plan)> Affected(EstateModel model, RecordEnvelope decision)
    {
        foreach (JsonElement entry in PolicyRecords.Items(PolicyRecords.Property(decision.Body, "affects")))
        {
            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is string id && model.ById.TryGetValue(id, out RecordEnvelope? carrier)
                && GoalRules.Before(carrier, decision) && Plan(model, carrier) is { } plan) yield return (id, plan);
        }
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

    // Only the fixed opening in a work-status note can carry release authority. The version that ends it is matched against the carriers.
    private const string DecisionOpening = @" under decision (?<decision>[0-7][0-9A-HJKMNP-TV-Z]{25}); ";

    [GeneratedRegex(@"\ARetired" + DecisionOpening + "successor ")]
    private static partial Regex RetiredCitation();

    [GeneratedRegex(@"\AActive" + DecisionOpening + "succeeds ")]
    private static partial Regex ActiveCitation();
}
