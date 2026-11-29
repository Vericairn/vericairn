// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed partial class NetworkMcpTokenTests
{
    [Fact]
    public async Task FullPublicListenerAndDeviceStreamsLeaveTheLocalSocketAvailable()
    {
        int publicConnections = 0;
        // Model three distinct peers over loopback while exercising the normal per-peer and total caps.
        await using PublicHarness fixture = await PublicHarness.StartAsync(connectionPeer: _ =>
        {
            int connection = Interlocked.Increment(ref publicConnections) - 1;
            return new IPAddress([192, 0, 2, (byte)(1 + connection / McpPublicConnections.PeerLimit)]);
        });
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

            // The public limit and the stream limit together leave four of the old shared slots.
            // Keep four ordinary signed API connections open as well, one per device.
            HttpClient[] api = signers.Select(signer => Keep(VericairnClient.SignedHttp(fixture.Host.Endpoint, signer))).ToArray();
            foreach (HttpClient client in api)
            {
                using HttpResponseMessage health = await client.GetAsync("/v1/health", Stop);
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            }

            for (int i = 0; i < McpPublicConnections.TotalLimit; ++i)
            {
                HttpClient client = Keep(fixture.NewPublicClient());
                using HttpResponseMessage anonymous = await client.GetAsync("/mcp", Stop);
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
                Assert.False(anonymous.Headers.ConnectionClose is true);
            }

            Assert.Equal(McpPublicConnections.TotalLimit, Volatile.Read(ref publicConnections));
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
    public async Task PublicConnectionLimitClosesExcessAndIncompleteHandshakes()
    {
        await using PublicHarness fixture = await PublicHarness.StartAsync();
        int port = new Uri(fixture.Issuer).Port;
        var idle = new List<TcpClient>();
        try
        {
            // No client sends a TLS ClientHello. They still count before authentication.
            for (int index = 0; index < 4; ++index)
                idle.Add(await ConnectIdleAsync(port));

            TcpClient? excess = null;
            try
            {
                excess = await ConnectIdleAsync(port);
            }
            catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ConnectionReset)
            {
                // The listener can reset the excess socket before ConnectAsync completes.
            }

            using (excess)
            {
                if (excess is not null)
                    await ClosedAsync(excess, TimeSpan.FromSeconds(3));
            }

            await Task.WhenAll(idle.Select(connection => ClosedAsync(connection, TimeSpan.FromSeconds(7))));

            using HttpResponseMessage recovered = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        }
        finally
        {
            foreach (TcpClient connection in idle) connection.Dispose();
        }
    }

    [Fact]
    public async Task PublicDiscoveryBudgetLeavesTokenAndMcpPathsAvailable()
    {
        await using PublicHarness fixture = await PublicHarness.StartAsync(time: new FixedPublicClock());
        for (int index = 0; index < 24; ++index)
        {
            using HttpResponseMessage admitted = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
            Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        }

        using HttpResponseMessage limited = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), limited.Headers.RetryAfter?.Delta);

        using var empty = new FormUrlEncodedContent([]);
        using HttpResponseMessage token = await fixture.Http.PostAsync("/oauth/token", empty, Stop);
        Assert.Equal(HttpStatusCode.BadRequest, token.StatusCode);
        using HttpResponseMessage mcp = await fixture.Http.GetAsync("/mcp", Stop);
        Assert.Equal(HttpStatusCode.Unauthorized, mcp.StatusCode);
    }

    private static async Task<TcpClient> ConnectIdleAsync(int port)
    {
        var connection = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await connection.ConnectAsync(IPAddress.Loopback, port, Stop);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static async Task ClosedAsync(TcpClient connection, TimeSpan within)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        deadline.CancelAfter(within);
        try
        {
            byte[] bytes = new byte[1];
            Assert.Equal(0, await connection.GetStream().ReadAsync(bytes, deadline.Token));
        }
        catch (IOException exception) when (exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
            // Refusing excess connections may reset the transport instead of reporting EOF.
        }
    }

    private sealed class FixedPublicClock : TimeProvider
    {
        private readonly DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => now;
    }
}
