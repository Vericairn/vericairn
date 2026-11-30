// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ExposureOutputTests
{
    [Fact]
    public void WorkerRunsSummarizesLargeExposureAndPreservesEveryFactInJson()
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        string[] kinds = ["holds", "reads", "sends"];
        JsonElement execution = JsonSerializer.SerializeToElement(new
        {
            exposure = new
            {
                verdict = "pass",
                facts = Enumerable.Range(0, 23_000).Select(index => new
                {
                    kind = kinds[index % kinds.Length], name = $"fact-{index}", state = "present", source = "operator fixture",
                }),
            },
        }, ProtocolJson.Options);
        JsonElement cap = JsonSerializer.SerializeToElement(new { wallMinutes = 10 });
        var row = new RunRow("fixture-run", "fixture-run", "stand-in", estate.BuilderId, null, null, "workspace", "not-started",
            cap, null, cap, null, null, false, false, Execution: execution);
        var runs = new RunsResponse([row], []);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedRunsApi>();
        ((FixedRunsApi)api).Target = service;
        ((FixedRunsApi)api).Response = runs;

        CliHarness.Outcome text = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "worker", "runs");
        Assert.Equal(0, text.Code);
        string[] lines = text.Out.Split('\n');
        Assert.InRange(lines.Length, 1, 40);
        foreach (string kind in kinds)
            Assert.Equal(4, lines.Count(line => line.StartsWith($"  {kind} fact-", StringComparison.Ordinal)));
        Assert.Contains("holds 7667, reads 7667, sends 7666", text.Out, StringComparison.Ordinal);
        Assert.Contains("vericairn --json worker runs", text.Out, StringComparison.Ordinal);

        CliHarness.Outcome json = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "--json", "worker", "runs");
        Assert.Equal(0, json.Code);
        Assert.Equal(23_000, json.Json.GetProperty("runs")[0].GetProperty("execution").GetProperty("exposure").GetProperty("facts").GetArrayLength());
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(runs, ProtocolJson.Options), json.Json));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FollowedRunsSummarizeSettledExposureAndPreserveEveryFactInJson(bool goalStep)
    {
        const int count = 60;
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        JsonElement execution = PolicyFixture.Element(new JsonObject { ["exposure"] = new JsonObject
            { ["verdict"] = "pass", ["facts"] = Facts(count) } });
        JsonElement cap = JsonSerializer.SerializeToElement(new { wallMinutes = 10 });
        string goal = Ulid.NewUlid().Value;
        string assignment = Ulid.NewUlid().Value;
        string run = Ulid.NewUlid().Value;
        var row = new RunRow(run, run, "stand-in", estate.BuilderId, assignment, goal, "workspace", "observed-success",
            cap, cap, cap, null, null, false, false, Execution: execution);
        var started = new RunResponse(run, "dispatched", "The fixture launched.", true, Cap: cap, Workspace: "workspace");
        var step = new GoalStepResponse(goal, "run", "The fixture took a step.", true, Step: "draft", Route: "agent", Run: started);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FixedRunsApi>();
        var proxy = (FixedRunsApi)api;
        proxy.Target = service;
        proxy.Response = new RunsResponse([row], []);
        proxy.Started = started;
        proxy.Step = step;
        string[] command = goalStep
            ? ["goal", "step", goal, "--by", estate.OperatorId]
            : ["worker", "run", assignment, "--launcher", "generic", "--agent", estate.BuilderId,
                "--by", estate.OperatorId, "--repository", Ulid.NewUlid().Value];

        CliHarness.Outcome text = CliHarness.RunWithApi(api, null, ["--estate", estate.Root, .. command]);
        Assert.Equal(0, text.Code);
        Assert.Contains($"run {run}  observed-success", text.Out, StringComparison.Ordinal);
        AssertExposureSummary(text.Out, "worker runs");
        Assert.InRange(text.Out.Split('\n').Length, 1, 35);

        CliHarness.Outcome json = CliHarness.RunWithApi(api, null, ["--estate", estate.Root, "--json", .. command]);
        Assert.Equal(0, json.Code);
        JsonElement settled = goalStep ? json.Json.GetProperty("settled") : json.Json;
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(row, ProtocolJson.Options), settled));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StopTextSummarizesExposureAndJsonPreservesIt(bool status)
    {
        const int count = 60;
        _ = CliHarness.Run("--help");
        using var fixture = new PolicyFixture();
        JsonObject body = ExposureStopFixture.Operation();
        body["exposure"]!["facts"] = Facts(count);
        RecordEnvelope operation = fixture.Add("operation", body);
        RecordEnvelope request = fixture.Add("operator-request", ExposureStopFixture.Request(fixture.Estate), subject: operation.Reference);
        var findings = fixture.Estate.Load().Findings;
        Assert.False(findings.HasErrors, string.Join('\n', findings));
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        string[] command = status ? ["status"] : ["worker", "runs"];
        string root = fixture.Estate.Root;

        CliHarness.Outcome text = CliHarness.RunWithApi(service, null, ["--estate", root, .. command]);
        Assert.Equal(0, text.Code);
        Assert.Contains("Exposure stops", text.Out, StringComparison.Ordinal);
        Assert.Contains(ExposureStopFixture.Reason, text.Out, StringComparison.Ordinal);
        AssertExposureSummary(text.Out, status ? "status" : "worker runs");

        CliHarness.Outcome json = CliHarness.RunWithApi(service, null, ["--estate", root, "--json", .. command]);
        Assert.Equal(0, json.Code);
        JsonElement stop = Assert.Single(json.Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(request.Id, stop.GetProperty("request").GetProperty("id").GetString());
        Assert.True(JsonElement.DeepEquals(operation.Body.GetProperty("exposure"), stop.GetProperty("exposure")));
    }

    [Fact]
    public void StatusAndWorkerRunsPrintOpenReadingRunsLocalRefusalsAndCodedFences()
    {
        _ = CliHarness.Run("--help");
        using var flow = new FlowFixture();
        RecordEnvelope assignment = flow.Assign("draft", flow.Estate.BuilderId);
        string machine = Guid.NewGuid().ToString("N");
        RecordEnvelope intent = flow.Add("operation", new JsonObject
        {
            ["provider"] = "stand-in", ["action"] = "agent-run", ["identity"] = "cli-exposure-run", ["intent"] = "Carry the draft.",
            ["target"] = new JsonObject
            {
                ["assignment"] = assignment.Id, ["principal"] = flow.Estate.BuilderId, ["workspace"] = "song",
                ["goal"] = flow.Goal.Id, ["machine"] = machine,
            },
            ["status"] = "not-started", ["evidence"] = new JsonArray(), ["cap"] = new JsonObject { ["wallMinutes"] = 10, ["attemptsPerStep"] = 2 },
        });
        string root = flow.Estate.Root;
        using var service = EstateService.Open(root);
        var refusal = new ExposureRefusalRow(intent.At, flow.Goal.Id, assignment.Id, "draft", "operation.exposure",
            "The proposed run's exposure prevented admission.",
            [new FindingDto("error", "operation.exposure", "fixture repository", "The step could send and holds and reads material.")]);
        service.Session.Live.SetMeta("worker-exposure-refusals", JsonSerializer.Serialize(new[] { refusal }, ProtocolJson.Options));

        CliHarness.Outcome status = CliHarness.RunWithApi(service, null, "--estate", root, "status");
        CliHarness.Outcome worker = CliHarness.RunWithApi(service, null, "--estate", root, "worker", "runs");
        Assert.Equal(0, worker.Code);
        Assert.Contains("Agent run exposure", status.Out, StringComparison.Ordinal);
        Assert.Contains("worker installation " + machine, worker.Out, StringComparison.Ordinal);
        Assert.Contains("fenced: [operation.budget]", worker.Out, StringComparison.Ordinal);
        foreach (string text in new[] { status.Out, worker.Out })
        {
            Assert.Contains("Open reading runs by machine", text, StringComparison.Ordinal);
            Assert.Contains(intent.Id, text, StringComparison.Ordinal);
            Assert.Contains("Recent exposure refusals (this machine)", text, StringComparison.Ordinal);
            Assert.Contains("operation.exposure", text, StringComparison.Ordinal);
            Assert.Contains("draft", text, StringComparison.Ordinal);
            Assert.Contains("Source fixture repository.", text, StringComparison.Ordinal);
        }
    }

    private static JsonArray Facts(int count)
    {
        string[] kinds = ["holds", "reads", "sends"];
        return new(Enumerable.Range(0, count).Select(index => (JsonNode)new JsonObject
        {
            ["kind"] = kinds[index % kinds.Length], ["name"] = $"fact-{index}", ["state"] = "present", ["source"] = "operator fixture",
        }).ToArray());
    }

    private static void AssertExposureSummary(string text, string command)
    {
        string[] lines = text.Split('\n');
        foreach (string kind in new[] { "holds", "reads", "sends" })
            Assert.Equal(4, lines.Count(line => line.TrimStart().StartsWith($"{kind} fact-", StringComparison.Ordinal)));
        Assert.Contains("Exposure fact counts holds 20, reads 20, sends 20", text, StringComparison.Ordinal);
        Assert.Contains("vericairn --json " + command, text, StringComparison.Ordinal);
    }

    public class FixedRunsApi : DispatchProxy
    {
        internal IEstateApi Target { get; set; } = null!;
        internal RunsResponse Response { get; set; } = null!;
        internal RunResponse? Started { get; set; }
        internal GoalStepResponse? Step { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IEstateApi.Runs) => Response,
            nameof(IEstateApi.RunsAsync) => Task.FromResult(Response),
            nameof(IEstateApi.RunStartAsync) when Started is { } started => Task.FromResult(started),
            nameof(IEstateApi.GoalStepAsync) when Step is { } step => Task.FromResult(step),
            _ => targetMethod.Invoke(Target, args),
        };
    }
}
