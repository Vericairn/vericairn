// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.History;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpOrdinalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExistingGoalKeepsItsInstancesAndAssignmentsRegardlessOfAuthor(bool agent)
    {
        using var fixture = new FlowFixture(run: false);
        RecordEnvelope goal = fixture.Add("goal", fixture.GoalBody(), builder: agent);
        RecordEnvelope assignment = fixture.Assign("shorts", fixture.Estate.BuilderId, "intro");
        EstateModel upgraded = fixture.Estate.Load();

        Assert.Equal(["intro", "outro"], FlowRuns.Items(upgraded, upgraded.ById[goal.Id], "tracks"));
        Assert.DoesNotContain(upgraded.Findings, finding => finding.Code == "assignment.step" &&
            finding.Location.Contains(assignment.Id, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnlaunchedSessionCannotChooseNewInstanceNames(bool genericWrite)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        string person = estate.Estate.OperatorId;
        JsonObject body = PolicyFixture.Body(estate.Estate.Load().ById[original]);
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray("intro", "agent-chosen-name");
        using IDisposable session = estate.Service.ForMcpRequest();

        JsonElement proposal = JsonSerializer.SerializeToElement(body);
        RecordWritten written = RunEstate.Ok(genericWrite
            ? estate.Service.NewRecord(new("goal", person, proposal, Supersedes: original))
            : estate.Service.GoalPropose(new(person, proposal, original)));

        EstateModel model = estate.Estate.Load();
        Assert.Equal(["intro", "outro"], FlowRuns.Items(model, model.ById[original], "tracks"));
        Assert.Equal(["intro", "item-1"], FlowRuns.Items(model, model.ById[written.Id], "tracks"));
    }

    [Theory]
    [InlineData("propose")]
    [InlineData("new-record")]
    [InlineData("prepare")]
    public void APersonsGoalWrittenBesideAnOpenReadingRunGetsOrdinalNames(string path)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        string person = estate.Estate.OperatorId;
        string key = EstateModel.BodyString(estate.Estate.Load().ById[estate.OperatorDevice], "publicKey")!;
        JsonObject body = PolicyFixture.Body(estate.Estate.Load().ById[original]);
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray("intro", "caller-selected-track");
        OpenLegacyReadingRun(estate);
        Assert.Null(Environment.GetEnvironmentVariable("VERICAIRN_RUN"));

        JsonElement proposal = JsonSerializer.SerializeToElement(body);
        RecordWritten written;
        if (path == "prepare")
        {
            using EstateService.RequestDeviceScope scope = estate.Service.ForDeviceRequest(estate.OperatorDevice, key);
            RecordPrepareResponse prepared = estate.Service.PrepareRecord(new("goal", person, proposal, Supersedes: original));
            Assert.True(prepared.Ok, prepared.Problem?.Message);
            RecordPrepared plan = prepared.Prepared!;
            var signer = new StoreSigner(new FileKeyStore(VericairnHome.Path()), estate.OperatorDevice);
            written = RunEstate.Ok(estate.Service.NewSignedRecord(new(plan.Plan, signer.Sign(RecordSigning.Digest(plan.Hash)).Signature)));
        }
        else
        {
            written = RunEstate.Ok(path == "propose"
                ? estate.Service.GoalPropose(new(person, proposal, original))
                : estate.Service.NewRecord(new("goal", person, proposal, Supersedes: original)));
        }

        using IDisposable mcp = estate.Service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => estate.Service.Record(written.Id));
        EstateModel model = estate.Estate.Load();
        Assert.Equal(["intro", "item-1"], FlowRuns.Items(model, model.ById[written.Id], "tracks"));
    }

    [Fact]
    public void PreparingAGoalUsesTheRequestDeviceWhenItsKeyIsNotHeldHere()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        EstateModel model = estate.Estate.Load();
        string key = EstateModel.BodyString(model.ById[estate.OperatorDevice], "publicKey")!;
        JsonObject body = PolicyFixture.Body(model.ById[original]);
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray("intro", "caller-selected-track");
        OpenLegacyReadingRun(estate);

        DeviceSigning preparing = DeviceSigning.Prepare();
        using (estate.Service.ForDeviceRequest(estate.OperatorDevice, key, null, preparing))
        {
            WriteOutcome outcome = RunEstate.WithFixtureKeysOffWorker(() => estate.Service.GoalPropose(new(
                estate.Estate.OperatorId, PolicyFixture.Element(body), original)), estate.OperatorDevice);
            Assert.Equal("prepared", outcome.Problem?.Code);
        }

        RecordPrepared plan = Assert.IsType<RecordPrepared>(preparing.Prepared);
        Assert.Equal(["intro", "item-1"], plan.Record.GetProperty("body").GetProperty("plan").GetProperty("flow")
            .GetProperty("subject").GetProperty("tracks").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public void AGoalPreparedBeforeAReadingRunMustBePreparedAgainIfItNowNeedsOrdinals()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        string key = EstateModel.BodyString(estate.Estate.Load().ById[estate.OperatorDevice], "publicKey")!;
        JsonObject body = PolicyFixture.Body(estate.Estate.Load().ById[original]);
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray("intro", "caller-selected-track");
        RecordPrepared plan;
        using (estate.Service.ForDeviceRequest(estate.OperatorDevice, key))
        {
            RecordPrepareResponse prepared = estate.Service.PrepareRecord(new("goal", estate.Estate.OperatorId,
                PolicyFixture.Element(body), Supersedes: original));
            Assert.True(prepared.Ok, prepared.Problem?.Message);
            plan = prepared.Prepared!;
        }

        OpenLegacyReadingRun(estate);
        using EstateService.RequestDeviceScope scope = estate.Service.ForDeviceRequest(estate.OperatorDevice, key);
        var signer = new StoreSigner(new FileKeyStore(VericairnHome.Path()), estate.OperatorDevice);
        WriteOutcome written = estate.Service.NewSignedRecord(new(plan.Plan, signer.Sign(RecordSigning.Digest(plan.Hash)).Signature));
        Assert.False(written.Ok);
        Assert.Contains("ordinal", written.Problem?.Message);
        EstateModel model = estate.Estate.Load();
        Assert.True(model.IsCurrent(model.ById[original]));
    }

    [Fact]
    public void AGoalStoredWithACheckpointRechecksOrdinalNames()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        StandingAgentRoutingTests.Adopt(estate);
        estate.Estate.SetClock(DateTimeOffset.UtcNow.AddDays(-2));
        estate.Estate.Add("work-order", estate.Estate.OperatorId, """
            {"key":"OLD-1","kind":"ordinary","title":"Older work","intent":"Exercise the checkpoint interval.","scope":["path:song/"],"exitQuestion":"Done?","inputs":[],"deliverables":["song"]}
            """);
        estate.Estate.SetClock(DateTimeOffset.UtcNow);
        EstateModel before = estate.Estate.Load();
        Assert.True(SignedHistory.IntervalDue(before, DateTimeOffset.UtcNow));
        JsonObject body = PolicyFixture.Body(before.ById[original]);
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray("intro", "caller-selected-track");
        var key = new StoreSigner(new FileKeyStore(VericairnHome.Path()), estate.OperatorDevice);
        var custody = new RecordingCustody(VericairnHome.Path(), "file-owner-only");
        custody.BeforeSigning = number =>
        {
            if (number == 1)
                estate.Estate.Add("operation", estate.Estate.OperatorId, LegacyReadingRunBody(estate).ToJsonString(),
                    before.ById[estate.Assignment].Reference, signer: key);
        };
        estate.Service.KeyStores = [custody];

        WriteOutcome outcome = estate.Service.GoalPropose(new(estate.Estate.OperatorId, PolicyFixture.Element(body), original));

        Assert.Equal(2, custody.Reasons.Count);
        Assert.Null(outcome.Written);
        Assert.Contains("ordinal", outcome.Problem?.Message);
        EstateModel after = estate.Estate.Load();
        Assert.True(after.IsCurrent(after.ById[original]));
        Assert.Equal(before.OfType("history-checkpoint").Count(), after.OfType("history-checkpoint").Count());
    }

    [Fact]
    public void AnOutsideDerivedRevisionRetainsAnUnsignedGoalsLongNameAndAllocatesNewOrdinals()
    {
        using var fixture = new FlowFixture(run: false);
        string legacy = new('a', 100);
        JsonObject body = fixture.GoalBody(tracks: new JsonArray(legacy));
        RecordEnvelope original = fixture.Policies.Add("goal", body, sign: false);
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        using IDisposable mcp = service.ForMcpRequest();
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray(legacy, "caller-selected-track");

        RecordWritten written = RunEstate.Ok(service.GoalPropose(new(original.By, PolicyFixture.Element(body), original.Id)));

        EstateModel model = fixture.Estate.Load();
        Assert.Equal([legacy, "item-1"], FlowRuns.Items(model, model.ById[written.Id], "tracks"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewLongInstanceNameIsRejectedEvenWhenOrdinalsWouldBeAllocated(bool fromMcp)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        JsonObject body = PolicyFixture.Body(estate.Estate.Load().ById[original]);
        body["plan"]!["flow"]!["subject"]!["tracks"] = new JsonArray("intro", new string('a', 25));
        using IDisposable? scope = fromMcp ? estate.Service.ForMcpRequest() : null;

        WriteOutcome outcome = estate.Service.GoalPropose(new(estate.Estate.OperatorId, PolicyFixture.Element(body), original));

        Assert.False(outcome.Ok);
        Assert.Contains(outcome.Problem!.Findings, finding => finding.Code == "body.length");
    }

    [Fact]
    public void AGoalPreparedForAnAgentSignatureGetsOrdinalNamesBeforeItIsSigned()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string original = FlowStepRoutingTests.Run(estate);
        EstateModel model = estate.Estate.Load();
        JsonObject body = PolicyFixture.Body(model.ById[original]);
        string person = estate.Estate.OperatorId;
        string order = RunEstate.Ok(estate.Service.NewRecord(new("work-order", person,
            RunEstate.Json("""{"key":"SONG-2","kind":"ordinary","title":"Produce another song","intent":"Produce another song.","scope":["path:song/"],"exitQuestion":"Is the song released?","inputs":[],"deliverables":["song"]}""")))).Id;
        body["plan"]!["workOrders"]![0] = order;
        body["plan"]!["flow"]!["subject"]!["recording"]!["id"] = order;
        string key = EstateModel.BodyString(model.ById[estate.BuilderDevice], "publicKey")!;
        using EstateService.RequestDeviceScope scope = estate.Service.ForDeviceRequest(estate.BuilderDevice, key);

        RecordPrepareResponse prepared = estate.Service.PrepareRecord(new("goal", estate.Estate.BuilderId, JsonSerializer.SerializeToElement(body)));
        Assert.True(prepared.Ok, prepared.Problem?.Message);
        RecordPrepared plan = prepared.Prepared!;
        Assert.Equal(["item-1", "item-2"], plan.Record.GetProperty("body").GetProperty("plan").GetProperty("flow").GetProperty("subject")
            .GetProperty("tracks").EnumerateArray().Select(item => item.GetString()));

        var signer = new StoreSigner(new FileKeyStore(VericairnHome.Path()), estate.BuilderDevice);
        RecordWritten written = RunEstate.Ok(estate.Service.NewSignedRecord(new(plan.Plan, signer.Sign(RecordSigning.Digest(plan.Hash)).Signature)));
        Assert.Equal(plan.Hash, written.Hash);
    }

    [Fact]
    public void AGoalProposedFromABoundReadingRunRecordsOrdinalNames()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string person = estate.Estate.OperatorId;
        string agent = estate.Estate.BuilderId;
        string original = FlowStepRoutingTests.Run(estate);
        JsonObject body = PolicyFixture.Body(estate.Estate.Load().ById[original]);
        string order = RunEstate.Ok(estate.Service.NewRecord(new("work-order", person,
            RunEstate.Json("""{"key":"SONG-2","kind":"ordinary","title":"Produce a second song","intent":"Produce a second song.","scope":["path:song/"],"exitQuestion":"Is the song released?","inputs":[],"deliverables":["song"]}""")))).Id;
        body["plan"]!["workOrders"]![0] = order;
        body["plan"]!["flow"]!["subject"]!["recording"]!["id"] = order;
        string device = RunEstate.Ok(estate.Service.DeviceCreate(new(agent, "Run device", "file") { Purpose = "run" })).Id;
        RunEstate.Ok(estate.Service.DeviceAdmit(new(device, person, "Admit the fixture run device.")));
        new FileKeyStore(VericairnHome.Path()).Remove(estate.OperatorDevice);

        var prepared = RunAdmissionServiceTests.Prepare(estate, RunAdmissionServiceTests.Admission(estate, new object()));
        ObservedMcpWrites.MarkRead(prepared.Directory);
        using IDisposable? bound = estate.Service.ForRunMcp(File.ReadAllText(RunMcpBinding.TicketFile(prepared.Directory)));
        Assert.NotNull(bound);
        RecordWritten written = RunEstate.Ok(estate.Service.GoalPropose(new(agent, JsonSerializer.SerializeToElement(body))));
        EstateModel model = estate.Estate.Load();
        string[] expected = ["item-1", "item-2"];
        Assert.Equal(expected, FlowRuns.Items(model, model.ById[written.Id], "tracks"));
        Assert.Equal(expected, model.ById[written.Id].Body.GetProperty("plan").GetProperty("flow").GetProperty("subject")
            .GetProperty("tracks").EnumerateArray().Select(item => item.GetString()));
    }

    private static void OpenLegacyReadingRun(RunEstate estate)
    {
        RecordEnvelope assignment = estate.Estate.Load().ById[estate.Assignment];
        string subject = $"{assignment.Type}:{assignment.Id}:{assignment.ComputedHash}";
        RunEstate.Ok(estate.Service.NewRecord(new("operation", estate.Estate.OperatorId, PolicyFixture.Element(LegacyReadingRunBody(estate)), subject)));
    }

    private static JsonObject LegacyReadingRunBody(RunEstate estate) => new()
    {
        ["action"] = "agent-run", ["provider"] = "fixture", ["identity"] = "agent-run:legacy-flow",
        ["intent"] = "An open run from before recorded exposure.", ["status"] = "not-started", ["evidence"] = new JsonArray(),
        ["cap"] = new JsonObject { ["wallMinutes"] = 1 },
        ["target"] = new JsonObject
        {
            ["assignment"] = estate.Assignment, ["principal"] = estate.Estate.BuilderId, ["workspace"] = "Fixture workspace",
        },
    };
}
