// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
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
}
