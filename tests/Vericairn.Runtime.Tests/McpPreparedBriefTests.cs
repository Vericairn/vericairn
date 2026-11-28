// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpPreparedBriefTests
{
    [Fact]
    public void ACleanWorkOrderBriefSurvivesWithholdingItsPreparedRunsDevices()
    {
        using var fixture = new RunMcpTransportFixture(recordReach: "estate");
        using EstateService service = EstateService.Open(fixture.Root);
        string order = service.Record(fixture.Assignment)!.Envelope.GetProperty("subject").GetProperty("id").GetString()!;
        BriefResponse local = Assert.IsType<BriefResponse>(service.BriefContext(order));
        Assert.Null(local.Problem);
        Dictionary<string, JsonElement> localOriginals = Originals(local.Json.GetProperty("context").GetProperty("payload"));
        Assert.Equal(15, localOriginals.Count);
        string[] omitted = [fixture.BuilderDevice, fixture.Device];
        string[] pins = omitted.Select(id => localOriginals[id].GetProperty("pin").GetString()!).ToArray();

        using (service.ForMcpRequest())
        {
            BriefResponse brief = Assert.IsType<BriefResponse>(service.BriefContext(order));
            Assert.Null(brief.Problem);
            ContextResponse context = service.Context(order);
            Assert.Null(context.Problem);
            foreach (JsonElement payload in new[] { brief.Json.GetProperty("context").GetProperty("payload"), context.Package!.Payload })
            {
                Dictionary<string, JsonElement> originals = Originals(payload);
                Assert.Equal(13, originals.Count);
                Assert.Contains(order, originals.Keys, StringComparer.Ordinal);
                Assert.Equal(omitted.Order(StringComparer.Ordinal), localOriginals.Keys.Except(originals.Keys).Order(StringComparer.Ordinal));
                Dictionary<string, JsonElement> withheld = payload.GetProperty("withheld").EnumerateArray()
                    .ToDictionary(source => source.GetProperty("id").GetString()!, StringComparer.Ordinal);
                Assert.Equal(omitted.Order(StringComparer.Ordinal), withheld.Keys.Order(StringComparer.Ordinal));
                Assert.Contains("Mandatory originals were withheld", payload.GetProperty("completeness").GetString(), StringComparison.Ordinal);
                for (int i = 0; i < omitted.Length; i++)
                {
                    JsonElement source = withheld[omitted[i]];
                    Assert.True(source.GetProperty("mandatory").GetBoolean());
                    Assert.Equal("device", source.GetProperty("type").GetString());
                    Assert.Equal(localOriginals[omitted[i]].GetProperty("hash").GetString(), source.GetProperty("hash").GetString());
                    Assert.Equal(pins[i], source.GetProperty("pin").GetString());
                    Assert.False(source.TryGetProperty("content", out _));
                }
            }
            Assert.DoesNotContain("Required originals follow in full", brief.Markdown, StringComparison.Ordinal);

            foreach (string pin in pins)
            {
                ContextReadResponse refused = service.ContextRead(pin);
                Assert.Equal("mcp.exposure", refused.Problem?.Code);
                Assert.Null(refused.Content);
            }
        }

        var directory = new RunDirectory(service.Session.Manifest.Estate, fixture.Run);
        Assert.False(ObservedMcpWrites.HasRead(directory));
        using IDisposable bound = Assert.IsAssignableFrom<IDisposable>(service.ForRunMcp(File.ReadAllText(fixture.TicketPath)));
        for (int i = 0; i < omitted.Length; i++)
        {
            ContextReadResponse original = service.ContextRead(pins[i]);
            Assert.Null(original.Problem);
            Assert.Equal(localOriginals[omitted[i]].GetProperty("content").GetBytesFromBase64(), original.Content);
        }
        Assert.True(ObservedMcpWrites.HasRead(directory));
    }

    private static Dictionary<string, JsonElement> Originals(JsonElement payload) => payload.GetProperty("originals").EnumerateArray()
        .ToDictionary(source => source.GetProperty("id").GetString()!, StringComparer.Ordinal);
}
