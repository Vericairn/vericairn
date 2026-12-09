// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

public sealed partial class NetworkMcpTokenTests
{
    [Fact]
    public async Task PublicMcpRequestRateReportsPeerAndRuntimeCapacity()
    {
        const string authority = "runtime.example:8443";
        using var estate = new TestEstate(3);
        var log = new ConcurrentQueue<string>();
        await using var host = new DaemonHost(EstateService.Open(estate.Root), Path.Combine(estate.Root, "endpoint.json"), estate.Root,
            new DaemonOptions { Time = new FixedPublicClock(), Log = log.Enqueue }, certificates: null, identity: null);
        var oauth = new McpOAuth(host, new McpPublicEndpoint(authority, string.Empty, string.Empty), estate.Root, custody: null);

        for (int request = 0; request < 180; request++)
            Assert.Equal(StatusCodes.Status401Unauthorized, (await RequestAsync(1)).StatusCode);
        await AssertRateRefusalAsync(1, "mcp-requests-peer", 180, 180);

        for (int request = 180; request < 2_048; request++)
            Assert.Equal(StatusCodes.Status401Unauthorized, (await RequestAsync((byte)(1 + request / 180))).StatusCode);
        await AssertRateRefusalAsync(20, "mcp-requests-total", 0, 2_048);

        async Task<HttpResponse> RequestAsync(byte source)
        {
            var context = new DefaultHttpContext { RequestAborted = Stop };
            context.Connection.RemoteIpAddress = new IPAddress([192, 0, 2, source]);
            context.Request.Method = HttpMethods.Get;
            context.Request.Path = "/mcp";
            context.Request.Host = new HostString(authority);
            await oauth.InvokeAsync(context, _ => throw new InvalidOperationException("A request without a token cannot dispatch."));
            return context.Response;
        }

        async Task AssertRateRefusalAsync(byte source, string label, int peerCount, int totalCount)
        {
            HttpResponse response = await RequestAsync(source);
            Assert.Equal(StatusCodes.Status429TooManyRequests, response.StatusCode);
            Assert.Equal("60", response.Headers.RetryAfter.ToString());
            AssertPublicLimitLog(log, label, peerCount, totalCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicCallsReportCapacity(bool runtime)
    {
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(log: log.Enqueue);
        TokenPair tokens = await AuthorizeAsync(fixture, DocumentId, "read");
        DeviceRow device = Assert.Single(fixture.Socket.Devices(), d => d.Profiles?.Contains("token", StringComparer.Ordinal) == true);
        using var wire = new McpWire(fixture.NewPublicClient());
        wire.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
        await wire.InitializeAsync(Legacy);

        McpSessions sessions = fixture.Host.Mcp.Sessions;
        var held = new List<IDisposable>();
        try
        {
            // Hold call slots directly so the response is measured without depending on a slow operation.
            for (int index = 0; index < (runtime ? 8 : 4); index++)
            {
                string owner = runtime ? $"other-device-{index / 4}" : device.Id;
                held.Add(Assert.IsAssignableFrom<IDisposable>(sessions.TryCall(owner)));
            }

            using HttpResponseMessage response = await SendPublicRpcAsync(wire, McpWire.Request("ping"));
            AssertPublicRpcCapacity(response, log, "mcp-calls");
        }
        finally
        {
            foreach (IDisposable call in held) call.Dispose();
        }

        Assert.Equal(HttpStatusCode.OK, (await wire.PostAsync(McpWire.Request("ping"))).Status);
    }

    [Fact]
    public async Task PublicLegacyInitializeReportsSessionCapacity()
    {
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(time: new FixedPublicClock(), log: log.Enqueue);
        TokenPair tokens = await AuthorizeAsync(fixture, DocumentId, "read");
        using var wire = new McpWire(fixture.NewPublicClient());
        wire.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);

        // Take the initial sweep before seeding sessions for synthetic peers, and keep the sweep clock fixed.
        await ModernAsync(wire, "server/discover");
        McpSessions sessions = fixture.Host.Mcp.Sessions;
        McpSession? last = null;
        for (int index = 0; index < 64; index++)
        {
            var owner = new AuthenticatedDevice($"other-device-{index / 4}", fixture.Estate.BuilderId, string.Empty, LocalNetwork: false);
            last = Assert.IsType<McpSession>(sessions.Open(owner, "token", Legacy));
        }

        Assert.Equal(64, sessions.Count);
        using HttpResponseMessage response = await SendPublicRpcAsync(wire, McpWire.Request("initialize", new JsonObject { ["protocolVersion"] = Legacy }));
        AssertPublicRpcCapacity(response, log, "mcp-sessions");
        Assert.False(response.Headers.Contains("Mcp-Session-Id"));
        sessions.End(last!);
        await wire.InitializeAsync(Legacy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicStreamsReportCapacityInBothRevisions(bool modern)
    {
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(log: log.Enqueue);
        TokenPair tokens = await AuthorizeAsync(fixture, DocumentId, "read");
        using var wire = new McpWire(fixture.NewPublicClient());
        wire.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
        await wire.InitializeAsync(Legacy);

        var streams = new List<HttpResponseMessage>();
        try
        {
            for (int index = 0; index < 4; index++)
            {
                HttpResponseMessage stream = await ListenPublicAsync();
                streams.Add(stream);
                Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
                Assert.Equal(EventVocabulary.StreamMediaType, stream.Content.Headers.ContentType?.MediaType);
            }

            Assert.Equal(4, fixture.Host.EventStreams.Total);
            using HttpResponseMessage refused = modern ? await ListenPublicAsync() : await wire.OpenStreamAsync();
            AssertPublicRpcCapacity(refused, log, "mcp-streams");
        }
        finally
        {
            foreach (HttpResponseMessage stream in streams) stream.Dispose();
        }

        Task<HttpResponseMessage> ListenPublicAsync() => SendPublicRpcAsync(wire, McpWire.Request("subscriptions/listen", new JsonObject
        {
            ["notifications"] = new JsonObject(),
            ["_meta"] = new JsonObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = Modern,
                ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            },
        }), modernMethod: "subscriptions/listen");
    }

    private static async Task<HttpResponseMessage> SendPublicRpcAsync(McpWire wire, JsonObject message, string? modernMethod = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (modernMethod is not null)
        {
            request.Headers.Add("MCP-Protocol-Version", Modern);
            request.Headers.Add("Mcp-Method", modernMethod);
        }
        else if (wire.Session is not null)
        {
            request.Headers.Add("Mcp-Session-Id", wire.Session);
            request.Headers.Add("MCP-Protocol-Version", Legacy);
        }

        return await wire.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Stop);
    }

    private static void AssertPublicRpcCapacity(HttpResponseMessage response, IEnumerable<string> log, string limit)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        Assert.Contains($"public MCP limit {limit} refused: peer=ipv4", log);
    }
}
