// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ExposureOutputTests
{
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
}
