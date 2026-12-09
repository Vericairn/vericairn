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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedAddressSupportsBrowserAuthorizationWithConcurrentTokenClientsAndStreams(bool relayed)
    {
        await using var relay = relayed ? new RelayTests.InProcessRelay(TimeProvider.System, gatewayDomain: RelayTests.GatewayDomain) : null;
        await using PublicHarness fixture = await PublicHarness.StartAsync(relay);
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

            // The browser starts its own authorization while six MCP clients hold their HTTP/1.1 GET streams
            // open and make requests on separate connections from that same address.
            using HttpClient browser = fixture.NewPublicClient();
            Task<TokenPair> authorization = AuthorizeAsync(fixture, app, "read", browser: browser);
            var calls = Task.WhenAll(clients.Select(wire => wire.PostAsync(McpWire.Request("tools/list"))));
            await Task.WhenAll(authorization, calls);
            Assert.All(await calls, call => Assert.Equal(HttpStatusCode.OK, call.Status));
            Assert.Equal(clients.Count, fixture.Host.EventStreams.Total);
        }
        finally
        {
            foreach (HttpResponseMessage stream in streams) stream.Dispose();
            foreach (McpWire client in clients) client.Dispose();
        }
    }

    [Fact]
    public void CrossAddressPublicConnectionScheduleFillsTheTotalReserve()
    {
        var connections = new McpPublicConnections();
        for (int index = 0; index < McpPublicConnections.HardTotalLimit; ++index)
        {
            Assert.NotNull(connections.Enter(TotalTestPeer(index), out McpPublicAdmission admission, out _));
            Assert.Equal(index < McpPublicConnections.TotalLimit ? McpPublicAdmission.Normal : McpPublicAdmission.SoftTotal, admission);
        }

        Assert.Null(connections.Enter(TotalTestPeer(McpPublicConnections.HardTotalLimit), out McpPublicAdmission refusal, out McpPublicUsage usage));
        Assert.Equal(McpPublicAdmission.HardTotal, refusal);
        Assert.Equal(new McpPublicUsage(1, 8), usage);
    }

    [Fact]
    public async Task FullPublicListenerAndDeviceStreamsLeaveTheLocalSocketAvailable()
    {
        var log = new ConcurrentQueue<string>();
        int publicConnections = 0;
        await using PublicHarness fixture = await PublicHarness.StartAsync(
            connectionPeer: _ => TotalTestPeer(Interlocked.Increment(ref publicConnections) - 1), log: log.Enqueue);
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

            const int normal = McpPublicConnections.TotalLimit;
            const int hard = McpPublicConnections.HardTotalLimit;
            HttpClient[] publicClients = [.. Enumerable.Range(0, normal).Select(_ => Keep(fixture.NewPublicClient()))];
            await FillPublicSlotsAsync(publicClients);

            Assert.Equal(normal, Volatile.Read(ref publicConnections));
            await AssertPublicCapacityAsync(fixture, log, HttpStatusCode.ServiceUnavailable, "total-connections", normal, hard,
                softPeerCount: CountTotalTestPeers(normal), reservePeerCount: 1, whileFull: async () =>
                {
                    Assert.Equal(EventRoutes.StreamsPerRuntime, fixture.Host.EventStreams.Total);
                    using HttpResponseMessage refused = await api[0].GetAsync("/v1/events", Stop);
                    Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
                    using var owner = new VericairnClient(fixture.Host.Endpoint);
                    Assert.Equal(fixture.Estate.Estate.Id, (await owner.HealthAsync(Stop)).Estate);
                });
            publicClients[0].Dispose();
            await AssertPublicResponseAfterCleanupAsync(fixture, HttpStatusCode.Unauthorized, HttpStatusCode.ServiceUnavailable);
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
        HttpClient[] held = [.. Enumerable.Range(0, 48).Select(_ => fixture.NewPublicClient())];
        try
        {
            await FillPublicSlotsAsync(held);
            await AssertPublicCapacityAsync(fixture, log, HttpStatusCode.TooManyRequests, "peer-connections",
                normal: 48, hard: 50, softPeerCount: 48, reservePeerCount: 2);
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
        // Long enough that filling every slot finishes before any held connection idles out, even on a slow runner.
        TimeSpan idle = TimeSpan.FromSeconds(30);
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

        HttpClient[] held = [.. Enumerable.Range(0, 46).Select(_ => fixture.NewPublicClient())];
        var probes = new List<HttpClient>();
        try
        {
            using SslStream inactive = await fixture.OpenTlsAsync(Stop);
            var issuer = new Uri(fixture.Issuer);
            await inactive.WriteAsync(Encoding.ASCII.GetBytes($"GET /mcp HTTP/1.1\r\nHost: {issuer.Authority}\r\n\r\n"), Stop);
            Assert.Equal((int)HttpStatusCode.Unauthorized, (await RawHttp.ReadResponseAsync(inactive, Stop)).Status);
            await FillPublicSlotsAsync(held);
            // How many connections this test's own clients hold differs by platform; probe until the address reaches its serving limit.
            HttpStatusCode last = HttpStatusCode.Unauthorized;
            for (int i = 0; i < 4 && last != HttpStatusCode.TooManyRequests; i++)
            {
                HttpClient probe = fixture.NewPublicClient();
                probes.Add(probe);
                using HttpResponseMessage reply = await probe.GetAsync("/mcp", Stop);
                Assert.True(reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests, reply.StatusCode.ToString());
                last = reply.StatusCode;
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, last);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            deadline.CancelAfter(idle + TimeSpan.FromSeconds(15));
            await AssertTransportClosedAsync(inactive, deadline.Token);
            await AssertPublicResponseAfterCleanupAsync(fixture, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests);
            Assert.Equal(1, fixture.Host.EventStreams.Total);
            Assert.Equal(": keep-alive", await McpWire.ReadUntilAsync(events, line => line.Length > 0));
        }
        finally
        {
            foreach (HttpClient client in held) client.Dispose();
            foreach (HttpClient client in probes) client.Dispose();
        }
    }

    [Fact]
    public async Task PublicConnectionClosesAfterItsLastRequestEvenWhenTheRequestsAreBodyless()
    {
        await using PublicHarness fixture = await PublicHarness.StartAsync(time: new FixedPublicClock());
        using SslStream connection = await fixture.OpenTlsAsync(Stop);
        var issuer = new Uri(fixture.Issuer);
        byte[] request = Encoding.ASCII.GetBytes($"GET /mcp HTTP/1.1\r\nHost: {issuer.Authority}\r\n\r\n");
        for (int count = 1; count <= 256; ++count)
        {
            await connection.WriteAsync(request, Stop);
            var response = await RawHttp.ReadDatedResponseAsync(connection, Stop);
            // The per-minute budget refuses later requests, which still count against the connection's lifetime.
            Assert.Equal(count <= 180 ? 401 : 429, response.Status);
            Assert.Equal(count == 256, response.Closed);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await AssertTransportClosedAsync(connection, deadline.Token);
    }

    [Fact]
    public async Task PublicSlowHandshakeClosesWithinHandshakeTimeout()
    {
        await using PublicHarness fixture = await PublicHarness.StartAsync();
        HttpClient[] held = [.. Enumerable.Range(0, 48).Select(_ => fixture.NewPublicClient())];
        try
        {
            await FillPublicSlotsAsync(held);
            int port = new Uri(fixture.Issuer).Port;
            TimeSpan closeWindow = TimeSpan.FromSeconds(9);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            deadline.CancelAfter(closeWindow);

            // Every remaining slot is held by a client that sends no ClientHello. These sockets close at the TLS deadline.
            TimeSpan[] elapsed = await Task.WhenAll(ObserveIdleCloseAsync(port, deadline.Token), ObserveIdleCloseAsync(port, deadline.Token));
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
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(gateway, log: log.Enqueue);
        var held = new List<SslStream>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            for (int i = 0; i < 47; i++)
                held.Add(await fixture.OpenTlsAsync(deadline.Token));

            using HttpResponseMessage response = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, deadline.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using HttpClient excess = fixture.NewPublicClient();
            using HttpResponseMessage limited = await excess.GetAsync(McpOAuth.ResourceMetadata, deadline.Token);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(5), limited.Headers.RetryAfter?.Delta);
            AssertPublicLimitLog(log, "peer-connections", 48, 48);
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
        HttpStatusCode refusal, string limit, int normal, int hard, int softPeerCount, int reservePeerCount, Func<Task>? whileFull = null)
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
            string message = PublicLimitLogMessage("reserve-" + limit, reservePeerCount, hard - normal);
            while (!log.Contains(message)) await Task.Delay(TimeSpan.FromMilliseconds(10), prompt.Token);
            if (whileFull is not null) await whileFull();

            // Admission precedes path routing and application body validation on a reserve connection.
            if (refusal == HttpStatusCode.TooManyRequests)
            {
                string post = $"POST /mcp HTTP/1.1\r\nHost: {issuer.Authority}\r\nContent-Length: {McpEndpoint.BodyLimit + 1}\r\n\r\n";
                await AssertRefusalAsync(reserve[0], post);
                await AssertRefusalAsync(reserve[1], post + new string('x', 8 * 1024));
            }
            else
            {
                await AssertRefusalAsync(reserve[0], $"GET /unknown HTTP/1.1\r\nHost: {issuer.Authority}\r\n\r\n");
            }
            AssertPublicLimitLog(log, limit, softPeerCount, normal);
        }
        finally
        {
            foreach (SslStream pending in reserve) pending.Dispose();
        }

        async Task AssertRefusalAsync(SslStream tls, string request)
        {
            await tls.WriteAsync(Encoding.ASCII.GetBytes(request), deadline.Token);
            using var reader = new StreamReader(tls, leaveOpen: true);
            string raw = await reader.ReadToEndAsync(deadline.Token);
            Assert.StartsWith($"HTTP/1.1 {(int)refusal} ", raw, StringComparison.Ordinal);
            Assert.Contains("\r\nRetry-After: 5\r\n", raw, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\r\nConnection: close\r\n", raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IPAddress TotalTestPeer(int connection)
    {
        const int normal = McpPublicConnections.TotalLimit;
        const int reserve = McpPublicConnections.HardTotalLimit - normal;
        // Fill serving peers in groups of 48. The last serving peer and seven additional peers each hold one reserve.
        // The hard-limit probe returns to the first reserve peer, which still has room in its own reserve.
        int peer = connection < normal ? connection / McpPublicConnections.PeerLimit
            : (normal - 1) / McpPublicConnections.PeerLimit + (connection - normal) % reserve;
        return new IPAddress([192, 0, 2, (byte)(1 + peer)]);
    }

    private static int CountTotalTestPeers(int attempt)
    {
        IPAddress peer = TotalTestPeer(attempt);
        return Enumerable.Range(0, attempt).Count(index => peer.Equals(TotalTestPeer(index)));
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
