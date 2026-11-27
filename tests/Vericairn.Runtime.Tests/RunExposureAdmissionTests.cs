// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunExposureAdmissionTests
{
    [Theory]
    [InlineData(true, "operation.exposure")]
    [InlineData(null, "operation.exposure-unknown")]
    public void AdmissionRefusesBeforePreparingAnExposedRun(bool? standardToolsSend, string code)
    {
        using var run = new RunEstate(recordFormat: 3);
        run.Service.Providers.Register(new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = standardToolsSend });
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("exposed")) });

        RunResponse? refused = admission.Prepare(request, null, out var admitted, out var assigned);

        Assert.Equal(code, refused?.Problem?.Code);
        Assert.Null(admitted);
        Assert.Null(assigned);
        Assert.Contains(refused!.Problem!.Findings, fact => fact.Message.Contains("holds workspace paths", StringComparison.Ordinal));
        Assert.Contains(refused.Problem.Findings, fact => fact.Message.Contains("reads uncovered workspace commits", StringComparison.Ordinal));
        Assert.Contains(refused.Problem.Findings, fact => fact.Message.Contains("sends", StringComparison.Ordinal));
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("exposed")));
    }

    [Theory]
    [InlineData("codex", "read-only")]
    [InlineData("claude-code", "edit")]
    public void UnqualifiedRestrictedToolsAreRefusedBeforePreparing(string launcherId, string toolSet)
    {
        using var run = new RunEstate(recordFormat: 3);
        RunConfiguration configuration = run.Service.Providers.Launcher(launcherId)!.Configuration!;
        JsonObject policy = JsonNode.Parse(configuration.Policy.GetRawText())!.AsObject();
        policy["restrictions"] = new JsonObject { ["toolSet"] = toolSet };
        run.Service.WorkerOptions = run.Service.WorkerOptions with
        {
            Configurations = new Dictionary<string, RunConfiguration> { [launcherId] = configuration with { Policy = JsonSerializer.SerializeToElement(policy) } },
        };
        var request = new RunStartRequest(run.Assignment, launcherId, run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string> { ["command"] = FakeHarness.Setting(launcherId == "codex" ? "codex" : "claude", run.Report("restricted")) });

        RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object()).Prepare(request, null, out _, out _);

        Assert.Equal("operation.exposure-unknown", refused?.Problem?.Code);
        Assert.Contains("confinement qualification", refused!.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("restricted")));
    }

    [Fact]
    public void AnUnattendedKeyOfAnOrdinaryPersonRefusesEvenWithNoSendingTools()
    {
        using var run = new RunEstate(recordFormat: 3);
        string person = run.Estate.Add("principal", run.Estate.OperatorId, """{"kind":"human","name":"Contributor","roles":["contributor"]}""").Id;
        string device = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(person, "Contributor device", "file"))).Id;
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("custody")) });

        RunResponse? refused = admission.Prepare(request, null, out _, out _);

        Assert.Contains(device, refused?.Problem?.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("custody")));
    }
    [Fact]
    public void IntentRechecksCredentialsNamedDuringPreflight()
    {
        using var run = new RunEstate(recordFormat: 3);
        string author = run.Estate.OperatorId;
        string credential = RunEstate.Ok(run.Service.NewRecord(new("credential-reference", author,
            RunEstate.Json($$"""{"name":"fixture-credential","purpose":"Test reference.","kind":"other","holder":"{{author}}","store":"Fixture store","scopes":[],"status":"active","access":"write"}""")))).Id;
        RecordEnvelope assignment = run.Estate.Load().ById[run.Assignment];
        HookedLauncher.Install(run, () =>
        {
            JsonObject body = JsonNode.Parse(assignment.Body.GetRawText())!.AsObject();
            body["brief"]!["sources"] = new JsonArray(new JsonObject { ["type"] = "credential-reference", ["id"] = credential });
            RunEstate.Ok(run.Service.NewRecord(new("assignment", author, JsonSerializer.SerializeToElement(body),
                $"work-order:{assignment.Subject!.Id}:{assignment.Subject.Hash}", assignment.Id)));
            return null;
        });

        RunResponse refused = run.Start("claude-code", "claude", run.Report("credential-at-intent"));

        Assert.Equal("operation.exposure", refused.Problem?.Code);
        Assert.Contains(credential, refused.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("credential-at-intent")));
    }

    [Fact]
    public void AReadingIntentListsTheDevicesTheWorkerHoldsAndRecordsItsCheckoutHead()
    {
        using var run = new RunEstate(recordFormat: 3);
        var admission = RunAdmissionServiceTests.Admission(run, new object());

        var admitted = RunAdmissionServiceTests.Prepare(run, admission);

        JsonElement exposure = run.Estate.Load().ById[admitted.Intent.Id].Body.GetProperty("execution").GetProperty("exposure");
        Assert.Equal("pass", exposure.GetProperty("verdict").GetString());
        Assert.Equal(admitted.Workspace.Commit, exposure.GetProperty("workspaceBase").GetString());
        Assert.Equal(run.BuilderDevice, Assert.Single(exposure.GetProperty("listedDevices").EnumerateArray()).GetString());
        Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => fact.GetProperty("kind").GetString() == "reads"
            && fact.GetProperty("state").GetString() == "present");
    }
}
