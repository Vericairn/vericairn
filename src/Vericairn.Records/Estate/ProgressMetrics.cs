// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

internal static class ProgressMetrics
{
    internal static bool TryWindow(string? from, string? to, out DateTimeOffset start, out DateTimeOffset end)
    {
        start = end = default;
        if (!RecordParser.IsTimestamp(from) || !RecordParser.IsTimestamp(to)) return false;
        start = DateTimeOffset.Parse(from!, CultureInfo.InvariantCulture);
        end = DateTimeOffset.Parse(to!, CultureInfo.InvariantCulture);
        return start < end;
    }

    internal static JsonObject Render(EstateModel model, DateTimeOffset from, DateTimeOffset to, ICollection<RecordEnvelope>? counted = null)
    {
        int decisions = 0, acceptances = 0, results = 0, merges = 0, placed = 0, moved = 0;
        foreach (RecordEnvelope record in model.CountingRecords)
        {
            if (record.AtTime < from || record.AtTime >= to) continue;
            switch (record.Type)
            {
                case "decision": Add(ref decisions, record); break;
                case "acceptance": Add(ref acceptances, record); break;
                case "result": Add(ref results, record); break;
                case "operation" when EstateModel.BodyString(record, "action") == "change-merge"
                    && EstateModel.BodyString(record, "status") == "observed-success":
                    Add(ref merges, record);
                    break;
                case "work-order":
                    var current = ReleasePlacement(record);
                    RecordEnvelope? predecessor = record.Supersedes is { } id && model.SupersededBy.TryGetValue(id, out string? successor) && successor == record.Id
                        ? model.ById[id] : null;
                    var previous = predecessor is null ? null : ReleasePlacement(predecessor);
                    if (current == previous) break;
                    if (previous is null) Add(ref placed, record);
                    else Add(ref moved, record);
                    if (predecessor is not null) counted?.Add(predecessor);
                    break;
            }
        }

        return new JsonObject
        {
            ["format"] = "vericairn.metrics/1",
            ["window"] = new JsonObject { ["from"] = RecordParser.FormatTimestamp(from), ["to"] = RecordParser.FormatTimestamp(to) },
            ["counts"] = new JsonArray(
                Count("decisions", decisions, "Each counting decision record, including revisions, by record time."),
                Count("acceptances", acceptances, "Each counting acceptance record, including revisions, by record time."),
                Count("results", results, "Each counting result record, including revisions, by record time."),
                Count("mergesRecorded", merges, "Each counting change-merge operation revision with status observed-success, by record time."),
                Count("workOrdersPlaced", placed, "Each counting work-order record entering a release placement from no release placement, by record time."),
                Count("workOrdersMoved", moved, "Each counting work-order revision changing or leaving its previous release placement, by record time.")),
        };

        void Add(ref int total, RecordEnvelope record)
        {
            total++;
            counted?.Add(record);
        }
    }

    private static JsonObject Count(string key, int count, string definition) =>
        new() { ["key"] = key, ["count"] = count, ["definition"] = definition };

    private static (string Carrier, string Product, string Version)? ReleasePlacement(RecordEnvelope record)
    {
        if (!record.Body.TryGetProperty("placement", out JsonElement placement) || placement.ValueKind != JsonValueKind.Object
            || PolicyRecords.Text(placement, "kind") != "release"
            || PolicyRecords.Text(placement, "carrier") is not { } carrier
            || PolicyRecords.Text(placement, "product") is not { } product
            || PolicyRecords.Text(placement, "version") is not { } version) return null;
        return (carrier, product, version);
    }
}
