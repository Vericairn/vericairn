// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpPreparedBriefTests
{
    [Fact]
    public void ACleanWorkOrderBriefSurvivesWithholdingItsPreparedRunsDevices()
    {
        using var fixture = new RunMcpTransportFixture();
        using EstateService service = EstateService.Open(fixture.Root);
        string order = service.Record(fixture.Assignment)!.Envelope.GetProperty("subject").GetProperty("id").GetString()!;
        BriefResponse local = Assert.IsType<BriefResponse>(service.BriefContext(order));
        Assert.Null(local.Problem);
        Assert.Contains(fixture.Device, OriginalIds(local.Json.GetProperty("context").GetProperty("payload")), StringComparer.Ordinal);

        using IDisposable mcp = service.ForMcpRequest();
        BriefResponse brief = Assert.IsType<BriefResponse>(service.BriefContext(order));
        Assert.Null(brief.Problem);
        ContextResponse context = service.Context(order);
        Assert.Null(context.Problem);
        foreach (JsonElement payload in new[] { brief.Json.GetProperty("context").GetProperty("payload"), context.Package!.Payload })
        {
            Assert.Contains(order, OriginalIds(payload), StringComparer.Ordinal);
            Assert.DoesNotContain(payload.GetProperty("originals").EnumerateArray(), original =>
                original.TryGetProperty("type", out JsonElement type) && type.GetString() == "device"
                && original.GetProperty("id").GetString() == fixture.Device);
        }
    }

    private static IEnumerable<string?> OriginalIds(JsonElement payload) => payload.GetProperty("originals").EnumerateArray()
        .Select(original => original.TryGetProperty("id", out JsonElement id) ? id.GetString() : null);
}
