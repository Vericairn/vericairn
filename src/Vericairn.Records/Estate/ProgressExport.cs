// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;

namespace Vericairn.Records.Estate;

/// <summary>The machine projection of the existing progress report for the CLI and progress targets.</summary>
internal static class ProgressExport
{
    internal static readonly ImmutableArray<string> Sections = ["work-orders", "releases", "eligible", "operator", "attention"];

    private static readonly string[] WorkColumns = ["key", "kind", "title", "id", "status", "basis"];
    private static readonly string[] ReleaseColumns = ["version", "id", "product", "commit", "publishedAt", "window", "accepted", "notAccepted"];
    private static readonly string[] EligibleColumns = ["eligible", .. WorkColumns, "relations", "assignments"];
    private static readonly string[] OperatorColumns =
    [
        "type", "id", "to", "toName", "state", "question", "recommendation", "consequence", "key", "kind", "title", "status", "basis",
        "workOrder", "result", "assignment", "contributor", "outcome", "version", "hash", "commit", "evaluation", "accepter", "revision",
        "by", "at", "body", "subject", "guide", "operator", "owner", "finding", "asks", "preparation", "product", "productName",
        "policy", "rule", "origin", "occurrence", "dueAt", "line", "targets",
    ];
    private static readonly string[] AttentionColumns = ["kind", "text", "record", "recordType", "hash", "subject", "state", "asOf", "command", "target"];

    internal static string MemberName(string section) => section == "work-orders" ? "workOrders" : section;

    internal static string Render(JsonElement progress, IReadOnlyList<string> sections, string format)
    {
        if (format == "csv" && sections.Count == 1) return Csv(progress, sections[0]);
        if (format != "json") throw new ArgumentException("CSV requires one progress section.", nameof(format));
        if (sections.Count == 0) return CanonicalJson.SerializePretty(progress);

        var selected = new JsonObject { ["format"] = ProgressReport.Format };
        foreach (string section in sections)
        {
            string member = MemberName(section);
            selected[member] = progress.TryGetProperty(member, out JsonElement value) ? JsonNode.Parse(value.GetRawText()) : new JsonArray();
        }

        return CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(selected));
    }

    /// <summary>
    /// Use current typed placements, the report's carrier membership and the report's published contents. Only release-related
    /// groups change. The operator queue and required attention are estate-wide.
    /// </summary>
    internal static JsonElement FilterRelease(JsonElement progress, string release, IEnumerable<(string Id, JsonElement Body)> orders,
        IEnumerable<string?> releaseVersions, Func<string, string?>? currentOrder = null)
    {
        Dictionary<string, JsonElement> bodies = orders.ToDictionary(o => o.Id, o => o.Body, StringComparer.Ordinal);
        var orderIds = new HashSet<string>(StringComparer.Ordinal);
        var carrierIds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string id, JsonElement body) in bodies)
        {
            JsonElement placement = Property(body, "placement");
            if (Field(placement, "kind") == "release" && Field(placement, "version") == release) orderIds.Add(id);
            if (Field(Property(body, "releasePlan"), "version") == release) carrierIds.Add(id);
        }

        var filtered = JsonNode.Parse(progress.GetRawText())!.AsObject();
        if (filtered["releases"] is JsonObject releases)
        {
            var published = new JsonArray();
            var historicalIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement item in Items(Property(Property(progress, "releases"), "published")).Where(r => Field(r, "version") == release))
            {
                published.Add(JsonNode.Parse(item.GetRawText()));
                foreach (JsonElement work in Items(Property(item, "accepted")).Concat(Items(Property(item, "notAccepted"))))
                {
                    if (Field(work, "workOrder") is not string id) continue;
                    if (bodies.ContainsKey(id)) orderIds.Add(id);
                    else historicalIds.Add(id);
                }
            }

            // The report names the exact order revision of an unaccepted result; the work table shows current revisions.
            foreach (string id in historicalIds)
            {
                if (currentOrder?.Invoke(id) is string current) orderIds.Add(current);
            }

            releases["published"] = published;
            releases["recorded"] = releaseVersions.Count(v => v == release);
        }

        if (filtered["next"] is JsonObject next)
        {
            var upcoming = new JsonArray();
            foreach (JsonElement item in Items(Property(Property(progress, "next"), "releases")))
            {
                if (Field(Property(item, "workOrder"), "id") is not string carrier || !carrierIds.Contains(carrier)) continue;
                var planned = JsonNode.Parse(item.GetRawText())!.AsObject();
                var carried = new JsonArray();
                int accepted = 0;
                foreach (JsonElement work in Items(Property(item, "carries")))
                {
                    if (Field(work, "id") is not string id) continue;
                    // An explicit current placement takes precedence over the carrier's legacy input fallback.
                    JsonElement placement = Property(bodies.GetValueOrDefault(id), "placement");
                    if (placement.ValueKind == JsonValueKind.Object
                        && (Field(placement, "kind") != "release" || Field(placement, "version") != release))
                        continue;
                    orderIds.Add(id);
                    carried.Add(JsonNode.Parse(work.GetRawText()));
                    if (Field(work, "status") == "accepted") accepted++;
                }

                planned["carries"] = carried;
                planned["accepted"] = accepted;
                upcoming.Add(planned);
            }

            next["releases"] = upcoming;
        }

        bool Included(JsonElement work) => Field(work, "id") is string id && orderIds.Contains(id);
        if (filtered["workOrders"] is JsonObject workOrders)
        {
            var states = new JsonArray();
            int total = 0;
            foreach (JsonElement state in Items(Property(Property(progress, "workOrders"), "states")))
            {
                JsonArray items = Matching(Property(state, "workOrders"), Included);
                if (items.Count == 0) continue;
                var matching = JsonNode.Parse(state.GetRawText())!.AsObject();
                matching["workOrders"] = items;
                matching["count"] = items.Count;
                states.Add(matching);
                total += items.Count;
            }

            workOrders["states"] = states;
            workOrders["total"] = total;
        }

        if (filtered["eligible"] is JsonObject eligible)
        {
            JsonElement original = Property(progress, "eligible");
            JsonArray ready = Matching(Property(original, "eligible"), Included);
            JsonArray held = Matching(Property(original, "held"), Included);
            eligible["eligible"] = ready;
            eligible["held"] = held;
            eligible["planned"] = ready.Count + held.Count;
        }

        return JsonSerializer.SerializeToElement(filtered);
    }

    private static JsonArray Matching(JsonElement array, Func<JsonElement, bool> included) =>
        new(Items(array).Where(included).Select(item => JsonNode.Parse(item.GetRawText())).ToArray());

    private static string Csv(JsonElement progress, string section)
    {
        JsonElement data = Property(progress, MemberName(section));
        (string[] columns, IEnumerable<(JsonElement Item, string? Group)> rows) = section switch
        {
            "work-orders" => (WorkColumns, Rows(Items(Property(data, "states")).SelectMany(s => Items(Property(s, "workOrders"))))),
            "releases" => (ReleaseColumns, Rows(Items(Property(data, "published")))),
            "eligible" => (EligibleColumns, Rows(Items(Property(data, "eligible")), "true").Concat(Rows(Items(Property(data, "held")), "false"))),
            "operator" => (OperatorColumns, OperatorRows(data)),
            "attention" => (AttentionColumns, Rows(Items(data))),
            _ => throw new ArgumentException($"Unknown progress section '{section}'.", nameof(section)),
        };

        var csv = new StringBuilder().AppendJoin(',', columns).Append("\r\n");
        foreach ((JsonElement item, string? group) in rows)
        {
            IEnumerable<string> cells = columns.Select((column, index) => index == 0 && group is not null ? group : Value(Property(item, column)));
            csv.AppendJoin(',', cells.Select(Escape)).Append("\r\n");
        }

        return csv.ToString();
    }

    private static IEnumerable<(JsonElement Item, string? Group)> OperatorRows(JsonElement data)
    {
        JsonElement acceptances = Property(data, "acceptances");
        return Rows(Items(Property(data, "asks")), "ask")
            .Concat(Rows(Items(Property(acceptances, "milestoneWorkOrders")), "milestone-work-order"))
            .Concat(Rows(Items(Property(acceptances, "milestoneResults")), "milestone-result"))
            .Concat(Rows(Items(Property(acceptances, "releaseCandidates")), "release-candidate"))
            .Concat(Rows(Items(Property(acceptances, "goals")), "goal"))
            .Concat(Rows(Items(Property(data, "possibleTodos")), "possible-todo"))
            .Concat(Rows(Items(Property(data, "duties")), "duty"))
            .Concat(Rows(Items(Property(data, "releaseCadences")), "release-cadence"));
    }

    private static IEnumerable<(JsonElement Item, string? Group)> Rows(IEnumerable<JsonElement> items, string? group = null) =>
        items.Select(item => (item, group));

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement property) ? property : default;

    private static IEnumerable<JsonElement> Items(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) yield break;
        foreach (JsonElement item in value.EnumerateArray()) yield return item;
    }

    private static string? Field(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;

    private static string Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Undefined or JsonValueKind.Null => string.Empty,
        _ => CanonicalJson.Serialize(value),
    };

    private static string Escape(string value)
    {
        bool needsTextPrefix = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r';
        if (needsTextPrefix) value = "'" + value;

        return !needsTextPrefix && value.IndexOfAny([',', '"', '\r', '\n']) < 0
            ? value
            : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
