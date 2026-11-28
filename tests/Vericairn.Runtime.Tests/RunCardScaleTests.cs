// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class RunCardScaleTests
{
    [Fact]
    public void GoalNextSkipsAcceptedAndBlockedPreviewsWithLargeLegacyHistory()
    {
        using var flow = new FlowFixture(run: false);
        string person = flow.Estate.OperatorId;
        string builder = flow.Estate.BuilderId;
        var input = new JsonArray();
        for (int n = 0; n < 8; n++) input.Add(PolicyFixture.Ref(flow.Marked($"SOURCE-{n}")));
        JsonObject goalBody = flow.GoalBody(until: "draft", roles: new JsonArray(FlowFixture.Role("writer", person)));
        goalBody["inputs"] = input;
        RecordEnvelope goal = flow.Add("goal", goalBody);
        flow.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activated for the test." }, subject: goal.Reference);
        RecordEnvelope assignment = flow.Assign("draft", person);
        flow.Result(assignment, "completed", ("lyrics", FlowFixture.Hash('a'), "text/markdown"));

        // Pre-upgrade standalone runs have no exposure receipts. Each one contributes two facts to each of the signed sources.
        var legacy = new JsonObject
        {
            ["provider"] = "stand-in", ["action"] = "agent-run", ["intent"] = "Carry one old assignment.",
            ["target"] = new JsonObject { ["assignment"] = assignment.Id, ["principal"] = builder, ["workspace"] = "song" },
            ["status"] = "not-started", ["cap"] = new JsonObject { ["wallMinutes"] = 1 }, ["evidence"] = new JsonArray(),
        };
        for (int n = 0; n < 2_000; n++)
        {
            legacy["identity"] = $"legacy:{n}";
            flow.Policies.Add("operation", legacy, sign: false);
        }

        using var service = EstateService.Open(flow.Estate.Root);
        EstateModel model = service.Session.Load();
        var sources = new Vericairn.Runtime.Workers.RunExposure();
        sources.FromRecords(model, new Vericairn.Runtime.Workers.ExposureOrigins(model, _ => null),
            true, false, assignment, flow.Work, goal, default);
        Assert.True(sources.Card("pass", null)["factCount"]!.GetValue<int>() > 20_000);

        var clock = Stopwatch.StartNew();
        NextResponse next = service.GoalNext(goal.Id)!;
        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"Goal next took {clock.Elapsed} with an already accepted step.");
        Assert.True(Encoding.UTF8.GetByteCount(next.Json.GetRawText()) < 32_000);
        JsonElement draft = Assert.Single(next.Json.GetProperty("steps").EnumerateArray(), step => step.GetProperty("key").GetString() == "draft");
        Assert.Equal("done", draft.GetProperty("status").GetString());
        Assert.False(next.Json.TryGetProperty("runCards", out JsonElement cards) && cards.GetArrayLength() > 0);
    }

    [Fact]
    public void AnExactRunExposesFullFactsInBoundedPagesWhileItsCardCountsThem()
    {
        using var run = new RunEstate(recordFormat: 3);
        RecordEnvelope assignment = run.Estate.Load().ById[run.Assignment];
        const int count = 23_000;
        var facts = new JsonArray();
        for (int n = 0; n < count; n++)
            facts.Add(new JsonObject { ["kind"] = "reads", ["name"] = "old fact", ["source"] = $"old source {n}", ["state"] = "unknown" });
        var body = new JsonObject
        {
            ["provider"] = "stand-in", ["action"] = "agent-run", ["identity"] = "large-run-card", ["intent"] = "Carry an old assignment.",
            ["target"] = new JsonObject { ["assignment"] = run.Assignment, ["principal"] = run.Estate.BuilderId, ["workspace"] = "widget", ["goal"] = run.Goal },
            ["status"] = "not-started", ["evidence"] = new JsonArray(), ["cap"] = new JsonObject { ["wallMinutes"] = 1 },
            ["execution"] = new JsonObject { ["exposure"] = new JsonObject { ["facts"] = facts, ["verdict"] = "pass" } },
        };
        RecordEnvelope intent = run.Estate.Add("operation", run.Estate.OperatorId, body.ToJsonString(), assignment.Reference);
        JsonElement summary = Exposure(run.Service.GoalNext(run.Goal)!);
        Assert.Equal(count, summary.GetProperty("factCount").GetInt32());
        Assert.Equal(count, summary.GetProperty("factCounts").GetProperty("reads").GetInt32());
        Assert.Equal(4, summary.GetProperty("facts").GetArrayLength());
        JsonElement page = Exposure(run.Service.GoalNext(run.Goal, intent.Id, 0)!);
        Assert.Equal(100, page.GetProperty("facts").GetArrayLength());
        Assert.Equal(100, page.GetProperty("nextFactOffset").GetInt32());
        JsonElement last = Exposure(run.Service.GoalNext(run.Goal, intent.Id, count - 2)!);
        Assert.Equal(2, last.GetProperty("facts").GetArrayLength());
        Assert.False(last.TryGetProperty("nextFactOffset", out _));
        Assert.Equal("old source 22999", last.GetProperty("facts")[1].GetProperty("source").GetString());
    }

    private static JsonElement Exposure(NextResponse response) =>
        Assert.Single(response.Json.GetProperty("runCards").EnumerateArray()).GetProperty("exposure");
}
