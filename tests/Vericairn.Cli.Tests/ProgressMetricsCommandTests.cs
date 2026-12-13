// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Model;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ProgressMetricsCommandTests
{
    private const string From = "2026-11-11T00:00:00Z";
    private const string To = "2026-11-12T00:00:00Z";

    [Fact]
    public void ReadsASignedDecisionFromTheSelectedEstateAsMetricsJson()
    {
        string root = CliHarness.TempDirectory("progress-metrics");
        string scratch = CliHarness.TempDirectory("progress-metrics-inputs");
        try
        {
            string writer = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example",
                "--slug", "example", "--purpose", "Progress.", "--operator-name", "Operator", "--organization", "Example",
                "--commit", "0123456789abcdef0123456789abcdef01234567").Json.GetProperty("operator").GetString()!;
            DateTimeOffset now = DateTimeOffset.UtcNow.AddSeconds(1);
            string from = RecordParser.FormatTimestamp(now);
            string to = RecordParser.FormatTimestamp(now.AddDays(1));
            CliHarness.Ok("--estate", root, "--json", "records", "new", "decision", "--by", writer, "--at", from,
                "--body", CliHarness.WriteJson(scratch, "decision.json", $$"""
                {"title":"Choose blue","summary":"Blue.","statement":"Use blue.","decidedBy":"{{writer}}","decidedAt":"{{from}}",
                "stake":"low","affects":[],"effects":["Use blue."],"notAuthorized":[]}
                """));

            var result = CliHarness.Ok("--estate", root, "progress", "metrics", "--from", from, "--to", to);
            JsonElement json = result.Json;
            Assert.Equal("vericairn.metrics/1", json.GetProperty("format").GetString());
            Assert.Equal(1, json.GetProperty("counts").EnumerateArray()
                .Single(row => row.GetProperty("key").GetString() == "decisions").GetProperty("count").GetInt32());
            Assert.Equal(result.Out, CliHarness.Ok("--estate", root, "--json", "progress", "metrics", "--from", from, "--to", to).Out);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Theory]
    [InlineData("2026-11-11", To)]
    [InlineData("2026-11-11T00:00:00-06:00", To)]
    [InlineData(From, From)]
    [InlineData(To, From)]
    public void RefusesAMalformedOrEmptyWindow(string from, string to)
    {
        var outcome = CliHarness.Run("progress", "metrics", "--from", from, "--to", to);
        Assert.NotEqual(0, outcome.Code);
        Assert.Empty(outcome.Out);
        Assert.Contains("--from earlier than --to", outcome.Err, StringComparison.Ordinal);
    }
}
