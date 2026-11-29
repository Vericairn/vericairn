// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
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

    [Fact]
    public void AWithheldPreparedRunIntentAndItsDevicesStayInTheSelection()
    {
        using var fixture = new RunMcpTransportFixture(recordReach: "estate");
        using EstateService service = EstateService.Open(fixture.Root);
        string order = service.Record(fixture.Assignment)!.Envelope.GetProperty("subject").GetProperty("id").GetString()!;
        BriefResponse local = Assert.IsType<BriefResponse>(service.BriefContext(order));
        Assert.Null(local.Problem);
        Dictionary<string, JsonElement> localOriginals = Originals(local.Json.GetProperty("context").GetProperty("payload"));
        Assert.Equal(15, localOriginals.Count);
        RecordEnvelope intent = service.Session.Load().ById[fixture.Run];
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(intent), "fixture");
        string[] omitted = [intent.Id, fixture.BuilderDevice, fixture.Device];

        using IDisposable mcp = service.ForMcpRequest();
        BriefResponse brief = Assert.IsType<BriefResponse>(service.BriefContext(order));
        Assert.Null(brief.Problem);
        ContextResponse context = service.Context(order);
        Assert.Null(context.Problem);
        foreach (JsonElement payload in new[] { brief.Json.GetProperty("context").GetProperty("payload"), context.Package!.Payload })
        {
            Dictionary<string, JsonElement> originals = Originals(payload);
            Assert.Equal(12, originals.Count);
            Dictionary<string, JsonElement> withheld = payload.GetProperty("withheld").EnumerateArray()
                .ToDictionary(source => source.GetProperty("id").GetString()!, StringComparer.Ordinal);
            Assert.Equal(omitted.Order(StringComparer.Ordinal), localOriginals.Keys.Except(originals.Keys).Order(StringComparer.Ordinal));
            Assert.Equal(omitted.Order(StringComparer.Ordinal), withheld.Keys.Order(StringComparer.Ordinal));
            foreach (string id in omitted)
            {
                Assert.True(withheld[id].GetProperty("mandatory").GetBoolean());
                Assert.Equal(localOriginals[id].GetProperty("pin").GetString(), withheld[id].GetProperty("pin").GetString());
            }
            Assert.Contains("Mandatory originals were withheld", payload.GetProperty("completeness").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AWithheldOptionalDocumentLeavesTheSelectionIncomplete()
    {
        using var estate = new TestEstate(recordFormat: 2);
        estate.Add("work-order", estate.OperatorId, HandoffTests.Order.Replace("Continue from records.", "Read docs/notes.md for context.", StringComparison.Ordinal));
        RecordEnvelope document = ContextTests.AddDocument(estate, "docs/notes.md", Encoding.UTF8.GetBytes("Notes.\n"));
        using EstateService service = EstateService.Open(estate.Root);
        BriefResponse local = Assert.IsType<BriefResponse>(service.Brief("H-1"));
        Assert.Null(local.Problem);
        JsonElement localPayload = local.Json.GetProperty("context").GetProperty("payload");
        Assert.Contains(localPayload.GetProperty("originals").EnumerateArray(),
            source => source.TryGetProperty("revision", out JsonElement id) && id.GetString() == document.Id);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(document), "fixture");

        using IDisposable mcp = service.ForMcpRequest();
        BriefResponse brief = Assert.IsType<BriefResponse>(service.Brief("H-1"));
        Assert.Null(brief.Problem);
        ContextResponse context = service.Context("H-1");
        Assert.Null(context.Problem);
        foreach (JsonElement payload in new[] { brief.Json.GetProperty("context").GetProperty("payload"), context.Package!.Payload })
        {
            JsonElement withheld = Assert.Single(payload.GetProperty("withheld").EnumerateArray(),
                source => source.TryGetProperty("id", out JsonElement id) && id.GetString() == document.Id);
            Assert.False(withheld.GetProperty("mandatory").GetBoolean());
            Assert.Equal("withheld-by-access", withheld.GetProperty("state").GetString());
            Assert.StartsWith("Mandatory originals are inlined;", payload.GetProperty("completeness").GetString(), StringComparison.Ordinal);
        }
        Assert.DoesNotContain("## Originals (complete)", brief.Markdown, StringComparison.Ordinal);
    }

    private static Dictionary<string, JsonElement> Originals(JsonElement payload) => payload.GetProperty("originals").EnumerateArray()
        .ToDictionary(source => source.GetProperty("id").GetString()!, StringComparer.Ordinal);
}
