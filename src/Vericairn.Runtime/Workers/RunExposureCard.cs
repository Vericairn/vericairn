// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

/// <summary>Exposure presentation only: counted facts stay complete in the signed intent and in the admission gate.</summary>
public static class RunExposureCard
{
    private const int SamplesPerKind = 4;
    private const int PageSize = 100;

    /// <summary>Renders the same bounded samples counted for status and reports whether the complete exposure is larger.</summary>
    public static (IReadOnlyList<string> Lines, bool Truncated) RecordedText(JsonElement? exposure)
    {
        if (Recorded(exposure) is not { } summary)
            return (RunExposurePresentation.Facts(null).ToArray(), false);

        List<string> lines = RunExposurePresentation.Facts(JsonSerializer.SerializeToElement(summary, ProtocolJson.Options)).ToList();
        JsonObject counts = summary["factCounts"]!.AsObject();
        if (counts.Count > 0)
            lines.Insert(1, "Exposure fact counts " + string.Join(", ", counts.Select(count => $"{count.Key} {count.Value}")));

        bool truncated = summary["factCount"]!.GetValue<int>() > summary["facts"]!.AsArray().Count
            || summary["handoffCount"]!.GetValue<int>() > summary["handoffs"]!.AsArray().Count;
        return (lines, truncated);
    }

    internal static JsonObject Facts<T>(IEnumerable<T> facts, Func<T, string?> kind, Func<T, JsonNode?> value, int? offset)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var shown = new JsonArray();
        int total = 0;
        foreach (T fact in facts)
        {
            string category = kind(fact) switch { "holds" => "holds", "reads" => "reads", "sends" => "sends", _ => "other" };
            int prior = counts.GetValueOrDefault(category);
            counts[category] = prior + 1;
            if (offset is int start ? total >= start && shown.Count < PageSize : prior < SamplesPerKind)
                shown.Add(value(fact));
            total++;
        }

        var report = new JsonObject
        {
            ["facts"] = shown,
            ["factCounts"] = new JsonObject(counts.Select(count => KeyValuePair.Create(count.Key, (JsonNode?)JsonValue.Create(count.Value)))),
            ["factCount"] = total,
        };
        if (offset is int from)
        {
            report["factOffset"] = from;
            if (from < total - shown.Count) report["nextFactOffset"] = from + shown.Count;
        }
        return report;
    }

    internal static JsonObject? Recorded(JsonElement? exposure, int? offset = null)
    {
        if (exposure is not { ValueKind: JsonValueKind.Object } report) return null;
        JsonObject card = Facts(Items(Child(report, "facts")), fact => Text(fact, "kind"), fact => JsonNode.Parse(fact.GetRawText()), offset);
        card["verdict"] = Text(report, "verdict");
        JsonElement handoffs = Child(report, "handoffs");
        card["handoffs"] = new JsonArray(Items(handoffs).Take(12).Select(reference => JsonNode.Parse(reference.GetRawText())).ToArray());
        card["handoffCount"] = handoffs.ValueKind == JsonValueKind.Array ? handoffs.GetArrayLength() : 0;
        card["labels"] = new JsonArray(Items(Child(report, "labels")).Take(12).Select(label => JsonNode.Parse(label.GetRawText())).ToArray());
        return card;
    }
}
