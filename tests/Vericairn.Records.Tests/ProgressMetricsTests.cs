// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed class ProgressMetricsTests
{
    [Fact]
    public void CountsRecordActivityAcrossWindowBoundariesUsingCountingHistory()
    {
        var start = new DateTimeOffset(2026, 11, 11, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = start.AddSeconds(12);
        const string release1 = """{"placement":{"kind":"release","carrier":"first","product":"widget","version":"1.0.0"}}""";
        const string release2 = """{"placement":{"kind":"release","carrier":"second","product":"widget","version":"2.0.0"}}""";
        const string backlog = """{"placement":{"kind":"backlog","key":"later"}}""";
        RecordEnvelope[] history =
        [
            Record("decision", "early", -2),
            Record("work-order", "original", -1, release1),
            Record("decision", "first", 0),
            Record("decision", "revision", 1, previous: "first"),
            Record("acceptance", "acceptance", 2),
            Record("result", "result", 3),
            Record("operation", "started", 4, """{"action":"change-merge","status":"dispatched"}"""),
            Record("operation", "merged", 5, """{"action":"change-merge","status":"observed-success"}""", "started"),
            Record("operation", "failed", 6, """{"action":"change-merge","status":"known-failure"}"""),
            Record("operation", "opened", 6, """{"action":"change-open","status":"observed-success"}"""),
            Record("work-order", "unplaced", 6, backlog),
            Record("work-order", "placed", 7, release1, "unplaced"),
            Record("work-order", "new-direct", 8, release1),
            Record("work-order", "moved", 9, release2, "original"),
            Record("work-order", "edited", 10, release2, "moved"),
            Record("work-order", "removed", 11, backlog, "edited"),
            Record("decision", "excluded", 11),
            Record("decision", "end", 12),
            Record("work-order", "later", 13, release1, "removed"),
        ];
        using var estate = new TestEstate();
        Dictionary<string, string> successors = history.Where(r => r.Supersedes is not null)
            .ToDictionary(r => r.Supersedes!, r => r.Id, StringComparer.Ordinal);
        var model = new EstateModel(estate.Root, history, history.ToDictionary(r => r.Id, StringComparer.Ordinal), successors, new FindingList());
        model.ApplyCounting(estate.Load().Trust, new HashSet<string>(StringComparer.Ordinal) { "excluded" }, successors);

        JsonObject report = ProgressMetrics.Render(model, start, end);

        Assert.Equal("vericairn.metrics/1", report["format"]!.GetValue<string>());
        Assert.Equal("2026-11-11T00:00:00Z", report["window"]!["from"]!.GetValue<string>());
        Assert.Equal("2026-11-11T00:00:12Z", report["window"]!["to"]!.GetValue<string>());
        Assert.Collection(report["counts"]!.AsArray(),
            metric => Count(metric, "decisions", 2),
            metric => Count(metric, "acceptances", 1),
            metric => Count(metric, "results", 1),
            metric => Count(metric, "mergesRecorded", 1),
            metric => Count(metric, "workOrdersPlaced", 2),
            metric => Count(metric, "workOrdersMoved", 2));
        Assert.All(ProgressMetrics.Render(model, end.AddDays(1), end.AddDays(2))["counts"]!.AsArray(),
            metric => Assert.Equal(0, metric!["count"]!.GetValue<int>()));

        RecordEnvelope Record(string type, string id, int seconds, string body = "{}", string? previous = null) =>
            new(type, id, RecordParser.FormatTimestamp(start.AddSeconds(seconds)), "test", null, previous,
                JsonSerializer.Deserialize<JsonElement>(body), "", "", [], 3);
    }

    private static void Count(JsonNode? metric, string key, int expected)
    {
        Assert.Equal(key, metric!["key"]!.GetValue<string>());
        Assert.Equal(expected, metric["count"]!.GetValue<int>());
        Assert.False(string.IsNullOrWhiteSpace(metric["definition"]!.GetValue<string>()));
    }
}
