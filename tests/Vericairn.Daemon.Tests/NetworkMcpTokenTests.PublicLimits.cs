// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed partial class NetworkMcpTokenTests
{
    [Fact]
    public async Task SharedAddressSupportsConcurrentTokenClientsAndTheirServerStreams()
    {
        await using PublicHarness fixture = await PublicHarness.StartAsync();
        string app = await RegisterAsync(fixture.Http);
        var clients = new List<McpWire>();
        var streams = new List<HttpResponseMessage>();
        try
        {
            for (int i = 0; i < 6; ++i)
            {
                TokenPair tokens = await AuthorizeAsync(fixture, app, "read");
                var wire = new McpWire(fixture.NewPublicClient());
                clients.Add(wire);
                wire.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
                await wire.InitializeAsync(Legacy);
                HttpResponseMessage stream = await wire.OpenStreamAsync();
                streams.Add(stream);
                Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
                Assert.Equal(EventVocabulary.StreamMediaType, stream.Content.Headers.ContentType?.MediaType);
            }

            // Each HTTP/1.1 GET remains open as each client issues another request on a second connection.
            var calls = await Task.WhenAll(clients.Select(wire => wire.PostAsync(McpWire.Request("tools/list"))));
            Assert.All(calls, call => Assert.Equal(HttpStatusCode.OK, call.Status));
            using HttpClient browser = fixture.NewPublicClient();
            using HttpResponseMessage metadata = await browser.GetAsync(McpOAuth.ResourceMetadata, Stop);
            Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
            Assert.Equal(clients.Count, fixture.Host.EventStreams.Total);
        }
        finally
        {
            foreach (HttpResponseMessage stream in streams) stream.Dispose();
            foreach (McpWire client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task FullPublicListenerAndDeviceStreamsLeaveTheLocalSocketAvailable()
    {
        var log = new ConcurrentQueue<string>();
        int publicConnections = 0;
        // Model three distinct peers over loopback while exercising the normal per-peer and total caps.
        await using PublicHarness fixture = await PublicHarness.StartAsync(connectionPeer: _ =>
        {
            int connection = Interlocked.Increment(ref publicConnections) - 1;
            return new IPAddress([192, 0, 2, (byte)(1 + connection / McpPublicConnections.PeerLimit)]);
        }, log: log.Enqueue);
        DeviceRequestSigner[] signers = [CreateDevice(fixture.Estate.OperatorId, "Operator desktop"),
            CreateDevice(fixture.Estate.OperatorId, "Operator laptop"), CreateDevice(fixture.Estate.BuilderId, "Builder desktop"),
            CreateDevice(fixture.Estate.BuilderId, "Builder laptop")];
        fixture.Socket.Dispose();

        var clients = new List<HttpClient>();
        var streams = new List<HttpResponseMessage>();
        try
        {
            foreach (DeviceRequestSigner signer in signers)
            {
                HttpClient client = Keep(VericairnClient.SignedHttp(fixture.Host.Endpoint, signer));
                for (int i = 0; i < EventRoutes.StreamsPerDevice; ++i)
                {
                    using var opening = new HttpRequestMessage(HttpMethod.Get, "/v1/events");
                    opening.Headers.Accept.ParseAdd(EventVocabulary.StreamMediaType);
                    HttpResponseMessage stream = await client.SendAsync(opening, HttpCompletionOption.ResponseHeadersRead, Stop);
                    streams.Add(stream);
                    Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
                }
            }

            // Keep four ordinary signed API connections open as well, one per device.
            HttpClient[] api = signers.Select(signer => Keep(VericairnClient.SignedHttp(fixture.Host.Endpoint, signer))).ToArray();
            foreach (HttpClient client in api)
            {
                using HttpResponseMessage health = await client.GetAsync("/v1/health", Stop);
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            }

            HttpClient[] publicClients = [.. Enumerable.Range(0, McpPublicConnections.TotalLimit).Select(_ => Keep(fixture.NewPublicClient()))];
            await FillPublicSlotsAsync(publicClients);

            Assert.Equal(McpPublicConnections.TotalLimit, Volatile.Read(ref publicConnections));
            await AssertPublicCapacityAsync(fixture, log, HttpStatusCode.ServiceUnavailable, "total-connections",
                McpPublicConnections.TotalLimit, McpPublicConnections.HardTotalLimit);
            publicClients[0].Dispose();
            await AssertPublicResponseAfterCleanupAsync(fixture, HttpStatusCode.Unauthorized, HttpStatusCode.ServiceUnavailable);

            Assert.Equal(EventRoutes.StreamsPerRuntime, fixture.Host.EventStreams.Total);
            using HttpResponseMessage refused = await api[0].GetAsync("/v1/events", Stop);
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            using var owner = new VericairnClient(fixture.Host.Endpoint);
            Assert.Equal(fixture.Estate.Estate.Id, (await owner.HealthAsync(Stop)).Estate);
        }
        finally
        {
            foreach (HttpResponseMessage stream in streams) stream.Dispose();
            foreach (HttpClient client in clients) client.Dispose();
        }

        HttpClient Keep(HttpClient client)
        {
            clients.Add(client);
            return client;
        }

        DeviceRequestSigner CreateDevice(string principal, string name)
        {
            WriteOutcome created = fixture.Socket.DeviceCreate(new DeviceCreateRequest(principal, name, "file", ["embedded", "loopback"]));
            Assert.True(created.Ok, created.Problem?.Message);
            string device = created.Written!.Id;
            WriteOutcome admitted = fixture.Socket.DeviceAdmit(new AdmitRequest(device, fixture.Estate.OperatorId, "Fixture device."));
            Assert.True(admitted.Ok, admitted.Problem?.Message);
            return new DeviceRequestSigner(new FileKeyStore(VericairnHome.Path()), device);
        }
    }

    [Fact]
    public async Task PublicPeerCapacityReturnsRetryAfterAndHardLimitClosesBeforeTls()
    {
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(log: log.Enqueue);
        HttpClient[] held = [.. Enumerable.Range(0, McpPublicConnections.PeerLimit).Select(_ => fixture.NewPublicClient())];
        try
        {
            await FillPublicSlotsAsync(held);
            await AssertPublicCapacityAsync(fixture, log, HttpStatusCode.TooManyRequests, "peer-connections",
                McpPublicConnections.PeerLimit, McpPublicConnections.HardPeerLimit);
            held[0].Dispose();
            await AssertPublicResponseAfterCleanupAsync(fixture, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests);
        }
        finally
        {
            foreach (HttpClient client in held) client.Dispose();
        }
    }

    [Fact]
    public async Task PublicIdleTimeoutReleasesConnectionsWithoutEndingAServerStream()
    {
        TimeSpan idle = TimeSpan.FromSeconds(8);
        await using PublicHarness fixture = await PublicHarness.StartAsync(idleTimeout: idle);
        string clientId = await RegisterAsync(fixture.Http);
        TokenPair tokens = await AuthorizeAsync(fixture, clientId, "read");
        fixture.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
        using var wire = new McpWire(fixture.Http);
        await wire.InitializeAsync(Legacy);
        using HttpResponseMessage stream = await wire.OpenStreamAsync();
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        using var events = new StreamReader(await stream.Content.ReadAsStreamAsync(Stop));
        Assert.Equal(": vericairn mcp server stream", await events.ReadLineAsync(Stop));

        HttpClient[] held = [.. Enumerable.Range(0, McpPublicConnections.PeerLimit - 2).Select(_ => fixture.NewPublicClient())];
        try
        {
            using SslStream inactive = await fixture.OpenTlsAsync(Stop);
            var issuer = new Uri(fixture.Issuer);
            await inactive.WriteAsync(Encoding.ASCII.GetBytes($"GET /mcp HTTP/1.1\r\nHost: {issuer.Authority}\r\n\r\n"), Stop);
            Assert.Equal((int)HttpStatusCode.Unauthorized, (await RawHttp.ReadResponseAsync(inactive, Stop)).Status);
            await FillPublicSlotsAsync(held);
            using HttpClient probe = fixture.NewPublicClient();
            using (HttpResponseMessage full = await probe.GetAsync("/mcp", Stop))
                Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            await AssertTransportClosedAsync(inactive, deadline.Token);
            await AssertPublicResponseAfterCleanupAsync(fixture, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests);
            Assert.Equal(1, fixture.Host.EventStreams.Total);
            Assert.Equal(": keep-alive", await McpWire.ReadUntilAsync(events, line => line.Length > 0));
        }
        finally
        {
            foreach (HttpClient client in held) client.Dispose();
        }
    }

    [Fact]
    public async Task PublicSlowHandshakeClosesWithinHandshakeTimeout()
    {
        await using PublicHarness fixture = await PublicHarness.StartAsync();
        HttpClient[] held = [.. Enumerable.Range(0, McpPublicConnections.PeerLimit).Select(_ => fixture.NewPublicClient())];
        try
        {
            await FillPublicSlotsAsync(held);
            int port = new Uri(fixture.Issuer).Port;
            TimeSpan closeWindow = TimeSpan.FromSeconds(9);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            deadline.CancelAfter(closeWindow);

            // Every remaining slot is held by a client that sends no ClientHello. These sockets close at the TLS deadline.
            TimeSpan[] elapsed = await Task.WhenAll(Enumerable.Range(0, McpPublicConnections.HardPeerLimit - McpPublicConnections.PeerLimit)
                .Select(_ => ObserveIdleCloseAsync(port, deadline.Token)));
            Assert.All(elapsed, time => Assert.InRange(time, TimeSpan.FromSeconds(4), closeWindow));
            await AssertPublicResponseAfterCleanupAsync(fixture, HttpStatusCode.TooManyRequests);
        }
        finally
        {
            foreach (HttpClient client in held) client.Dispose();
        }
    }

    [Fact]
    public async Task AFullPublicGatewayLeavesTheLocalSocketAvailable()
    {
        await using var gateway = new RelayTests.InProcessRelay(TimeProvider.System, gatewayDomain: RelayTests.GatewayDomain);
        await using PublicHarness fixture = await PublicHarness.StartAsync(gateway);
        var held = new List<SslStream>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            for (int i = 0; i < 31; i++)
            {
                // Spread the streams across relay ingress source budgets.
                held.Add(await fixture.OpenTlsAsync(deadline.Token, new IPAddress([192, 0, 2, (byte)(i / 3 + 1)])));
            }

            using HttpResponseMessage response = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, deadline.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(fixture.Estate.Estate.Id, (await fixture.Socket.HealthAsync(deadline.Token)).Estate);
        }
        finally
        {
            foreach (SslStream stream in held) stream.Dispose();
        }
    }

    [Fact]
    public async Task PublicDiscoveryBudgetLeavesTokenAndMcpPathsAvailable()
    {
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(time: new FixedPublicClock(), log: log.Enqueue);
        for (int index = 0; index < 24; ++index)
        {
            using HttpResponseMessage admitted = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
            Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        }

        using HttpResponseMessage limited = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), limited.Headers.RetryAfter?.Delta);
        AssertPublicLimitLog(log, "oauth-requests-peer", 24, 24);

        using var empty = new FormUrlEncodedContent([]);
        using HttpResponseMessage token = await fixture.Http.PostAsync("/oauth/token", empty, Stop);
        Assert.Equal(HttpStatusCode.BadRequest, token.StatusCode);
        using HttpResponseMessage mcp = await fixture.Http.GetAsync("/mcp", Stop);
        Assert.Equal(HttpStatusCode.Unauthorized, mcp.StatusCode);
    }

    private static async Task FillPublicSlotsAsync(IEnumerable<HttpClient> clients)
    {
        foreach (HttpClient[] batch in clients.Chunk(12))
        {
            await Task.WhenAll(batch.Select(async client =>
            {
                using HttpResponseMessage response = await client.GetAsync("/mcp", Stop);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.False(response.Headers.ConnectionClose is true);
            }));
        }
    }

    private static async Task AssertPublicCapacityAsync(PublicHarness fixture, ConcurrentQueue<string> log,
        HttpStatusCode refusal, string limit, int normal, int hard)
    {
        // Fill the reserve without sending requests, so none of the refusal connections can close before the hard-limit probe.
        var reserve = new List<SslStream>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            for (int i = normal; i < hard; i++) reserve.Add(await fixture.OpenTlsAsync(deadline.Token));
            using var prompt = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            prompt.CancelAfter(TimeSpan.FromSeconds(3));
            var issuer = new Uri(fixture.Issuer);
            await ObserveIdleCloseAsync(issuer.Port, prompt.Token);
            string message = PublicLimitLogMessage("hard-" + limit, PeerCount(hard), hard);
            while (!log.Contains(message)) await Task.Delay(TimeSpan.FromMilliseconds(10), prompt.Token);

            // The first connection above the normal cap can answer once it sends a request.
            await reserve[0].WriteAsync(Encoding.ASCII.GetBytes($"GET /mcp HTTP/1.1\r\nHost: {issuer.Authority}\r\n\r\n"), deadline.Token);
            using var reader = new StreamReader(reserve[0], leaveOpen: true);
            string raw = await reader.ReadToEndAsync(deadline.Token);
            Assert.StartsWith($"HTTP/1.1 {(int)refusal} ", raw, StringComparison.Ordinal);
            Assert.Contains("\r\nRetry-After: 5\r\n", raw, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\r\nConnection: close\r\n", raw, StringComparison.OrdinalIgnoreCase);
            AssertPublicLimitLog(log, limit, PeerCount(normal), normal);
        }
        finally
        {
            foreach (SslStream pending in reserve) pending.Dispose();
        }

        int PeerCount(int count) => refusal == HttpStatusCode.TooManyRequests ? count : (count - 1) % McpPublicConnections.PeerLimit + 1;
    }

    private static void AssertPublicLimitLog(IEnumerable<string> log, string limit, int peerCount, int total) =>
        Assert.Contains(PublicLimitLogMessage(limit, peerCount, total), log);

    private static string PublicLimitLogMessage(string limit, int peerCount, int total) =>
        $"public MCP limit {limit} refused: peer=ipv4, peer-count={peerCount}, total-count={total}";

    private static async Task AssertPublicResponseAfterCleanupAsync(PublicHarness fixture, HttpStatusCode expected, HttpStatusCode? before = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using HttpClient probe = fixture.NewPublicClient();
        while (true)
        {
            try
            {
                using HttpResponseMessage response = await probe.GetAsync("/mcp", deadline.Token);
                if (response.StatusCode == expected) return;
                Assert.Equal(before ?? expected, response.StatusCode);
            }
            catch (HttpRequestException)
            {
                // The transport can still be at its hard limit until the server observes a disconnect.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
        }
    }

    private static async Task<TimeSpan> ObserveIdleCloseAsync(int port, CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        using var connection = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await connection.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
            await AssertTransportClosedAsync(connection.GetStream(), cancellationToken);
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ConnectionReset)
        {
            // The listener can reset the socket before ConnectAsync completes.
        }
        return Stopwatch.GetElapsedTime(started);
    }

    private static async Task AssertTransportClosedAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            byte[] bytes = new byte[1];
            Assert.Equal(0, await stream.ReadAsync(bytes, cancellationToken));
        }
        catch (IOException exception) when (exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
            // A refusal can reset the transport instead of reporting EOF.
        }
    }

    private sealed class FixedPublicClock : TimeProvider
    {
        private readonly DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => now;
    }
}
