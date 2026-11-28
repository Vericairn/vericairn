// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed partial class WritePresenceApiTests
{
    [Fact]
    public async Task TheLocalSocketRecordsAnAgentsOrdinaryWorkAcceptance()
    {
        using var estate = new TestEstate(3);
        (RecordEnvelope order, RecordEnvelope review) = AcceptanceBasisOutcomeTests.OrdinaryWorkWithReview(estate, "pass");
        JsonObject charter = JsonNode.Parse(estate.Estate.Body.GetRawText())!.AsObject();
        charter["policies"]!["presence"] = "per-signature";
        estate.Add("estate", estate.OperatorId, charter.ToJsonString(), supersedes: estate.Estate.Id);
        CancellationToken token = TestContext.Current.CancellationToken;
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false, cancellationToken: token);
        using var socket = new VericairnClient(host.Endpoint);
        WriteOutcome first = socket.DeviceCreate(new(estate.OperatorId, "Test operator device", "file"));
        Assert.True(first.Ok, first.Problem?.Message);
        Assert.True(socket.DeviceAdmit(new(first.Written!.Id, estate.OperatorId, "Admit the first authority.")).Ok);
        WriteOutcome agent = socket.DeviceCreate(new(estate.BuilderId, "Test agent device", "file"));
        Assert.True(agent.Ok, agent.Problem?.Message);
        Assert.True(socket.DeviceAdmit(new(agent.Written!.Id, estate.OperatorId, "Admit the agent's device.")).Ok);
        using JsonDocument body = JsonDocument.Parse(AcceptanceBasisOutcomeTests.Body(review.Id, self: true));
        var request = new NewRecordRequest("acceptance", estate.BuilderId, body.RootElement, $"work-order:{order.Id}:{order.ComputedHash}");

        WriteOutcome written = await socket.NewRecordAsync(request, token);

        Assert.True(written.Ok, written.Problem?.Message);
        RecordEnvelope acceptance = Assert.Single(estate.Load().OfType("acceptance"));
        Assert.Equal(written.Written!.Id, acceptance.Id);
        Assert.Equal(agent.Written.Id, Assert.Single(acceptance.Signatures).Device);
    }
}
