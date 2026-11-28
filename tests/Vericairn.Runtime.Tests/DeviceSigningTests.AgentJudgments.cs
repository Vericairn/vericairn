// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class DeviceSigningTests
{
    [Theory]
    [InlineData("decision", false)]
    [InlineData("decision", true)]
    [InlineData("acceptance", false)]
    [InlineData("acceptance", true)]
    public void ThePersonRecordsAnAgentsJudgmentWhenPresenceIsRequired(string type, bool deviceRequest)
    {
        using var estate = new TestEstate(3);
        NewRecordRequest judgment = PresenceDraft(estate, type) with { By = estate.BuilderId };
        if (!deviceRequest) RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        _ = Authority(estate, service);
        WriteOutcome created = service.DeviceCreate(new(estate.BuilderId, "Test agent device", "file"));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        Assert.True(service.DeviceAdmit(new(device, estate.OperatorId, "Admit the agent's device.")).Ok);
        string key = EstateModel.BodyString(estate.Load().ById[device], "publicKey")!;
        using var scope = deviceRequest ? service.ForDeviceRequest(device, key) : null;

        WriteOutcome refused = service.NewRecord(judgment);

        Assert.Null(refused.Written);
        Assert.Equal("presence-required", refused.Problem?.Code);
        Assert.Contains(device, refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains($"This {type} must be recorded by the person using their presence device.", refused.Problem.Message, StringComparison.Ordinal);
        Assert.Empty(estate.Load().OfType(type));
    }
}
