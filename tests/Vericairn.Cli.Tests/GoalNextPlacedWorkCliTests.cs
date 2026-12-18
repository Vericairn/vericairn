// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public class GoalNextPlacedWorkCliTests
{
    [Fact]
    public void GoalNextShowsAndDropsPlacedWorkInTextAndJson()
    {
        using var run = new ReleaseFlowFixture();
        RecordEnvelope third = run.Add("work-order", run.Order("WORK-3", placed: true));
        foreach (RecordEnvelope member in new[] { run.First, run.Second, third })
        {
            run.Add("work-status", new JsonObject { ["status"] = "submitted", ["note"] = "Waiting for acceptance." }, subject: member.Reference);
        }

        AssertPlacedWork(["WORK-1", "WORK-2", "WORK-3"], "Accept the current revision");
        run.Accept(run.Second);
        AssertPlacedWork(["WORK-1", "WORK-3"], "Change the work state from submitted, for example by accepting the current revision");
        run.Accept(run.First);
        run.Accept(third);
        AssertPlacedWork([]);

        void AssertPlacedWork(string[] keys, string? action = null)
        {
            string root = run.Estate.Root;
            string id = run.Goal.Id;
            string[] lines = CliHarness.Ok("--estate", root, "goal", "next", id).Out.Split('\n');
            int start = Array.FindIndex(lines, line => line.StartsWith("    1. placed-work  ", StringComparison.Ordinal));
            int end = Array.FindIndex(lines, line => line.StartsWith("    2. docs-before-freeze  ", StringComparison.Ordinal));
            Assert.True(start >= 0 && end > start);
            Assert.Equal(keys.Select(key => $"         {key}  Order {key} [submitted]; waits on Test Operator; {action}"),
                lines.Where(line => line.StartsWith("         WORK-", StringComparison.Ordinal)));
            Assert.All(lines.Where(line => line.StartsWith("         WORK-", StringComparison.Ordinal)),
                line => Assert.Contains(line, lines[(start + 1)..end]));

            JsonElement routed = CliHarness.Ok("--estate", root, "--json", "goal", "next", id).Json;
            JsonElement step = Assert.Single(routed.GetProperty("steps").EnumerateArray(), s => s.GetProperty("key").GetString() == "placed-work");
            Assert.Equal(keys.Select(key => (key, "Order " + key, "submitted", run.Estate.OperatorId, "Test Operator", action)),
                step.GetProperty("waitingWork").EnumerateArray().Select(row =>
                    (row.GetProperty("key").GetString()!, row.GetProperty("title").GetString()!, row.GetProperty("state").GetString()!,
                     row.GetProperty("waitsOn").GetString()!, row.GetProperty("waitsOnName").GetString()!, row.GetProperty("action").GetString())));
            Assert.Equal(keys.Length == 0, step.GetProperty("status").GetString() == "done");
        }
    }
}
