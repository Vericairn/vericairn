// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class DeviceSigningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePersonRecordsAnAgentsDecisionWhenPresenceIsRequired(bool deviceRequest)
    {
        using var estate = new TestEstate(3);
        var judgment = new NewRecordRequest("decision", estate.BuilderId,
            DecisionTimestampHistoryTests.Body(estate.BuilderId, RecordParser.FormatTimestamp(estate.Clock)));
        if (!deviceRequest) RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        (string device, string key) = AdmitAgentDevice(estate, service);
        using var scope = deviceRequest ? service.ForDeviceRequest(device, key) : null;

        WriteOutcome refused = service.NewRecord(judgment);

        Assert.Null(refused.Written);
        AssertAgentDecisionRefusal(refused.Problem, device);
        if (deviceRequest)
        {
            RecordPrepareResponse prepared = service.PrepareRecord(judgment);
            Assert.Null(prepared.Prepared);
            AssertAgentDecisionRefusal(prepared.Problem, device);
        }

        Assert.Empty(estate.Load().OfType("decision"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void TheAgentCanAcceptItsOrdinaryWork(bool deviceRequest, bool charterPresence)
    {
        using var estate = new TestEstate(3);
        NewRecordRequest acceptance = AgentSelfAcceptance(estate);
        if (charterPresence) RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        (string device, string key) = AdmitAgentDevice(estate, service);
        using var scope = deviceRequest ? service.ForDeviceRequest(device, key) : null;

        WriteOutcome written = service.NewRecord(acceptance);

        Assert.True(written.Ok, written.Problem?.Message);
        AssertAgentAcceptance(estate, device, written);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheAgentCanSignItsOwnPreparedAcceptance(bool charterPresence)
    {
        using var estate = new TestEstate(3);
        NewRecordRequest acceptance = AgentSelfAcceptance(estate);
        if (charterPresence) RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        (string device, string key) = AdmitAgentDevice(estate, service);
        RecordPrepareResponse prepared;
        using (service.ForDeviceRequest(device, key))
            prepared = service.PrepareRecord(acceptance);

        Assert.True(prepared.Ok, prepared.Problem?.Message);
        RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
        Assert.Empty(estate.Load().OfType("acceptance"));
        var signer = new StoreSigner(DeviceKeyStores.Named("file"), device);
        string signature = signer.Sign(RecordSigning.Digest(plan.Hash)).Signature;

        WriteOutcome written;
        using (service.ForDeviceRequest(device, key))
            written = service.NewSignedRecord(new(plan.Plan, signature));

        Assert.True(written.Ok, written.Problem?.Message);
        Assert.Equal((plan.Id, plan.Hash), (written.Written!.Id, written.Written.Hash));
        AssertAgentAcceptance(estate, device, written);
    }

    private static (string Device, string Key) AdmitAgentDevice(TestEstate estate, EstateService service)
    {
        _ = Authority(estate, service);
        WriteOutcome created = service.DeviceCreate(new(estate.BuilderId, "Test agent device", "file"));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        Assert.True(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the agent's device.")).Ok);
        return (device, EstateModel.BodyString(estate.Load().ById[device], "publicKey")!);
    }

    private static NewRecordRequest AgentSelfAcceptance(TestEstate estate)
    {
        (RecordEnvelope order, RecordEnvelope review) = AcceptanceBasisOutcomeTests.OrdinaryWorkWithReview(estate, "pass");
        using JsonDocument body = JsonDocument.Parse(AcceptanceBasisOutcomeTests.Body(review.Id, self: true));
        return new("acceptance", estate.BuilderId, body.RootElement.Clone(), $"work-order:{order.Id}:{order.ComputedHash}");
    }

    private static void AssertAgentAcceptance(TestEstate estate, string device, WriteOutcome written)
    {
        RecordEnvelope record = Assert.Single(estate.Load().OfType("acceptance"));
        Assert.Equal(written.Written!.Id, record.Id);
        Assert.Equal(estate.BuilderId, record.By);
        Assert.True(record.Body.GetProperty("self").GetBoolean());
        Assert.Equal(device, Assert.Single(record.Signatures).Device);
    }

    private static void AssertAgentDecisionRefusal(Problem? problem, string device)
    {
        Assert.Equal("presence-required", problem?.Code);
        Assert.Contains(device, problem!.Message, StringComparison.Ordinal);
        Assert.Contains("This decision must be recorded by the person using their presence device.", problem.Message, StringComparison.Ordinal);
    }
}
