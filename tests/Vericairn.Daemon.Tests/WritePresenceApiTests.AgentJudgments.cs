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

    [Fact]
    public async Task DirectLocalNetworkRequestsRecordAnAgentsSelfAcceptanceAndRefuseItsDecision()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        string localDevice = AdmitAgentDevice(harness);
        RuntimeConnection paired = harness.Pair(harness.Estate.BuilderId);
        using VericairnClient client = harness.Connections.Connect(paired);

        string acceptance = await AssertAgentSelfAcceptanceAndDecisionRefusal(harness.Estate, client, localDevice);

        Assert.Collection(LocalNetworkLedger.Read(Path.GetDirectoryName(DaemonHost.EndpointFilePath(harness.Estate.Root))!),
            written => Assert.Equal((paired.Device, "written", acceptance), (written.Device, written.State, written.Record)),
            refused => Assert.Equal((paired.Device, "failed", (string?)null), (refused.Device, refused.State, refused.Record)));
    }

    [Fact]
    public async Task SignedLoopbackRequestsRecordAnAgentsSelfAcceptanceAndRefuseItsDecision()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        string localDevice = AdmitAgentDevice(harness);
        DeviceRequestSigner signer = Assert.IsType<DeviceRequestSigner>(DeviceRequestSigner.Find(localDevice));
        using VericairnClient client = VericairnClient.Loopback(harness.Host.Endpoint, signer);

        await AssertAgentSelfAcceptanceAndDecisionRefusal(harness.Estate, client, localDevice);
    }

    private static string AdmitAgentDevice(LocalNetworkHarness harness)
    {
        WriteOutcome device = harness.Socket.DeviceCreate(new(harness.Estate.BuilderId, "Test agent device", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admission = harness.Socket.DeviceAdmit(new(device.Written!.Id, harness.Estate.OperatorId, "Admit the agent's device."));
        Assert.True(admission.Ok, admission.Problem?.Message);
        return device.Written.Id;
    }

    private static async Task<string> AssertAgentSelfAcceptanceAndDecisionRefusal(TestEstate estate, VericairnClient client, string device)
    {
        (RecordEnvelope order, RecordEnvelope review) = AcceptanceBasisOutcomeTests.OrdinaryWorkWithReview(estate, "pass");
        using JsonDocument body = JsonDocument.Parse(AcceptanceBasisOutcomeTests.Body(review.Id, self: true));
        var acceptanceRequest = new NewRecordRequest("acceptance", estate.BuilderId, body.RootElement, $"work-order:{order.Id}:{order.ComputedHash}");
        CancellationToken token = TestContext.Current.CancellationToken;

        WriteOutcome written = await client.NewRecordAsync(acceptanceRequest, token);

        Assert.True(written.Ok, written.Problem?.Message);
        RecordEnvelope acceptance = Assert.Single(estate.Load().OfType("acceptance"));
        Assert.Equal(written.Written!.Id, acceptance.Id);
        Assert.Equal(estate.BuilderId, acceptance.By);
        Assert.Equal(device, Assert.Single(acceptance.Signatures).Device);

        string priorDecision = Assert.Single(estate.Load().OfType("decision")).Id;
        var decisionRequest = new NewRecordRequest("decision", estate.BuilderId, DecisionBody(estate.OperatorId));

        WriteOutcome refused = await client.NewRecordAsync(decisionRequest, token);

        Assert.Equal("presence-required", refused.Problem?.Code);
        Assert.Contains("This decision must be recorded by the person using their presence device.", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(refused.Written);
        Assert.Equal(priorDecision, Assert.Single(estate.Load().OfType("decision")).Id);
        return acceptance.Id;
    }
}
