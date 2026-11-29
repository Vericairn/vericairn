// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunExposureAdmissionTests
{
    [Fact]
    public void TheBrowserChannelsOfAnEffectComeFromItsNestedRoute()
    {
        using var run = new RunEstate(recordFormat: 3);
        JsonObject flow = FlowFixture.Song();
        JsonObject upload = FlowFixture.Step("upload", "effect", "writer", done: new JsonArray(FlowFixture.Marker("UPLOADED")));
        upload["effect"] = new JsonObject { ["route"] = "browser" };
        flow["steps"] = new JsonArray(upload);
        string goal = FlowStepRoutingTests.Run(run, flow);
        EstateModel model = run.Estate.Load();
        RecordEnvelope selected = model.ById[goal];
        RecordEnvelope order = WorkView.FindOrder(model, "SONG-1")!;
        var assignment = new RecordEnvelope("assignment", run.Assignment, selected.At, run.Estate.OperatorId, order.Reference, null,
            RunEstate.Json("""{"step":{"key":"upload"}}"""), order.ComputedHash, order.ComputedHash, [], 3);

        RunExposure exposure = RunAdmissionServiceTests.Admission(run, new object())
            .Exposure(model, assignment, order, selected, null, null, launches: false);

        JsonElement[] facts = JsonSerializer.SerializeToElement(exposure.Document).GetProperty("facts").EnumerateArray().ToArray();
        Assert.Contains(facts, fact => BrowserFact(fact, "holds", "browser sign-in", "unknown"));
        Assert.Contains(facts, fact => BrowserFact(fact, "reads", "browser tools", "present"));
        Assert.Contains(facts, fact => BrowserFact(fact, "sends", "browser tools", "present"));

        static bool BrowserFact(JsonElement fact, string kind, string name, string state) =>
            fact.GetProperty("kind").GetString() == kind && fact.GetProperty("name").GetString() == name
            && fact.GetProperty("state").GetString() == state;
    }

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

        RunResponse? refused = admission.Prepare(request, null, out var admitted, out var assigned, out _);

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

        RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object()).Prepare(request, null, out _, out _, out _);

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

        RunResponse? refused = admission.Prepare(request, null, out _, out _, out _);

        Assert.Contains(device, refused?.Problem?.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("custody")));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheReadingIntentAndCustodyCheckIncludeDevicesCreatedForAnotherEstate(bool belongsToPerson)
    {
        using var run = new RunEstate(recordFormat: 3);
        using var other = new TestEstate(recordFormat: 3);
        using var service = EstateService.Open(other.Root);
        string device = RunEstate.Ok(service.DeviceCreate(new DeviceCreateRequest(
            belongsToPerson ? other.OperatorId : other.BuilderId, "Other estate device", "file"))).Id;
        var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("machine-devices")) });

        try
        {
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object()).Prepare(request, null, out var admitted, out _, out _);

            if (belongsToPerson)
            {
                Assert.Null(admitted);
                Assert.Contains(device, refused?.Problem?.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Null(refused);
                JsonElement exposure = run.Estate.Load().ById[admitted!.Intent.Id].Body.GetProperty("execution").GetProperty("exposure");
                Assert.Contains(exposure.GetProperty("listedDevices").EnumerateArray(), entry => entry.GetString() == device);
            }
        }
        finally
        {
            new FileKeyStore(VericairnHome.Path()).Remove(device);
        }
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
    public void AnUnconfinedRunCountsRetainedOriginalsEvenWhenNoRecordNamesTheText()
    {
        using var run = new RunEstate(recordFormat: 3);
        RunResponse earlier = run.Start("generic", "generic", run.Report("earlier"));
        Assert.True(earlier.Ok, earlier.Message);
        run.Settled(earlier.Run);
        var directory = new RunDirectory(run.Service.Session.Manifest.Estate, earlier.Run);
        RunSources.Start(directory);
        Assert.True(RunSources.Retrieved(directory, new HarnessToolResult("fixture", "Retained outside words."), DateTimeOffset.UtcNow));

        run.Service.Providers.Register(new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = true });
        RunResponse refused = run.Start("generic", "generic", run.Report("later"));

        Assert.Equal("operation.exposure", refused.Problem?.Code);
        Assert.Contains(refused.Problem!.Findings, fact => fact.Location.Contains(earlier.Run, StringComparison.Ordinal)
            && fact.Message.Contains("retained outside text on disk", StringComparison.Ordinal));
        Assert.False(File.Exists(run.Report("later")));
    }

    [Fact]
    public void AnUnboundAgentsInterimProgressNoteContributesAnOutsideRead()
    {
        using var run = new RunEstate(recordFormat: 3);
        string attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(run.Assignment, run.Estate.BuilderId, "widget", "Build the widget."))).Id;
        WorkProgressResponse progress = run.Service.WorkProgress(new WorkProgressRequest(attempt, run.Estate.BuilderId, "build", "This is an interim note."));
        Assert.True(progress.Ok, progress.Problem?.Message);
        Assert.Null(progress.Written);
        run.Service.Providers.Register(new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = true });

        RunResponse refused = run.Start("generic", "generic", run.Report("progress-exposure"));

        Assert.Contains(refused.Problem!.Findings, fact => fact.Location.Contains(attempt, StringComparison.Ordinal)
            && fact.Message.Contains("outside-derived progress note on disk", StringComparison.Ordinal));
        Assert.False(File.Exists(run.Report("progress-exposure")));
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
