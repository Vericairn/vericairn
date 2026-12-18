// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunExposureJourneyTests
{
    [Trait("Journey", "J136")]
    [Theory]
    [InlineData(false, "public", "same-user file reach", false, false)]
    [InlineData(true, "private", "private records", false, false)]
    [InlineData(true, "public", null, false, false)]
    [InlineData(true, "public", null, true, false)]
    [InlineData(true, "public", null, true, true)]
    public void RetrievalRequiresQualifiedIsolationAndPublicInputs(bool qualified, string estateVisibility, string? refusal, bool localAddress, bool reusedActionId)
    {
        JsonObject brief = JsonNode.Parse(RunEstate.Brief)!.AsObject();
        brief["retrieval"] = "public";
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, brief: brief.ToJsonString(), workspaceVisibility: "public");
        run.Service.Providers.Register(new GitCommandAdapter());
        RunEstate.Git(run.Estate.Root, "init", "-q", "-b", "main");
        RunEstate.Git(run.Estate.Root, "commit", "-q", "--allow-empty", "-m", "The estate's first commit");
        string root = RunEstate.Git(run.Estate.Root, "rev-parse", "HEAD");
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("resource", run.Estate.OperatorId, RunEstate.Json($$"""
            {"kind":"repository","name":"estate","role":"The estate's records.","location":{"rootCommit":"{{root}}"},"visibility":"{{estateVisibility}}"}
            """))));

        var launcher = new JourneyLauncher(retrieval: true);
        run.Service.Providers.Register(launcher);
        ConfigureBriefReach(run, launcher);
        CreateRunDevice(run);
        if (qualified) launcher.Qualify(run);
        RemoveOperatorKey(run);
        string report = run.Report("retrieval");

        string scenario = reusedActionId ? "claude-fetch-reused-id" : localAddress ? "claude-fetch-local" : "claude-fetch";
        RunResponse started = run.Start(launcher.Launcher, scenario, report);

        if (refusal is not null)
        {
            Assert.True(started.Problem?.Code.StartsWith("operation.exposure", StringComparison.Ordinal) == true, started.Message);
            Assert.Contains(refusal, started.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(report));
            Assert.Empty(run.Service.Runs().Runs);
            return;
        }

        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        JsonElement execution = Execution(run, started.Run);
        if (localAddress)
        {
            Assert.Equal("known-failure", settled.Status);
            Assert.Contains(settled.Signals!, signal => signal.Code == "network" && signal.Severity == "critical");
            Assert.Contains("address that is not public", settled.Stop!.Reason, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("observed-success", settled.Status);
            Assert.DoesNotContain(settled.Signals ?? [], signal => signal.Code == "network");
            string pin = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(settled.RetainedSourcePins));
            ContextReadResponse read = run.Service.ContextRead(pin);
            Assert.Equal("mcp.exposure", read.Problem?.Code);
            Assert.Null(read.Content);
        }
        if (reusedActionId)
        {
            var directory = new RunDirectory(run.Service.Session.Manifest.Estate, started.Run);
            JsonElement sources = JsonSerializer.SerializeToElement(RunSources.Read(directory));
            Assert.Equal(2, sources.GetProperty("count").GetInt32());
            Assert.False(sources.GetProperty("complete").GetBoolean());
            Assert.Equal("https://example.org/guide", sources.GetProperty("sources")[0].GetProperty("address").GetString());
            Assert.Equal("http://127.0.0.1/guide", sources.GetProperty("sources")[1].GetProperty("address").GetString());
        }
        Assert.Equal(localAddress, HarnessConfinement.IsUnverified(run.Estate.Load(), execution.GetProperty("confinement")));
        Assert.Equal("brief", execution.GetProperty("recordReach").GetString());
        Assert.Equal("retrieval", execution.GetProperty("toolSet").GetString());
        Assert.True(execution.TryGetProperty("confinement", out _));
        Assert.Empty(execution.GetProperty("exposure").GetProperty("listedDevices").EnumerateArray());
        Assert.Contains("WebFetch", Tools(report));
    }

    [Trait("Journey", "J137")]
    [Fact]
    public void AReadingTriagersLaunchHasNoShellFileWritesOrWebTools()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, workspaceVisibility: "public");
        string issue = OutsideIssue(run);
        string goal = Triager(run, run.Estate.BuilderId, issue);
        string device = CreateRunDevice(run);
        run.Service.Providers.Register(new JourneyLauncher());
        RemoveOperatorKey(run);

        Problem? routeRefusal = null;
        Problem? writeRefusal = null;
        run.Service.WorkerOptions = run.Service.WorkerOptions with
        {
            BeforeReadersStart = directory =>
            {
                string ticket = File.ReadAllText(RunMcpBinding.TicketFile(directory));
                var routed = run.Service.ForRunMcpOperation(ticket, "POST /v1/work/attempt");
                using (routed.Scope) routeRefusal = routed.Problem;
                using IDisposable? binding = run.Service.ForRunMcp(ticket);
                RecordEnvelope intent = run.Estate.Load().ById[directory.Read()!.Run];
                string assignment = RunExposure.Text(intent.Body.GetProperty("target"), "assignment")!;
                writeRefusal = run.Service.Attempt(new(assignment, run.Estate.BuilderId, "Fixture", "An ordinary attempt.")).Problem;
            },
        };

        GoalStepResponse step = FlowStepRoutingTests.Step(run, goal, "triage");

        Assert.True(step.Ok, step.Message);
        Assert.Equal("operation.triage-scope", routeRefusal?.Code);
        Assert.Equal("operation.triage-scope", writeRefusal?.Code);
        Assert.Equal("observed-success", run.Settled(step.Run!.Run).Status);
        JsonElement execution = Execution(run, step.Run.Run);
        Assert.Equal("read-only", execution.GetProperty("toolSet").GetString());
        Assert.True(execution.GetProperty("triage").GetBoolean());
        JsonElement exposure = execution.GetProperty("exposure");
        Assert.Equal(device, exposure.GetProperty("runDevice").GetString());
        Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => Fact(fact, "reads", "outside-derived record", issue));
        string[] tools = Tools(run.Report("triage"));
        Assert.Contains("Read", tools);
        Assert.Empty(tools.Intersect(["Bash", "Write", "Edit", "WebFetch", "WebSearch"]));
    }

    [Theory]
    [InlineData("private", true, "Triage requires a public workspace")]
    [InlineData("public", false, "needs an admitted run device")]
    public void TriageAdmissionRefusesAnOverbroadOrUnboundRun(string visibility, bool bound, string reason)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, workspaceVisibility: visibility);
        string issue = OutsideIssue(run);
        string goal = Triager(run, run.Estate.BuilderId, issue);
        if (bound) CreateRunDevice(run);
        run.Service.Providers.Register(new JourneyLauncher());
        RemoveOperatorKey(run);

        GoalStepResponse refused = FlowStepRoutingTests.Step(run, goal, "triage-refused");

        Assert.False(refused.Ok);
        Assert.Equal("operation.triage-scope", refused.Problem?.Code);
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("triage-refused")));
    }

    [Fact]
    public void AConfiguredRetrievalToolSetRequiresTheExactBriefsPermission()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, workspaceVisibility: "public");
        var launcher = new JourneyLauncher();
        run.Service.Providers.Register(launcher);
        ConfigureBriefReach(run, launcher, toolSet: "retrieval");
        CreateRunDevice(run);
        launcher.Qualify(run);
        RemoveOperatorKey(run);
        string report = run.Report("retrieval-refused");

        RunResponse refused = run.Start(launcher.Launcher, "claude", report);

        Assert.False(refused.Ok);
        Assert.Equal("operation.exposure-unknown", refused.Problem?.Code);
        Assert.Contains("retrieval tool set requires retrieval permission in the exact assignment brief", refused.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(report));
    }

    [Trait("Journey", "J138")]
    [Fact]
    public void AnUnattendedAdoptionPreservesTheIssueResolversOutsideRead()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string agent = run.Estate.BuilderId;
        string person = run.Estate.OperatorId;
        string possibility = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("possibility", agent, RunEstate.Json("""
            {"title":"Fix resource lookup","idea":"The issue reports a missing resource.","origin":"An outside issue.","disposition":"open",
             "draft":{"title":"Fix resource lookup","intent":"Resolve the reported lookup behavior.","scope":["path:widget/**"],
             "deliverables":["The resource lookup repair"],"exitQuestion":"Does the lookup resolve the resource?"}}
            """)))).Id;
        WriteOutcome selfAdoption = run.Service.WorkNew(new WorkNewRequest(agent, Key: "RESOLVE-1") { FromPossibility = possibility });
        Assert.Contains(selfAdoption.Problem!.Findings, finding => finding.Code == "standing.own-output");
        string adopted = RunEstate.Ok(run.Service.WorkNew(new WorkNewRequest(person, Key: "RESOLVE-1") { FromPossibility = possibility })).Id;

        EstateModel model = run.Estate.Load();
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        Assert.False(admission.Origins(model).CanCut(model.Latest(model.ById[possibility])));
        RunExposure exposure = admission.Exposure(model, model.ById[run.Assignment], model.ById[adopted], null, null, null, launches: false);

        Assert.Contains(exposure.Findings("exposure"), fact => fact.Location.Contains(possibility, StringComparison.Ordinal)
            && fact.Message.Contains("reads outside-derived record", StringComparison.Ordinal));
    }

    [Trait("Journey", "J139")]
    [Fact]
    public void AnOutsideCommitRefusesUntilAPresenceReviewCoversItsExactRange()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var launcher = new JourneyLauncher();
        run.Service.Providers.Register(launcher);
        ConfigureBriefReach(run, launcher, "read-only");
        CreateRunDevice(run);
        launcher.Qualify(run);
        NameWriteCredential(run);
        using var reviewer = new PresenceDevice(run, "macos", "macos-secure-enclave");
        string root = RememberBaseline(run);
        string outside = Commit(run, "The outside change");
        RecordEnvelope resource = run.Estate.Load().ById[run.Resource];
        var baseline = new RepositoryReviewRange(null, root, null, root);
        var range = new RepositoryReviewRange(root, outside, null, null);
        string unattended = RunEstate.Ok(run.Service.NewRecord(Review(run, resource, range))).Id;
        RemoveOperatorKey(run);

        AssertRefusal("before-baseline");
        string baselineId = reviewer.Write(run, Review(run, resource, baseline));
        AssertRefusal("after-baseline");
        string rangeId = reviewer.Write(run, Review(run, resource, range));
        run.Reopen();

        EstateModel model = run.Estate.Load();
        ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(model);
        WorkspaceHistory history = History(run, outside);
        Assert.True(origins.CanCut(model.ById[baselineId], history));
        Assert.True(origins.CanCut(model.ById[rangeId], history));
        Assert.False(origins.CanCut(model.ById[unattended], history));

        RunResponse started = run.Start(launcher.Launcher, "claude", run.Report("after-range"));
        Assert.True(started.Ok, started.Message);
        Assert.Equal("observed-success", run.Settled(started.Run).Status);
        string?[] handoffs = Execution(run, started.Run).GetProperty("exposure").GetProperty("handoffs").EnumerateArray()
            .Select(handoff => handoff.GetProperty("id").GetString()).ToArray();
        Assert.Equal(2, handoffs.Length);
        Assert.Contains(baselineId, handoffs);
        Assert.Contains(rangeId, handoffs);

        void AssertRefusal(string name)
        {
            string report = run.Report(name);
            RunResponse response = run.Start(launcher.Launcher, "claude", report);
            Assert.Equal("operation.exposure", response.Problem?.Code);
            Assert.Contains("uncovered workspace commits", response.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(report));
            Assert.Empty(run.Service.Runs().Runs);
        }
    }

    [Trait("Journey", "J140")]
    [Fact]
    public void OnlyVerifiedPresenceOnAnUnlistedDeviceCanCutBesideAnOpenRun()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var mac = new PresenceDevice(run, "macos", "macos-secure-enclave");
        using var unlisted = new PresenceDevice(run, "macos", "macos-secure-enclave");
        using var legacyPhone = new PresenceDevice(run, "ios", "ios-secure-enclave");
        string root = RememberBaseline(run);
        string outside = Commit(run, "The change to review beside the reading run");
        RecordEnvelope resource = run.Estate.Load().ById[run.Resource];
        var baseline = new RepositoryReviewRange(null, root, null, root);
        var range = new RepositoryReviewRange(root, outside, null, null);
        string baselineId = mac.Write(run, Review(run, resource, baseline));
        RemoveOperatorKey(run);
        // The inventory sees the fixture Mac, while the runtime has no native key to sign with.
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(mac.DeviceId, "macos-secure-enclave")], []);
        try
        {
            var admitted = RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object()));
            JsonElement[] listed = Execution(run, admitted.Run).GetProperty("exposure").GetProperty("listedDevices").EnumerateArray().ToArray();
            Assert.Contains(listed, device => device.GetString() == mac.DeviceId);
            Assert.DoesNotContain(listed, device => device.GetString() == unlisted.DeviceId);

            string macReview = mac.Write(run, Review(run, resource, range));
            string outsideReview = unlisted.Write(run, Review(run, resource, range));
            NewRecordRequest legacyDraft = Review(run, resource, range);
            WriteOutcome refused = legacyPhone.Submit(run, legacyDraft);
            Assert.Null(refused.Written);
            Assert.Equal("presence-required", refused.Problem?.Code);
            // Existing records can still carry a legacy phone signature. It cannot cut the exposure.
            string legacyReview = run.Estate.Add("review", legacyDraft.By, legacyDraft.Body.GetRawText(), resource.Reference,
                signer: legacyPhone).Id;
            EstateModel model = run.Estate.Load();
            ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(model);
            Assert.Contains(origins.Of(model.ById[macReview]), origin => origin.Run?.Id == admitted.Run && origin.Reads);
            WorkspaceHistory history = History(run, outside);
            Assert.False(origins.CanCut(model.ById[macReview], history));
            Assert.True(origins.CanCut(model.ById[outsideReview], history));
            Assert.False(origins.CanCut(model.ById[legacyReview], history));
            Assert.True(origins.CanCut(model.ById[baselineId], history));
            var coverage = RepositoryCommitCoverage.Check(model, resource, history, review => origins.CanCut(review, history));
            Assert.Empty(coverage.Uncovered);
            Assert.Equal([baselineId, outsideReview], coverage.Reviews.Select(review => review.Id));
        }
        finally
        {
            MachineDeviceInventory.NativeSource.Value = previousInventory;
        }
    }

    [Trait("Journey", "J140")]
    [Fact]
    public void AnAgentsOwnTerminalRevisionCannotReleaseItsListedPresenceDevice()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var mac = new PresenceDevice(run, "macos", "macos-secure-enclave");
        string root = RememberBaseline(run);
        string outside = Commit(run, "The change to review beside the reading run");
        RecordEnvelope resource = run.Estate.Load().ById[run.Resource];
        var range = new RepositoryReviewRange(root, outside, null, null);
        string op = run.Estate.OperatorId;
        string decision = RunEstate.Ok(run.Service.NewRecord(new("decision", op, RunEstate.Json($$"""
            {"title":"A grant","statement":"Grant local-engineering.","summary":"A grant.","synthesis":"A grant of local-engineering.",
             "effects":["local-engineering"],"affects":[],"decidedBy":"{{op}}","decidedAt":"2026-10-15T12:00:00Z","stake":"medium","notAuthorized":[]}
            """)))).Id;
        RunEstate.Ok(run.Service.NewRecord(new("authority", op, RunEstate.Json($$"""
            {"grantee":"{{run.Estate.BuilderId}}","scope":["local-engineering"],"reserved":[],"conditions":[],"basis":"{{decision}}"}
            """))));
        RemoveOperatorKey(run);
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(mac.DeviceId, "macos-secure-enclave")], []);
        try
        {
            var admitted = RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object()));
            string during = mac.Write(run, Review(run, resource, range));
            EstateModel model = run.Estate.Load();
            Assert.False(RunAdmissionServiceTests.Admission(run, new object()).Origins(model).CanCut(model.ById[during], History(run, outside)));

            // No supervisor settled the intent. An ordinary terminal revision cannot release the devices of this run.
            RecordEnvelope intent = model.ById[admitted.Intent.Id];
            JsonObject body = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
            body["status"] = "canceled";
            body["observed"] = new JsonObject { ["summary"] = "Cancelled.", ["at"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow) };
            RecordWritten canceled = RunEstate.Ok(run.Service.NewRecord(new("operation", run.Estate.BuilderId, JsonSerializer.SerializeToElement(body),
                $"assignment:{intent.Subject!.Id}:{intent.Subject.Hash}", intent.Id)));

            string after = mac.Write(run, Review(run, resource, range));
            model = run.Estate.Load();
            ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(model);
            Assert.Equal(run.Estate.BuilderId, model.ById[canceled.Id].By);
            Assert.Contains(origins.Of(model.ById[after]), origin => origin.Run?.Id == intent.Id && origin.Reads);
            Assert.False(origins.CanCut(model.ById[after], History(run, outside)));
        }
        finally
        {
            MachineDeviceInventory.NativeSource.Value = previousInventory;
        }
    }

    [Fact]
    public void DispatchersObservedSettlementLeavesAnUnconfinedRunOpen()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (string dispatcher, string device) = Dispatcher(run);
        RemoveOperatorKey(run);

        RunResponse response = run.Start("generic", "generic", run.Report("ordinary"), by: dispatcher);
        Assert.True(response.Ok, response.Message);
        Assert.Equal("observed-success", run.Settled(response.Run).Status);
        EstateModel model = run.Service.Session.Load();
        AgentRuns.Run settled = AgentRuns.Find(model, response.Run)!;
        Assert.Equal(dispatcher, settled.Intent.By);
        Assert.Equal(device, Assert.Single(settled.Intent.Signatures).Device);
        Assert.Equal(device, Assert.Single(settled.Latest.Signatures).Device);
        Assert.Contains(Execution(run, response.Run).GetProperty("exposure").GetProperty("listedDevices").EnumerateArray(),
            listed => listed.GetString() == device);
        Assert.Equal(settled.Intent.Reference, ExitReceipt(run, settled));
        Assert.True(RunAdmissionServiceTests.Admission(run, new object()).Origins(model).IsOpenReadingRun(response.Run));
        RunReconcileResponse preview = run.Service.RunReconcile(new());
        Assert.Equal(1, preview.OpenRuns);
        RunReconcileItem item = Assert.Single(preview.Runs);
        Assert.Equal(response.Run, item.Run);
        Assert.Equal(dispatcher, item.ObservedBy);
        Assert.Equal("gone", item.Liveness);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfinedReadingRunClosesOnTheWorkersObservedSettlement(bool sharedPrincipal)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, workspaceVisibility: "public");
        (string dispatcher, string device) = sharedPrincipal ? (run.Estate.BuilderId, run.BuilderDevice) : Dispatcher(run);
        if (sharedPrincipal) AllowLocalEngineering(run, dispatcher);
        var launcher = new JourneyLauncher();
        run.Service.Providers.Register(launcher);
        ConfigureBriefReach(run, launcher, "read-only");
        string runDevice = CreateRunDevice(run);
        launcher.Qualify(run);
        RemoveOperatorKey(run);

        RunResponse response = run.Start(launcher.Launcher, "claude", run.Report("confined"), by: dispatcher);
        Assert.True(response.Ok, response.Message);
        Assert.Equal("observed-success", run.Settled(response.Run).Status);
        EstateModel model = run.Service.Session.Load();
        AgentRuns.Run settled = AgentRuns.Find(model, response.Run)!;
        JsonElement exposure = Execution(run, response.Run).GetProperty("exposure");
        Assert.True(ExposureOrigins.Counted(exposure, "reads"));
        Assert.Empty(exposure.GetProperty("listedDevices").EnumerateArray());
        Assert.Equal(runDevice, exposure.GetProperty("runDevice").GetString());
        Assert.NotEqual(runDevice, device);
        Assert.Contains(exposure.GetProperty("machineDevices").EnumerateArray(), held => held.GetString() == device);
        Assert.Equal(device, Assert.Single(settled.Latest.Signatures).Device);
        Assert.Equal(settled.Intent.Reference, ExitReceipt(run, settled));
        Assert.False(RunAdmissionServiceTests.Admission(run, new object()).Origins(model).IsOpenReadingRun(response.Run));
        Assert.Empty(run.Service.RunReconcile(new()).Runs);
    }

    [Theory]
    [InlineData("sockets")]
    [InlineData("cli")]
    public void ReachableLocalSigningChannelKeepsAMachinesKeysListed(string channel)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, workspaceVisibility: "public");
        (string dispatcher, string device) = Dispatcher(run);
        var launcher = new JourneyLauncher(standardToolsSend: false);
        run.Service.Providers.Register(launcher);
        launcher.Qualify(run, channel);
        RemoveOperatorKey(run);

        RunResponse response = run.Start(launcher.Launcher, "claude", run.Report("local-signing"), by: dispatcher);
        Assert.True(response.Ok, response.Message);
        Assert.Equal("observed-success", run.Settled(response.Run).Status);
        JsonElement execution = Execution(run, response.Run);
        Assert.True(execution.TryGetProperty("confinement", out _));
        JsonElement exposure = execution.GetProperty("exposure");
        Assert.True(ExposureOrigins.Counted(exposure, "reads"));
        Assert.Contains(exposure.GetProperty("listedDevices").EnumerateArray(), listed => listed.GetString() == device);
        EstateModel model = run.Service.Session.Load();
        ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(model);
        Assert.True(origins.ListsDevice(response.Run, device));
        Assert.True(origins.IsOpenReadingRun(response.Run));
    }

    [Fact]
    public void RevokingTheQualificationReopensTheReadingRunAndRestoresItsMachineDevices()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true, workspaceVisibility: "public");
        (string dispatcher, string device) = Dispatcher(run);
        var launcher = new JourneyLauncher();
        run.Service.Providers.Register(launcher);
        ConfigureBriefReach(run, launcher, "read-only");
        CreateRunDevice(run);
        launcher.Qualify(run);
        Action restoreOperatorKey = RunEstate.WithholdFixtureKeys(run.OperatorDevice);

        RunResponse response = run.Start(launcher.Launcher, "claude", run.Report("revoked-confinement"), by: dispatcher);
        Assert.True(response.Ok, response.Message);
        Assert.Equal("observed-success", run.Settled(response.Run).Status);
        EstateModel model = run.Service.Session.Load();
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        ExposureOrigins before = admission.Origins(model);
        Assert.False(before.IsOpenReadingRun(response.Run));
        Assert.False(before.ListsDevice(response.Run, device));

        restoreOperatorKey();
        string id = Execution(run, response.Run).GetProperty("confinement").GetProperty("record").GetString()!;
        RecordEnvelope qualification = model.ById[id];
        JsonObject revoked = JsonNode.Parse(qualification.Body.GetRawText())!.AsObject();
        revoked["status"] = "revoked";
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("harness-qualification", run.Estate.OperatorId,
            JsonSerializer.SerializeToElement(revoked), Supersedes: id)));

        ExposureOrigins after = admission.Origins(run.Service.Session.Load());
        Assert.True(after.IsOpenReadingRun(response.Run));
        Assert.True(after.ListsDevice(response.Run, device));
    }

    [Fact]
    public void WindowsCustodyRefusalExplainsThePresenceRequirement()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string dispatcher = UnlistedDispatcher(run);
        RemoveOperatorKey(run);
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => WindowsDeviceInventory.Inspect(["Fixture CNG"], _ => (true, []));
        try
        {
            RunResponse started = run.Start("generic", "generic", run.Report("windows-reconciliation"), wallMinutes: 1, by: dispatcher);
            Assert.True(started.Ok, started.Message);
            Assert.Equal("observed-success", run.Settled(started.Run).Status);

            RunReconcileResponse preview = run.Service.RunReconcile(new());
            string pin = Assert.Single(preview.Runs).Settlement;
            Problem refused = Assert.IsType<Problem>(run.Service.RunReconcile(new(preview.By, [pin])).Problem);
            Assert.Equal("run.reconcile-device", refused.Code);
            Assert.Equal("Reconcile from the person's admitted device that verifies presence and is unlisted by every open unconfined run. "
                + "The local command and SDK signing with a locally created presence device require a Mac with the Secure Enclave helper. "
                + "On Linux and Windows, devices create cannot create a presence device. "
                + "The SDK also accepts a verified Android presence signature for either form of reconciliation. "
                + "Reconciliation in the Remote app is planned under REMOTE-13. Nothing was written.", refused.Message);
        }
        finally { MachineDeviceInventory.NativeSource.Value = previousInventory; }
    }

    [Fact]
    public void BatchReconciliationChecksPresenceOnceAndRefusesAListedDevice()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string dispatcher = UnlistedDispatcher(run);
        var listedStore = new RecordingCustody(Path.Combine(run.Scratch, "listed-device"));
        var externalStore = new RecordingCustody(Path.Combine(run.Scratch, "external-device"));
        string listed = AddPresenceDevice(run, listedStore);
        string external = AddPresenceDevice(run, externalStore);
        RemoveOperatorKey(run);
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(listed, "macos-secure-enclave")], []);
        try
        {
            string[] ids = [.. Enumerable.Range(1, 3).Select(number =>
            {
                RunResponse response = run.Start("generic", "generic", run.Report("batch-" + number), wallMinutes: 1,
                    by: dispatcher, branch: "batch/" + number);
                Assert.True(response.Ok, response.Message);
                Assert.Equal("observed-success", run.Settled(response.Run).Status);
                return response.Run;
            })];

            RunReconcileResponse preview = run.Service.RunReconcile(new());
            Assert.True(preview.Ok, preview.Problem?.Message);
            Assert.Equal(ids.Order(StringComparer.Ordinal), preview.Runs.Select(item => item.Run));
            Assert.All(preview.Runs, item =>
            {
                Assert.NotNull(item.ObservedAt);
                Assert.Equal(dispatcher, item.ObservedBy);
                Assert.Contains("exited with code 0", item.Observation, StringComparison.Ordinal);
            });
            Assert.Null(preview.Written);
            string[] pins = [.. preview.Runs.Select(item => item.Settlement)];
            run.Service.KeyStores = [listedStore];
            int listedChecks = listedStore.Reasons.Count;
            Assert.Equal("run.reconcile-device", run.Service.RunReconcile(new(preview.By, pins)).Problem?.Code);
            Assert.Equal(listedChecks, listedStore.Reasons.Count);
            Assert.Equal(3, run.Service.RunReconcile(new()).Runs.Count);

            run.Service.KeyStores = [listedStore, externalStore];
            int externalChecks = externalStore.Reasons.Count;
            Assert.Equal("conflict", run.Service.RunReconcile(new(preview.By, pins[..2])).Problem?.Code);
            RunReconcileResponse reconciled = run.Service.RunReconcile(new(preview.By, pins));
            Assert.True(reconciled.Ok, reconciled.Problem?.Message);
            RecordWritten written = Assert.IsType<RecordWritten>(reconciled.Written);
            Assert.Equal(externalChecks + 1, externalStore.Reasons.Count);
            Assert.Contains("reconciles 3 settled unconfined runs", externalStore.Reasons[^1], StringComparison.Ordinal);
            Assert.Equal(listedChecks, listedStore.Reasons.Count);
            EstateModel model = run.Service.Session.Load();
            Assert.Equal(external, Assert.Single(model.ById[written.Id].Signatures).Device);
            JsonElement limitations = model.ById[written.Id].Body.GetProperty("limitations");
            Assert.Contains(limitations.EnumerateArray(), limitation => limitation.GetString()!.Contains(
                "An unconfined agent runs as the same user and can alter the tracking record in the run's state.json.",
                StringComparison.Ordinal));
            Assert.Contains(limitations.EnumerateArray(), limitation => limitation.GetString()!.Contains(
                "The process-liveness check protects against a crashed or honest worker. A hostile agent is outside that protection.",
                StringComparison.Ordinal));
            Assert.Contains(limitations.EnumerateArray(), limitation => limitation.GetString()!.Contains(
                "On macOS and Windows a launch-time window helps check for PID reuse",
                StringComparison.Ordinal));
            Assert.Contains(limitations.EnumerateArray(), limitation => limitation.GetString()!.Contains(
                "local exit or absence requires a matching recorded PID view", StringComparison.Ordinal));
            ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(model);
            Assert.All(ids, id => Assert.False(origins.IsOpenReadingRun(id)));
            Assert.Empty(run.Service.RunReconcile(new()).Runs);
        }
        finally { MachineDeviceInventory.NativeSource.Value = previousInventory; }
    }

    [Fact]
    public void AClaimedCancellationWithoutKnownProcessesDoesNotEnterTheBatch()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var externalStore = new RecordingCustody(Path.Combine(run.Scratch, "external-device"));
        AddPresenceDevice(run, externalStore);
        AllowLocalEngineering(run, run.Estate.BuilderId);
        RemoveOperatorKey(run);
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        var admitted = RunAdmissionServiceTests.Prepare(run, admission);
        RecordEnvelope intent = run.Service.Session.Load().ById[admitted.Intent.Id];

        Assert.True(admission.Origins(run.Service.Session.Load()).IsOpenReadingRun(intent.Id));
        Assert.Empty(run.Service.RunReconcile(new()).Runs);
        JsonObject body = JsonNode.Parse(intent.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["observed"] = new JsonObject
        {
            ["summary"] = "The harness exited after cancellation.",
            ["at"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
        };
        RecordWritten claimed = RunEstate.Ok(run.Service.NewRecord(new("operation", run.Estate.BuilderId,
            JsonSerializer.SerializeToElement(body), Subject(intent.Subject!), intent.Id)));
        EstateModel model = run.Service.Session.Load();
        RecordEnvelope terminal = model.ById[claimed.Id];
        Assert.Equal(run.Estate.BuilderId, terminal.By);
        Assert.Null(ExitReceipt(run, AgentRuns.Find(model, intent.Id)!));
        RunReconcileResponse preview = run.Service.RunReconcile(new());
        Assert.Equal(1, preview.OpenRuns);
        Assert.Empty(preview.Runs);

        run.Service.KeyStores = [externalStore];
        WriteOutcome forged = WriteReconciliation(run, terminal.Reference.ToString(), processesGone: true);
        Assert.False(forged.Ok);
        Assert.Contains("Use run reconcile", forged.Problem?.Message, StringComparison.Ordinal);
        RunEstate.Ok(WriteReconciliation(run, terminal.Reference.ToString()));
        Assert.True(admission.Origins(run.Service.Session.Load()).IsOpenReadingRun(intent.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheReaderRequiresPresenceAndRejectsADeviceListedByTheTargetRun(bool listed)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string dispatcher = UnlistedDispatcher(run);
        var store = new RecordingCustody(Path.Combine(run.Scratch, "listed-device"));
        string device = AddPresenceDevice(run, store);
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(device, "macos-secure-enclave")], []);
        try
        {
            RunResponse started = run.Start("generic", "generic", run.Report("direct-observation"), wallMinutes: 1, by: dispatcher);
            Assert.True(started.Ok, started.Message);
            Assert.Equal("observed-success", run.Settled(started.Run).Status);
            RunReconcileItem item = Assert.Single(run.Service.RunReconcile(new()).Runs);

            if (!listed) restore();
            run.Service.KeyStores = listed ? [store] : [new FileKeyStore(VericairnHome.Path())];
            IRecordSigner signer = listed ? new StoreSigner(store, device)
                : new StoreSigner(new FileKeyStore(VericairnHome.Path()), run.OperatorDevice);
            RecordEnvelope written = ImportReconciliation(run, item.Settlement, signer);
            EstateModel model = run.Service.Session.Load();
            Assert.Equal(listed ? device : run.OperatorDevice, Assert.Single(written.Signatures).Device);
            Assert.True(new ExposureOrigins(model, _ => null, reportedPresence: entry => run.Service.ReportedPresence(model, entry))
                .IsOpenReadingRun(started.Run));
        }
        finally
        {
            restore();
            MachineDeviceInventory.NativeSource.Value = previousInventory;
        }
    }

    [Fact]
    public void AnotherOpenReadingRunsListedDeviceCannotReconcileTheBatch()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string dispatcher = UnlistedDispatcher(run);
        var store = new RecordingCustody(Path.Combine(run.Scratch, "second-device"));
        string device = AddPresenceDevice(run, store);
        RemoveOperatorKey(run);
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        try
        {
            MachineDeviceInventory.NativeSource.Value = () => new([], []);
            RunResponse first = run.Start("generic", "generic", run.Report("first"), wallMinutes: 1, by: dispatcher, branch: "batch/first");
            Assert.True(first.Ok, first.Message);
            Assert.Equal("observed-success", run.Settled(first.Run).Status);

            MachineDeviceInventory.NativeSource.Value = () => new([new(device, "macos-secure-enclave")], []);
            var admission = RunAdmissionServiceTests.Admission(run, new object());
            var open = RunAdmissionServiceTests.Prepare(run, admission);
            ExposureOrigins before = admission.Origins(run.Service.Session.Load());
            Assert.True(before.IsOpenReadingRun(open.Intent.Id));
            Assert.True(before.ListsDevice(open.Intent.Id, device));
            Assert.False(before.ListsDevice(first.Run, device));

            RunReconcileResponse preview = run.Service.RunReconcile(new());
            RunReconcileItem item = Assert.Single(preview.Runs);
            Assert.Equal(first.Run, item.Run);
            run.Service.KeyStores = [store];
            int checks = store.Reasons.Count;
            Assert.Equal("run.reconcile-device", run.Service.RunReconcile(new(preview.By, [item.Settlement])).Problem?.Code);
            Assert.Equal(checks, store.Reasons.Count);

            RecordEnvelope written = ImportReconciliation(run, item.Settlement, new StoreSigner(store, device));
            EstateModel model = run.Service.Session.Load();
            ExposureOrigins after = new(model, _ => null, reportedPresence: entry => run.Service.ReportedPresence(model, entry));
            Assert.Contains(after.Of(written), origin => origin.Run?.Id == open.Intent.Id);
            Assert.True(after.IsOpenReadingRun(first.Run));
        }
        finally { MachineDeviceInventory.NativeSource.Value = previousInventory; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APreparedReconciliationIsWrittenOnlyWithTheVerifiedPresenceDevice(bool clockMovesBack)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string dispatcher = UnlistedDispatcher(run);
        var presence = new RecordingCustody(Path.Combine(run.Scratch, "presence-device"));
        string presenceDevice = AddPresenceDevice(run, presence);
        string requestKey = EstateModel.BodyString(run.Service.Session.Load().ById[run.OperatorDevice], "publicKey")!;
        RemoveOperatorKey(run);

        RunResponse response = run.Start("generic", "generic", run.Report("paired-reconciliation"), wallMinutes: 1, by: dispatcher);
        Assert.True(response.Ok, response.Message);
        Assert.Equal("observed-success", run.Settled(response.Run).Status);
        run.Service.KeyStores = [];
        var clock = new WorkerClock(DateTimeOffset.UtcNow.AddMinutes(1));
        run.Service.PreparedClock = clock;
        int signatures = presence.Reasons.Count;
        using (run.Service.ForDeviceRequest(run.OperatorDevice, requestKey))
        {
            RunReconcileResponse preview = run.Service.RunReconcile(new());
            RunReconcileItem item = Assert.Single(preview.Runs);
            Assert.Equal(run.Estate.OperatorId, preview.By);
            var request = new RunReconcileRequest(preview.By, [item.Settlement]) { PresenceDevice = presenceDevice };
            var refused = run.Service.RunReconcile(request with { PresenceDevice = run.OperatorDevice });
            Assert.Equal("run.reconcile-device", refused.Problem?.Code);
            RunReconcileResponse prepared = run.Service.RunReconcile(request);
            Assert.True(prepared.Ok, prepared.Problem?.Message);
            RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
            Assert.Equal(signatures, presence.Reasons.Count);
            Assert.DoesNotContain(plan.Id, run.Service.Session.Load().ById.Keys);
            Assert.Equal(item.Settlement, Assert.Single(plan.Record.GetProperty("body").GetProperty("facts")
                .GetProperty("settlements").EnumerateArray()).GetString());

            var signer = new StoreSigner(presence, presenceDevice);
            RecordSignature signature = signer.Sign(RecordSigning.Digest(plan.Hash));
            var signed = new SignedRecordRequest(plan.Plan, signature.Signature) { Device = presenceDevice };
            if (clockMovesBack)
            {
                clock.Advance(TimeSpan.FromSeconds(-1));
                WriteOutcome tooEarly = run.Service.NewSignedRecord(signed);
                Assert.False(tooEarly.Ok);
                Assert.Contains("clock", tooEarly.Problem?.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(plan.Id, run.Service.Session.Load().ById.Keys);
                Assert.Equal(item.Settlement, Assert.Single(run.Service.RunReconcile(new()).Runs).Settlement);

                clock.Advance(TimeSpan.FromSeconds(1));
                WriteOutcome spent = run.Service.NewSignedRecord(signed);
                Assert.Contains("No prepared record waits under this plan", spent.Problem?.Message, StringComparison.Ordinal);

                plan = Assert.IsType<RecordPrepared>(run.Service.RunReconcile(request).Prepared);
                signature = signer.Sign(RecordSigning.Digest(plan.Hash));
                signed = new SignedRecordRequest(plan.Plan, signature.Signature) { Device = presenceDevice };
            }

            RecordWritten written = RunEstate.Ok(run.Service.NewSignedRecord(signed));
            Assert.Equal((plan.Id, plan.Hash), (written.Id, written.Hash));
            Assert.Equal(signatures + (clockMovesBack ? 2 : 1), presence.Reasons.Count);
        }
        Assert.Empty(run.Service.RunReconcile(new()).Runs);
        Assert.False(RunAdmissionServiceTests.Admission(run, new object()).Origins(run.Service.Session.Load()).IsOpenReadingRun(response.Run));
    }

    [Fact]
    public void BatchClosureIsPortableAndALaterListedRunDoesNotReopenIt()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (string dispatcher, _) = Dispatcher(run);
        var presence = new RecordingCustody(Path.Combine(run.Scratch, "portable-presence"));
        string signer = AddPresenceDevice(run, presence);
        RemoveOperatorKey(run);
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        var stores = run.Service.KeyStores;
        try
        {
            MachineDeviceInventory.NativeSource.Value = () => new([], []);
            RunResponse started = run.Start("generic", "generic", run.Report("portable"), by: dispatcher, branch: "batch/portable");
            Assert.True(started.Ok, started.Message);
            Assert.Equal("observed-success", run.Settled(started.Run).Status);
            RunReconcileResponse preview = run.Service.RunReconcile(new());
            RunReconcileItem item = Assert.Single(preview.Runs);

            run.Service.KeyStores = [presence];
            RunReconcileResponse done = run.Service.RunReconcile(new(preview.By, [item.Settlement]));
            Assert.True(done.Ok, done.Problem?.Message);
            Assert.NotNull(done.Written);
            run.Service.KeyStores = stores;

            EstateModel model = run.Service.Session.Load();
            Assert.False(new ExposureOrigins(model, _ => null, reportedPresence: device => run.Service.ReportedPresence(model, device))
                .IsOpenReadingRun(started.Run));

            MachineDeviceInventory.NativeSource.Value = () => new([new(signer, "macos-secure-enclave")], []);
            var admission = RunAdmissionServiceTests.Admission(run, new object());
            var later = RunAdmissionServiceTests.Prepare(run, admission);
            model = run.Service.Session.Load();
            var reader = new ExposureOrigins(model, _ => null, reportedPresence: device => run.Service.ReportedPresence(model, device));
            Assert.True(reader.ListsDevice(later.Intent.Id, signer));
            Assert.True(reader.IsOpenReadingRun(later.Intent.Id));
            Assert.False(reader.IsOpenReadingRun(started.Run));
        }
        finally
        {
            run.Service.KeyStores = stores;
            MachineDeviceInventory.NativeSource.Value = previousInventory;
        }
    }

    [Fact]
    public void PreparedReconciliationRechecksTheRecordedProcessIdentityAtSigning()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        (string dispatcher, _) = Dispatcher(run);
        var presence = new RecordingCustody(Path.Combine(run.Scratch, "signing-presence"));
        string signer = AddPresenceDevice(run, presence);
        string requestKey = EstateModel.BodyString(run.Service.Session.Load().ById[run.OperatorDevice], "publicKey")!;
        RemoveOperatorKey(run);

        RunResponse response = run.Start("generic", "generic", run.Report("live-at-signing"), by: dispatcher, branch: "batch/signing");
        Assert.True(response.Ok, response.Message);
        Assert.Equal("observed-success", run.Settled(response.Run).Status);
        using var requestScope = run.Service.ForDeviceRequest(run.OperatorDevice, requestKey);
        RunReconcileResponse preview = run.Service.RunReconcile(new());
        RunReconcileItem item = Assert.Single(preview.Runs);
        RecordPrepared plan = Assert.IsType<RecordPrepared>(run.Service.RunReconcile(
            new(preview.By, [item.Settlement]) { PresenceDevice = signer }).Prepared);

        var directory = new RunDirectory(run.Service.Session.Manifest.Estate, response.Run);
        RunObservedState state = Assert.IsType<RunObservedState>(directory.Read());
        state.ProcessId = Environment.ProcessId;
        RunProcesses.ReadStarts(state);
        Assert.NotNull(state.ProcessStartedBootTicks ?? state.ProcessStartedUtcTicks);
        directory.Write(state);

        RecordSignature signature = new StoreSigner(presence, signer).Sign(RecordSigning.Digest(plan.Hash));
        WriteOutcome refused = run.Service.NewSignedRecord(new(plan.Plan, signature.Signature) { Device = signer });
        Assert.Equal("conflict", refused.Problem?.Code);
        Assert.False(run.Service.Session.Load().ById.ContainsKey(plan.Id));
        preview = run.Service.RunReconcile(new());
        Assert.Equal(1, preview.OpenRuns);
        Assert.Empty(preview.Runs);

        // The current PID has been reused by another process. Its exact start time distinguishes the recorded one.
        if (OperatingSystem.IsLinux())
        {
            state.ProcessLinuxPidInode = null;
            state.ProcessStartedBootTicks += 1;
        }
        else
            state.ProcessStartedUtcTicks -= TimeSpan.TicksPerSecond;
        directory.Write(state);
        Assert.Equal(response.Run, Assert.Single(run.Service.RunReconcile(new()).Runs).Run);
    }

    private static WriteOutcome WriteReconciliation(RunEstate run, string settlement, bool? processesGone = null)
    {
        var facts = new JsonObject { ["settlements"] = new JsonArray(settlement) };
        if (processesGone is bool gone) facts["processesGone"] = gone;
        return run.Service.NewRecord(new("observation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            kind = "run-reconciliation",
            asOf = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            summary = "Confirmed the retained exit.",
            facts,
            limitations = Array.Empty<string>(),
        }), Subject(run.Service.Session.Load().CurrentEstate!.Reference)));
    }

    private static RecordEnvelope ImportReconciliation(RunEstate run, string settlement, IRecordSigner signer)
    {
        run.Estate.SetClock(DateTimeOffset.UtcNow);
        return run.Estate.Add("observation", run.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            kind = "run-reconciliation",
            asOf = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            summary = "Observed the recorded process gone.",
            facts = new { settlements = new[] { settlement }, processesGone = true },
            limitations = Array.Empty<string>(),
        }), run.Service.Session.Load().CurrentEstate!.Reference, signer: signer);
    }

    private static string Subject(RecordReference reference) => $"{reference.Type}:{reference.Id}:{reference.Hash}";

    // The fixture represents a supervisor key held outside the inventory under test.
    private static string UnlistedDispatcher(RunEstate run)
    {
        (string dispatcher, string device) = Dispatcher(run);
        string custody = Path.Combine(run.Scratch, "worker-custody");
        string keys = Path.Combine(custody, "keys");
        Directory.CreateDirectory(keys);
        File.Move(Path.Combine(VericairnHome.Path(), "keys", device + ".p8"), Path.Combine(keys, device + ".p8"));
        run.Service.KeyStores = [new FileKeyStore(VericairnHome.Path()), new FileKeyStore(custody)];
        return dispatcher;
    }

    private static RecordReference? ExitReceipt(RunEstate run, AgentRuns.Run settled) =>
        ExposureWriteReceipts.Read(run.Service.Session.Home, run.Service.Session.Manifest.Estate, settled.Latest)?.SupervisedExit;

    internal static string AddPresenceDevice(RunEstate run, RecordingCustody store)
    {
        string id = Ulid.NewUlid().Value;
        string publicKey = RecordSigning.EncodePublicKey(store.Create(id));
        string principal = run.Estate.OperatorId;
        run.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-2));
        run.Estate.Add("device", principal, $$"""
            {"principal":"{{principal}}","name":"Fixture presence device","platform":"macos","custody":"macos-secure-enclave",
             "algorithm":"ecdsa-p256-sha256","publicKey":"{{publicKey}}","profiles":["embedded"],"presence":"required","purpose":"signing"}
            """, id: id, signer: new StoreSigner(store, id));
        RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(id, principal, "The fixture device can sign.")));
        return id;
    }

    private static (string Principal, string Device) Dispatcher(RunEstate run)
    {
        string op = run.Estate.OperatorId;
        string dispatcher = run.Estate.Add("principal", op,
            """{"kind":"agent","name":"Dispatcher","roles":["contributor"],"agent":{"vendor":"Example","product":"Other"}}""").Id;
        string device = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(dispatcher, "Dispatcher device", "file"))).Id;
        RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(device, op, "The dispatcher signs intents and settlements.")));
        AllowLocalEngineering(run, dispatcher);
        return (dispatcher, device);
    }

    private static void AllowLocalEngineering(RunEstate run, string principal)
    {
        string op = run.Estate.OperatorId;
        string decision = RunEstate.Ok(run.Service.NewRecord(new("decision", op, RunEstate.Json($$"""
            {"title":"A grant","statement":"Grant local-engineering.","summary":"A grant.","synthesis":"A grant of local-engineering.",
             "effects":["local-engineering"],"affects":[],"decidedBy":"{{op}}","decidedAt":"2026-10-15T12:00:00Z","stake":"medium","notAuthorized":[]}
            """)))).Id;
        RunEstate.Ok(run.Service.NewRecord(new("authority", op, RunEstate.Json($$"""
            {"grantee":"{{principal}}","scope":["local-engineering"],"reserved":[],"conditions":[],"basis":"{{decision}}"}
            """))));
    }

    [Trait("Journey", "J140")]
    [Fact]
    public void APersonCanTakeATriageStepWhoseExposureReads()
    {
        using var run = new RunEstate(recordFormat: 3);
        string issue = OutsideIssue(run);
        string goal = Triager(run, run.Estate.OperatorId, issue);
        var request = new GoalStepRequest(run.Estate.OperatorId, run.Resource);

        GoalStepResponse preview = run.Service.GoalStep(goal, request with { Check = true });
        Assert.True(preview.Ok, preview.Message);
        Assert.Equal("person", preview.Route);
        JsonElement exposure = Assert.IsType<JsonElement>(preview.Exposure);
        Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => Fact(fact, "reads", "outside-derived record", issue));
        Assert.Equal("pass", exposure.GetProperty("verdict").GetString());

        GoalStepResponse taken = run.Service.GoalStep(goal, request);
        Assert.True(taken.Ok, taken.Message);
        Assert.Equal("ask", taken.Outcome);
        Assert.Equal(run.Estate.OperatorId, taken.Principal);
        Assert.Null(taken.Run);
    }

    private static bool Fact(JsonElement fact, string kind, string name, string source) =>
        fact.GetProperty("kind").GetString() == kind && fact.GetProperty("name").GetString() == name
        && fact.GetProperty("source").GetString()!.Contains(source, StringComparison.Ordinal)
        && fact.GetProperty("state").GetString() is "present" or "unknown";

    private static void ConfigureBriefReach(RunEstate run, JourneyLauncher launcher, string? toolSet = null)
    {
        RunConfiguration configuration = launcher.Configuration!;
        JsonObject policy = JsonNode.Parse(configuration.Policy.GetRawText())!.AsObject();
        var restrictions = new JsonObject { ["recordReach"] = "brief" };
        if (toolSet is not null) restrictions["toolSet"] = toolSet;
        policy["restrictions"] = restrictions;
        run.Service.WorkerOptions = run.Service.WorkerOptions with
        {
            Configurations = new Dictionary<string, RunConfiguration>(StringComparer.Ordinal)
            {
                [launcher.Launcher] = configuration with { Policy = JsonSerializer.SerializeToElement(policy) },
            },
        };
    }

    private static void NameWriteCredential(RunEstate run)
    {
        // A reference contributes a write channel without provisioning a credential or calling a provider.
        string author = run.Estate.OperatorId;
        RecordWritten credential = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("credential-reference", author, RunEstate.Json($$"""
            {"name":"fixture-credential","purpose":"Exercise the write-access fact.","kind":"other","holder":"{{author}}",
             "store":"Fixture store","scopes":[],"status":"active","access":"write"}
            """))));
        RecordEnvelope assignment = run.Estate.Load().ById[run.Assignment];
        JsonObject body = JsonNode.Parse(assignment.Body.GetRawText())!.AsObject();
        body["brief"]!["sources"] = new JsonArray(new JsonObject
        {
            ["type"] = "credential-reference", ["id"] = credential.Id, ["hash"] = credential.Hash,
        });
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("assignment", author, JsonSerializer.SerializeToElement(body),
            $"work-order:{assignment.Subject!.Id}:{assignment.Subject.Hash}", assignment.Id)));
    }

    private static string CreateRunDevice(RunEstate run)
    {
        string device = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(run.Estate.BuilderId, "Fixture run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(device, run.Estate.OperatorId, "The fixture's agent uses this device in a run.")));
        return device;
    }

    private static void RemoveOperatorKey(RunEstate run) => new FileKeyStore(VericairnHome.Path()).Remove(run.OperatorDevice);

    private static string OutsideIssue(RunEstate run) => RunEstate.Ok(run.Service.Attempt(new AttemptRequest(
        run.Assignment, run.Estate.BuilderId, "Issue source", "A session copied the issue's untrusted text here."))).Id;

    private static string Triager(RunEstate run, string principal, string issue)
    {
        JsonObject flow = FlowFixture.Song();
        flow["roles"]![0]!["id"] = "triager";
        foreach (JsonNode? step in flow["steps"]!.AsArray())
            if (step!["role"]!.GetValue<string>() == "writer") step["role"] = "triager";

        RecordEnvelope attempt = run.Estate.Load().ById[issue];
        return FlowStepRoutingTests.Run(run, flow, body =>
        {
            body["roles"]![0] = FlowFixture.Role("triager", principal);
            body["inputs"] = new JsonArray(JsonSerializer.SerializeToNode(attempt.Reference, ProtocolJson.Options));
        });
    }

    private static string[] Tools(string report)
    {
        string[] arguments = Assert.Single(FakeHarness.Reports(report))["arguments"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray();
        return arguments[Array.IndexOf(arguments, "--tools") + 1].Split(',');
    }

    private static JsonElement Execution(RunEstate run, string id) => run.Estate.Load().ById[id].Body.GetProperty("execution");

    private static string RememberBaseline(RunEstate run)
    {
        RepositoryObservation observed = new GitCommandAdapter().Inspect(run.Clone);
        Assert.True(RepositoryBaselines.Remember(run.Service.Session.Manifest.Estate, observed));
        return observed.Commit;
    }

    private static string Commit(RunEstate run, string message)
    {
        File.WriteAllText(Path.Combine(run.Clone, "outside.txt"), "The reviewer's fixture content.");
        RunEstate.Git(run.Clone, "add", "outside.txt");
        RunEstate.Git(run.Clone, "commit", "-qm", message);
        return RunEstate.Git(run.Clone, "rev-parse", "HEAD");
    }

    private static WorkspaceHistory History(RunEstate run, string head) =>
        new GitWorktreeWorkspaces(FakeHarness.ScopeCommand()).CheckCommitHistory(run.Clone, head);

    private static NewRecordRequest Review(RunEstate run, RecordEnvelope resource, RepositoryReviewRange range)
    {
        var fields = new JsonObject { ["head"] = range.Head };
        if (range.Base is string @base) fields["base"] = @base;
        if (range.Root is string root) fields["root"] = root;
        var review = new JsonObject
        {
            ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "The exact rendered commit history passed review.",
            ["findings"] = new JsonArray(), ["range"] = fields,
        };
        return new("review", run.Estate.OperatorId, JsonSerializer.SerializeToElement(review), $"resource:{resource.Id}:{resource.ComputedHash}");
    }

    internal sealed class PresenceDevice : IRecordSigner, IDisposable
    {
        private readonly RecordingCustody store;
        private readonly string publicKey;

        internal PresenceDevice(RunEstate run, string platform, string custody, string? principal = null)
        {
            DeviceId = Ulid.NewUlid().Value;
            store = new RecordingCustody(Path.Combine(run.Scratch, "presence-" + DeviceId), custody);
            publicKey = RecordSigning.EncodePublicKey(store.Create(DeviceId));
            principal ??= run.Estate.OperatorId;
            run.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-2));
            run.Estate.Add("device", principal, $$"""
                {"principal":"{{principal}}","name":"Fixture {{platform}} device","platform":"{{platform}}","custody":"{{custody}}",
                 "algorithm":"ecdsa-p256-sha256","publicKey":"{{publicKey}}","profiles":["embedded"],"presence":"required","purpose":"signing"}
                """, id: DeviceId, signer: this);
            RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(DeviceId, run.Estate.OperatorId, "The fixture presence device may sign.")));
        }

        public string DeviceId { get; }

        public RecordSignature Sign(ReadOnlySpan<byte> digest) =>
            new(RecordSigning.Algorithm, DeviceId, Base64Url.EncodeToString(store.Sign(DeviceId, digest)));

        internal string Write(RunEstate run, NewRecordRequest request) => RunEstate.Ok(Submit(run, request)).Id;

        internal WriteOutcome Submit(RunEstate run, NewRecordRequest request)
        {
            if (store.Kind == SecureEnclaveCustody.Kind && CutRendering.IsCut(request.Type, request.Body, request.Supersedes))
                return SubmitLocally(run, request);

            using var scope = run.Service.ForDeviceRequest(DeviceId, publicKey);
            RecordPrepareResponse prepared = run.Service.PrepareRecord(request);
            if (!prepared.Ok) return WriteOutcome.Fail(prepared.Problem!);
            RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
            string? renderedHash = plan.CutRendering is { } rendering
                ? ContentHash.Sha256(CanonicalJson.SerializeUtf8(rendering))
                : null;
            string signature = Sign(RecordSigning.Digest(plan.Hash)).Signature;
            return run.Service.NewSignedRecord(new SignedRecordRequest(plan.Plan, signature) { RenderedHash = renderedHash });
        }

        private WriteOutcome SubmitLocally(RunEstate run, NewRecordRequest request)
        {
            var service = run.Service;
            IReadOnlyList<IDeviceKeyStore>? previousStores = service.KeyStores;
            Func<string, string, bool>? previousConfirmation = service.RenderedCutReview;
            try
            {
                service.KeyStores = [store];
                service.RenderedCutReview = (device, _) => device == DeviceId;
                return service.NewRecord(request with { At = request.At ?? RecordParser.FormatTimestamp(service.PreparedClock.GetUtcNow()) });
            }
            finally
            {
                service.KeyStores = previousStores;
                service.RenderedCutReview = previousConfirmation;
            }
        }

        public void Dispose() => store.Remove(DeviceId);
    }

    private sealed class JourneyLauncher(bool standardToolsSend = true, bool retrieval = false) : IAgentLauncher, IHarnessConfinementProbe
    {
        private const string Version = "2.1.296";
        private readonly ReportedLauncher reported = new(new ClaudeCodeLauncher());
        private static readonly HarnessProbeEvidence Evidence = new(Version, HarnessQualificationType.ProbeNames
            .ToDictionary(name => name, _ => "sha256:" + new string('a', 64), StringComparer.Ordinal));

        public string Launcher => reported.Launcher;
        public string? Harness => reported.Harness;
        // A substituted provider can publish a different tool declaration under a recognized harness profile.
        public ProviderDescriptor Descriptor => standardToolsSend ? reported.Descriptor : reported.Descriptor with { Id = "fixture-third-party" };
        public RunCapabilities ExecutionCapabilities => reported.ExecutionCapabilities;
        private static readonly RunComponent WebFetch = ReportedLauncher.Inventory[0] with
        {
            Id = "WebFetch", Kind = "tool", Destinations = [RetrievalAdmission.Destination],
        };

        public RunConfiguration Configuration
        {
            get
            {
                RunConfiguration configuration = reported.Configuration;
                var policy = configuration.EnvironmentPolicy!;
                return retrieval ? configuration with { EnvironmentPolicy = policy with { Components = [.. policy.Components, WebFetch] } } : configuration;
            }
        }
        public bool ShelllessToolSets => true;
        public bool? StandardToolsSend => standardToolsSend;
        public IReadOnlyList<string> EnvironmentNames => reported.EnvironmentNames;

        internal void Qualify(RunEstate run, string? reachableChannel = null)
        {
            string platform = HarnessConfinementProbe.Platform;
            var body = new JsonObject
            {
                ["launcher"] = Launcher, ["version"] = Version, ["status"] = "qualified",
                ["probes"] = JsonSerializer.SerializeToNode(Evidence.Digests),
            };
            body["confinement"] = HarnessConfinementRecord.Create(body, platform, HarnessConfinementRecord.Checks(platform)
                .ToDictionary(channel => channel, channel => channel == reachableChannel ? "reachable" : "blocked", StringComparer.Ordinal));
            RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("harness-qualification", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body))));
        }

        public string? Verify(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> environment) => reported.Verify(settings, environment);
        public LaunchContext Prepare(LaunchContext context) => reported.Prepare(context);
        public IReadOnlyList<string> Command(LaunchContext context) => reported.Command(context);
        public RunPreflight Preflight(LaunchContext context)
        {
            RunPreflight observed = reported.Preflight(context);
            return observed with { HarnessVersion = Version, Probes = Evidence,
                Components = retrieval ? [.. observed.Components, WebFetch] : observed.Components };
        }

        public HarnessSignal? Read(string line) => reported.Read(line);
        public IReadOnlyList<HarnessAction> ReadActions(string line) => reported.ReadActions(line);
        public IReadOnlyList<HarnessToolResult> ReadToolResults(string line) => reported.ReadToolResults(line);
        public HarnessExecution? ReadExecution(string line) => reported.ReadExecution(line);
        public ConfinementProbeReport ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge) =>
            throw new InvalidOperationException("The fixture supplies pre-recorded confinement outcomes.");
    }
}
