// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpStatusReadViewTests
{
    [Fact]
    public void StatusDerivesWorkStateFromVisibleRecords()
    {
        using var fixture = new FlowFixture();
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        RecordEnvelope hidden = fixture.Add("work-status", new() { ["status"] = "active", ["note"] = "Outside progress." },
            subject: fixture.Work.Reference);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(hidden), "fixture");

        string? State(JsonElement json) => Assert.Single(json.GetProperty("workOrders").EnumerateArray(),
            row => row.GetProperty("id").GetString() == fixture.Work.Id).GetProperty("status").GetString();

        Assert.Equal("active", State(service.Status().Json));
        using IDisposable mcp = service.ForMcpRequest();
        Assert.Equal("planned", State(service.Status().Json));
    }
}
