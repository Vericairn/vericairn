// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

public static partial class ProgressReport
{
    /// <summary>Composes and screens the selected machine-readable sections, before a target adapter receives them.</summary>
    internal static (ProgressPayload Payload, string? Refusal) RenderTargetSnapshot(EstateModel model, JsonElement progress,
        string form, IReadOnlyList<string> sections, string format, (DateTimeOffset From, DateTimeOffset To)? window, DateTimeOffset at)
    {
        var carried = new Carrying();
        var leftOut = new SortedSet<string>(StringComparer.Ordinal);
        var screen = new Screen(model, form, at);
        JsonElement selected;
        if (form == PublicForm)
        {
            var publicSections = new JsonObject { ["format"] = Format };
            var view = new PublicSnapshot(model, screen, carried, leftOut);
            foreach (string section in sections)
            {
                string member = ProgressExport.MemberName(section);
                JsonElement source = SnapshotChild(progress, member);
                publicSections[member] = section switch
                {
                    "work-orders" => view.WorkOrders(source),
                    "releases" => view.Releases(source),
                    "eligible" => view.Eligible(source),
                    "operator" => EmptyOperator(),
                    "attention" => new JsonArray(),
                    _ => throw new ArgumentException("Unknown progress snapshot section.", nameof(sections)),
                };
            }
            selected = JsonSerializer.SerializeToElement(publicSections);
        }
        else
        {
            var privateSections = new JsonObject { ["format"] = Format };
            foreach (string section in sections)
            {
                string member = ProgressExport.MemberName(section);
                JsonElement value = SnapshotChild(progress, member);
                privateSections[member] = value.ValueKind == JsonValueKind.Undefined ? new JsonArray() : JsonNode.Parse(value.GetRawText());
                foreach (string text in SnapshotStrings(value))
                {
                    if (!model.ById.TryGetValue(text, out RecordEnvelope? record)) continue;
                    carried.Add(record);
                    if (record.Type == "principal") carried.Add(model.CurrentPrincipal(text));
                }
            }
            selected = JsonSerializer.SerializeToElement(privateSections);
        }

        string body = ProgressExport.Render(selected, sections, format);
        if (window is { } metricsWindow && form == PrivateForm)
        {
            JsonObject snapshot = JsonNode.Parse(body)!.AsObject();
            var counted = new List<RecordEnvelope>();
            snapshot["metrics"] = ProgressMetrics.Render(model, metricsWindow.From, metricsWindow.To, counted);
            foreach (RecordEnvelope record in counted) carried.Add(record);
            body = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(snapshot));
        }

        // Check the final bytes and the decoded strings, since JSON and CSV escaping can hide a match on raw text.
        string? refusal = screen.Refusal(body);
        foreach (string text in SnapshotStrings(selected))
        {
            if (refusal is not null) break;
            refusal = screen.Refusal(text);
        }
        return (new ProgressPayload(form, body, carried.References) { LeftOut = [.. leftOut] }, refusal);
    }

    private static JsonElement SnapshotChild(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out JsonElement value) ? value : default;

    private static IEnumerable<JsonElement> SnapshotRows(JsonElement node, string name)
    {
        JsonElement rows = SnapshotChild(node, name);
        if (rows.ValueKind != JsonValueKind.Array) yield break;
        foreach (JsonElement row in rows.EnumerateArray()) yield return row;
    }

    private static IEnumerable<string> SnapshotStrings(JsonElement node)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.String:
                yield return node.GetString()!;
                break;
            case JsonValueKind.Array:
                foreach (JsonElement part in node.EnumerateArray())
                    foreach (string text in SnapshotStrings(part)) yield return text;
                break;
            case JsonValueKind.Object:
                foreach (JsonProperty property in node.EnumerateObject())
                    foreach (string text in SnapshotStrings(property.Value)) yield return text;
                break;
        }
    }

    // Operator and attention details remain private. Empty arrays keep the normal shape without counting withheld work.
    private static JsonObject EmptyOperator() => new()
    {
        ["asks"] = new JsonArray(),
        ["acceptances"] = new JsonObject
        {
            ["milestoneWorkOrders"] = new JsonArray(),
            ["milestoneResults"] = new JsonArray(),
            ["releaseCandidates"] = new JsonArray(),
            ["goals"] = new JsonArray(),
        },
        ["duties"] = new JsonArray(),
    };

    private sealed class PublicSnapshot(EstateModel model, Screen screen, Carrying carried, SortedSet<string> leftOut)
    {
        private readonly HashSet<string> held = DisclosureHolds.Active(model).Select(hold => hold.WorkOrder).ToHashSet(StringComparer.Ordinal);
        private readonly ImmutableArray<string> principals = [.. model.OfType("principal").Select(record => EstateModel.BodyString(record, "name"))
            .OfType<string>().Select(BlockedTerms.Normalize).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal)];

        public JsonObject WorkOrders(JsonElement section)
        {
            var groups = new JsonArray();
            int total = 0;
            foreach (JsonElement state in SnapshotRows(section, "states"))
            {
                JsonArray rows = Orders(state, "workOrders");
                if (rows.Count == 0) continue;
                total += rows.Count;
                groups.Add(new JsonObject { ["state"] = Text(state, "state"), ["count"] = rows.Count, ["workOrders"] = rows });
            }
            return new JsonObject { ["total"] = total, ["states"] = groups };
        }

        public JsonObject Releases(JsonElement section)
        {
            var published = new JsonArray();
            foreach (JsonElement release in SnapshotRows(section, "published"))
            {
                string? version = Text(release, "version");
                if (version is null || !Clear(version)) continue;
                carried.Add(Find(release, "id"));
                published.Add(new JsonObject
                {
                    ["version"] = version,
                    ["publishedAt"] = Text(release, "publishedAt"),
                    ["accepted"] = ReleaseWork(release, "accepted"),
                    ["notAccepted"] = ReleaseWork(release, "notAccepted"),
                });
            }
            return new JsonObject { ["recorded"] = published.Count, ["published"] = published };
        }

        public JsonObject Eligible(JsonElement section)
        {
            JsonArray eligible = Orders(section, "eligible");
            JsonArray heldForWork = Orders(section, "held");
            return new JsonObject { ["planned"] = eligible.Count + heldForWork.Count, ["eligible"] = eligible, ["held"] = heldForWork };
        }

        private JsonArray Orders(JsonElement section, string field)
        {
            var rows = new JsonArray();
            foreach (JsonElement row in SnapshotRows(section, field))
            {
                if (!Shown(row, "id")) continue;
                carried.Add(Find(SnapshotChild(row, "basis"), "id"));
                rows.Add(new JsonObject { ["key"] = Text(row, "key"), ["title"] = Text(row, "title"), ["kind"] = Text(row, "kind"), ["status"] = Text(row, "status") });
            }
            return rows;
        }

        private JsonArray ReleaseWork(JsonElement release, string field)
        {
            var rows = new JsonArray();
            foreach (JsonElement row in SnapshotRows(release, field))
            {
                if (!Shown(row, "workOrder")) continue;
                carried.Add(Find(row, "result"));
                carried.Add(Find(row, "acceptance"));
                rows.Add(new JsonObject { ["key"] = Text(row, "key"), ["title"] = Text(row, "title"), ["outcome"] = Text(row, "outcome") });
            }
            return rows;
        }

        private bool Shown(JsonElement row, string identity)
        {
            string? key = Text(row, "key");
            if (key is not null && Find(row, identity) is { } order && !held.Contains(model.Latest(order).Id) && Clear(key + " " + Text(row, "title")))
            {
                carried.Add(order);
                return true;
            }
            if (key is not null) leftOut.Add(key);
            return false;
        }

        private bool Clear(string text) => screen.Refusal(text) is null && BlockedTerms.Introduced(principals, string.Empty, text) is null;

        private RecordEnvelope? Find(JsonElement row, string field) =>
            Text(row, field) is string id ? model.ById.GetValueOrDefault(id) : null;
    }
}
