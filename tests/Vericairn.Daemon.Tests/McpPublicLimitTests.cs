// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed class McpPublicLimitTests
{
    [Fact]
    public void ConnectionsAreBoundedPerPeerAndInTotal()
    {
        var connections = new McpPublicConnections();
        for (int count = 0; count < 48; ++count)
            Admit(connections, Peer(0), McpPublicAdmission.Normal);

        McpPublicConnections.Connection peerReserve = Admit(connections, Peer(0), McpPublicAdmission.SoftPeer);
        Admit(connections, Peer(0), McpPublicAdmission.SoftPeer);
        Assert.Null(connections.Enter(Peer(0), out McpPublicAdmission admission, out McpPublicUsage usage));
        Assert.Equal(McpPublicAdmission.HardPeer, admission);
        Assert.Equal(new McpPublicUsage(2, 2), usage);

        // The two connections that can answer an overload are in addition to 128 serving slots.
        for (int peer = 1; peer <= 80; ++peer)
            Admit(connections, Peer(peer), McpPublicAdmission.Normal);
        for (int peer = 81; peer <= 86; ++peer)
            Admit(connections, Peer(peer), McpPublicAdmission.SoftTotal);
        Assert.Equal(McpPublicAdmission.SoftPeer, connections.StartRequest(peerReserve, out usage));
        Assert.Equal(new McpPublicUsage(48, 128), usage);
        Assert.Null(connections.Enter(Peer(87), out admission, out usage));
        Assert.Equal(McpPublicAdmission.HardTotal, admission);
        Assert.Equal(new McpPublicUsage(0, 8), usage);
        connections.Leave(peerReserve);
        Admit(connections, Peer(87), McpPublicAdmission.SoftTotal);
    }

    [Fact]
    public void ReserveConnectionsRecheckWhichServingCapacityIsAvailable()
    {
        var connections = new McpPublicConnections();
        McpPublicConnections.Connection serving = Admit(connections, Peer(0), McpPublicAdmission.Normal);
        for (int count = 1; count < 48; ++count)
            Admit(connections, Peer(0), McpPublicAdmission.Normal);
        for (int peer = 1; peer <= 80; ++peer)
            Admit(connections, Peer(peer), McpPublicAdmission.Normal);
        McpPublicConnections.Connection peerReserve = Admit(connections, Peer(0), McpPublicAdmission.SoftPeer);
        McpPublicConnections.Connection totalReserve = Admit(connections, Peer(81), McpPublicAdmission.SoftTotal);

        connections.Leave(serving);
        Assert.Equal(McpPublicAdmission.Normal, connections.StartRequest(totalReserve, out _));
        Assert.Equal(McpPublicAdmission.SoftTotal, connections.StartRequest(peerReserve, out McpPublicUsage usage));
        Assert.Equal(new McpPublicUsage(47, 128), usage);

        connections.Leave(totalReserve);
        Assert.Equal(McpPublicAdmission.Normal, connections.StartRequest(peerReserve, out _));
        Assert.Equal(McpPublicAdmission.Normal, connections.StartRequest(peerReserve, out _));
        Admit(connections, Peer(0), McpPublicAdmission.SoftPeer);
        Admit(connections, Peer(0), McpPublicAdmission.SoftPeer);
    }

    [Fact]
    public async Task HardConnectionRefusalsLogTheExhaustedReserveAndItsUsage()
    {
        using var estate = new TestEstate(3);
        var messages = new List<string>();
        await using var host = new DaemonHost(EstateService.Open(estate.Root), Path.Combine(estate.Root, "endpoint.json"),
            estate.Root, new DaemonOptions { Log = messages.Add }, certificates: null, identity: null);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConnectionDelegate hold = host.TrackPublic(_ => release.Task, direct: true);
        var connections = new List<Task>();
        try
        {
            for (int peer = 0; peer < 128; peer++)
                Assert.False(Connect(peer).IsCompleted);

            Assert.False(Connect(128).IsCompleted);
            Assert.False(Connect(128).IsCompleted);
            // This peer holds only reserve connections because other peers filled every serving slot.
            Assert.True(Connect(128).IsCompletedSuccessfully);

            for (int peer = 129; peer < 135; peer++)
                Assert.False(Connect(peer).IsCompleted);
            Assert.True(Connect(135).IsCompletedSuccessfully);

            Assert.Equal(
                [
                    "public MCP limit reserve-peer-connections refused: peer=ipv4, peer-count=2, total-count=2",
                    "public MCP limit reserve-total-connections refused: peer=ipv4, peer-count=0, total-count=8",
                ], messages);
        }
        finally
        {
            release.SetResult();
            await Task.WhenAll(connections);
        }

        Task Connect(int peer)
        {
            Task connection = hold(new DefaultConnectionContext($"connection-{connections.Count}")
            {
                RemoteEndPoint = new IPEndPoint(Peer(peer), 0),
            });
            connections.Add(connection);
            return connection;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8 * 1024)]
    public async Task ReserveCompletesTheRefusalBeforeItsBoundedDrain(int sent)
    {
        using var estate = new TestEstate(3);
        var clock = new ClientClock();
        await using var host = new DaemonHost(EstateService.Open(estate.Root), Path.Combine(estate.Root, "endpoint.json"),
            estate.Root, new DaemonOptions { Time = clock }, certificates: null, identity: null);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConnectionDelegate hold = host.TrackPublic(_ => release.Task, direct: true);
        Task[] serving = [.. Enumerable.Range(0, 48).Select(i => hold(new DefaultConnectionContext($"serving-{i}")))];

        var incoming = new Pipe();
        var outgoing = new Pipe();
        await using var listener = new PipeListener(new ScreenedTransport(incoming.Reader, outgoing.Writer));
        var options = new KestrelServerOptions();
        options.Listen(listener.EndPoint, endpoint =>
        {
            endpoint.Protocols = HttpProtocols.Http1;
            endpoint.Use(next => host.TrackPublic(async connection =>
            {
                try { await next(connection); }
                finally { await outgoing.Writer.CompleteAsync(); }
            }, direct: true));
        });
        using var server = new KestrelServer(Options.Create(options), listener, NullLoggerFactory.Instance);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var application = new PipeApplication(async context =>
        {
            await host.HandleRequestAsync(context, _ => throw new InvalidOperationException("A reserve request cannot dispatch."));
            returned.SetResult();
        });

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        await server.StartAsync(application, deadline.Token);
        try
        {
            string request = $"POST /mcp HTTP/1.1\r\nHost: fixture.example\r\nContent-Length: {McpEndpoint.BodyLimit + 1}\r\n\r\n";
            await incoming.Writer.WriteAsync(Encoding.ASCII.GetBytes(request + new string('x', sent)), deadline.Token);
            using var reader = new StreamReader(outgoing.Reader.AsStream(leaveOpen: true));
            Assert.StartsWith("HTTP/1.1 429 ", await reader.ReadLineAsync(deadline.Token), StringComparison.Ordinal);
            var headers = new List<string>();
            while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } header) headers.Add(header);
            Assert.Contains(headers, header => header.Equals("Retry-After: 5", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(headers, header => header.Equals("Connection: close", StringComparison.OrdinalIgnoreCase));
            Assert.False(returned.Task.IsCompleted);

            // The client may keep its write side open with most of the body still unsent.
            while (!returned.Task.IsCompleted)
            {
                clock.Elapse(TimeSpan.FromSeconds(1));
                await Task.WhenAny(returned.Task, Task.Delay(10, deadline.Token));
                deadline.Token.ThrowIfCancellationRequested();
            }
            Assert.Equal(string.Empty, await reader.ReadToEndAsync(deadline.Token));
        }
        finally
        {
            await incoming.Writer.CompleteAsync();
            await outgoing.Reader.CompleteAsync();
            release.TrySetResult();
            await Task.WhenAll(serving);
            await server.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicConnectionFinishesAtMost256Requests(bool throwOnLastRequest)
    {
        var connections = new McpPublicConnections();
        McpPublicConnections.Connection connection = Admit(connections, Peer(0), McpPublicAdmission.Normal);

        // Exercise real Kestrel response completion without binding a socket.
        var incoming = new Pipe();
        var outgoing = new Pipe();
        await using var listener = new PipeListener(new ScreenedTransport(incoming.Reader, outgoing.Writer));
        var options = new KestrelServerOptions();
        options.Listen(listener.EndPoint, endpoint =>
        {
            endpoint.Protocols = HttpProtocols.Http1;
            endpoint.Use(next => async transport =>
            {
                try { await next(transport); }
                finally { await outgoing.Writer.CompleteAsync(); }
            });
        });
        using var server = new KestrelServer(Options.Create(options), listener, NullLoggerFactory.Instance);
        int handled = 0;
        var application = new PipeApplication(context =>
        {
            connection.CountRequest(context);
            if (Interlocked.Increment(ref handled) == 256 && throwOnLastRequest)
                throw new InvalidOperationException("Fixture request failed before writing a response.");
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        await server.StartAsync(application, deadline.Token);
        using Stream client = outgoing.Reader.AsStream(leaveOpen: true);
        try
        {
            byte[] request = "GET / HTTP/1.1\r\nHost: fixture.example\r\n\r\n"u8.ToArray();
            for (int count = 1; count < 256; ++count)
            {
                await incoming.Writer.WriteAsync(request, deadline.Token);
                var response = await RawHttp.ReadDatedResponseAsync(client, deadline.Token);
                Assert.Equal(204, response.Status);
                Assert.False(response.Closed);
            }

            // Queue request 257 before receiving the last response. It must never reach the application.
            byte[] pipelined = [.. request, .. request];
            await incoming.Writer.WriteAsync(pipelined, deadline.Token);
            var last = await RawHttp.ReadDatedResponseAsync(client, deadline.Token);
            Assert.Equal(throwOnLastRequest ? 500 : 204, last.Status);
            if (!throwOnLastRequest) Assert.True(last.Closed);
            Assert.Equal(0, await client.ReadAsync(new byte[1], deadline.Token));
            Assert.Equal(256, Volatile.Read(ref handled));
        }
        finally
        {
            await incoming.Writer.CompleteAsync();
            await outgoing.Reader.CompleteAsync();
            await server.StopAsync(deadline.Token);
        }
    }

    [Fact]
    public void RefusalLogsExposeOnlyClassAndCountsAndAreRateLimitedByLimitAndClass()
    {
        var clock = new LimitClock();
        var messages = new List<string>();
        var log = new McpPublicLimitLog(clock, messages.Add);
        IPAddress v4 = Peer(0);
        IPAddress v6 = McpPublicPeer.Of(IPAddress.Parse("2001:db8:7:1::3"));
        log.Write("reserve-peer-connections", v4, 2, 4);
        log.Write("reserve-peer-connections", Peer(1), 2, 7);
        log.Write("loopback-test", McpPublicPeer.Of(IPAddress.IPv6Loopback));
        log.Write("loopback-test", McpPublicPeer.Of(null));
        log.Write("reserve-peer-connections", v6, 2, 8);
        log.Write("reserve-total-connections", v4, 1, 8);
        clock.Advance(TimeSpan.FromMinutes(1));
        log.Write("reserve-peer-connections", v4, 2, 3);

        Assert.Equal(
            [
                "public MCP limit reserve-peer-connections refused: peer=ipv4, peer-count=2, total-count=4",
                "public MCP limit loopback-test refused: peer=ipv6-/64",
                "public MCP limit loopback-test refused: peer=unknown",
                "public MCP limit reserve-peer-connections refused: peer=ipv6-/64, peer-count=2, total-count=8",
                "public MCP limit reserve-total-connections refused: peer=ipv4, peer-count=1, total-count=8",
                "public MCP limit reserve-peer-connections refused: peer=ipv4, peer-count=2, total-count=3",
            ], messages);
    }

    [Fact]
    public void MappedAndRotatingIpv6AddressesShareOnePeerBudget()
    {
        Assert.Equal(McpPublicPeer.Of(IPAddress.Parse("192.0.2.5")), McpPublicPeer.Of(IPAddress.Parse("::ffff:192.0.2.5")));
        Assert.Equal(McpPublicPeer.Of(IPAddress.Parse("2001:db8:7:1::1")), McpPublicPeer.Of(IPAddress.Parse("2001:db8:7:1:aaaa::2")));
        Assert.NotEqual(McpPublicPeer.Of(IPAddress.Parse("2001:db8:7:1::1")), McpPublicPeer.Of(IPAddress.Parse("2001:db8:7:2::1")));
    }

    [Fact]
    public void PendingRegistrationsAreBoundedPerPeerAndInTotalAndExpire()
    {
        using var scratch = new Scratch();
        var clock = new LimitClock();
        var registrations = new McpClientRegistry(scratch.Path, clock);
        for (int index = 0; index < 8; ++index)
            Assert.True(registrations.Add(Client(index), Peer(0)));
        Assert.False(registrations.Add(Client(8), Peer(0)));

        for (int index = 8; index < 128; ++index)
            Assert.True(registrations.Add(Client(index), Peer(index)));
        Assert.False(registrations.Add(Client(128), Peer(128)));

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Null(registrations.Find(Client(0).Id));
        Assert.True(registrations.Add(Client(128), Peer(0)));
    }

    [Fact]
    public void ApprovedRegistrationFreesItsSlotOnExpiryAcrossRestart()
    {
        using var scratch = new Scratch();
        var clock = new LimitClock();
        string path = Path.Combine(scratch.Path, "mcp-registrations.json");
        // The old metadata-only file is still accepted. Its dated entries also eventually leave room for new clients.
        var legacy = Enumerable.Range(0, 255).Select(Client).ToDictionary(c => c.Id, StringComparer.Ordinal);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(legacy, ProtocolJson.Options));
        File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime);

        var registrations = new McpClientRegistry(scratch.Path, clock);
        Assert.Equal(Client(1).Name, registrations.Find(Client(1).Id)?.Name);

        McpClientMetadata newClient = Client(255);
        Assert.True(registrations.Add(newClient, Peer(0)));
        Assert.False(registrations.Add(Client(256), Peer(1)));
        registrations.Use(newClient.Id, clock.GetUtcNow().AddDays(1));

        registrations = new McpClientRegistry(scratch.Path, clock);
        Assert.Equal(newClient.Name, registrations.Find(newClient.Id)?.Name);
        Assert.False(registrations.Add(Client(256), Peer(1)));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Null(registrations.Find(newClient.Id));
        Assert.True(registrations.Add(Client(256), Peer(1)));

        clock.Advance(TimeSpan.FromDays(89));
        Assert.Null(registrations.Find(Client(1).Id));
    }

    [Fact]
    public void PendingBrowserFlowsAreBoundedPerPeerAndInTotalAndExpire()
    {
        var clock = new LimitClock();
        var browser = new McpBrowserAuthorization(clock, "https://runtime.example");
        McpClientMetadata client = Client(1);
        var request = new McpAuthorizationRequest(client, client.Redirects[0], McpTokenStore.RandomValue(32), "read", null);
        string? Begin(int peer)
        {
            var http = new DefaultHttpContext();
            http.Connection.RemoteIpAddress = Peer(peer);
            return browser.Begin(http, request);
        }

        for (int index = 0; index < 8; ++index)
            Assert.NotNull(Begin(0));
        Assert.Null(Begin(0));

        for (int index = 8; index < 256; ++index)
            Assert.NotNull(Begin(index));
        Assert.Null(Begin(256));

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.NotNull(Begin(0));
    }

    [Fact]
    public void TheRequestBudgetIsBoundedPerPeerAndInTotalAndResets()
    {
        var clock = new LimitClock();
        var throttle = new McpPublicThrottle(clock, totalLimit: 5, peerLimit: 2);
        Assert.Null(throttle.Refusal(Peer(0), out _));
        Assert.Null(throttle.Refusal(Peer(0), out _));
        Assert.Equal("peer", throttle.Refusal(Peer(0), out McpPublicUsage usage));
        Assert.Equal(new McpPublicUsage(2, 2), usage);
        Assert.Null(throttle.Refusal(Peer(1), out _));
        Assert.Null(throttle.Refusal(Peer(1), out _));
        Assert.Null(throttle.Refusal(Peer(2), out _));
        Assert.Equal("total", throttle.Refusal(Peer(3), out usage));
        Assert.Equal(new McpPublicUsage(0, 5), usage);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(throttle.Refusal(Peer(0), out _));
        Assert.Null(throttle.Refusal(Peer(3), out _));
    }

    private static IPAddress Peer(int peer) => new([192, 0, (byte)(peer / 256), (byte)(peer % 256)]);

    private static McpPublicConnections.Connection Admit(McpPublicConnections connections, IPAddress peer, McpPublicAdmission expected)
    {
        McpPublicConnections.Connection? connection = connections.Enter(peer, out McpPublicAdmission admission, out _);
        Assert.Equal(expected, admission);
        return Assert.IsType<McpPublicConnections.Connection>(connection);
    }

    private static McpClientMetadata Client(int index) => new("fixture-" + index, "Fixture " + index, ["https://client.example/callback"], "web");

    private sealed class PipeApplication(RequestDelegate handle) : IHttpApplication<HttpContext>
    {
        public HttpContext CreateContext(IFeatureCollection features) => new DefaultHttpContext(features);
        public Task ProcessRequestAsync(HttpContext context) => handle(context);
        public void DisposeContext(HttpContext context, Exception? exception) { }
    }

    private sealed class PipeListener(IDuplexPipe transport) : IConnectionListenerFactory, IConnectionListener
    {
        private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int accepted;

        public EndPoint EndPoint { get; } = new DnsEndPoint("fixture.example", 80);

        public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken cancellationToken = default) => new(this);

        public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref accepted, 1) == 0)
                return new DefaultConnectionContext("public-limit-test") { Transport = transport };

            await stopped.Task.WaitAsync(cancellationToken);
            return null;
        }

        public ValueTask UnbindAsync(CancellationToken cancellationToken = default)
        {
            stopped.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => UnbindAsync();
    }

    private sealed class LimitClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch.AddYears(50);

        public override DateTimeOffset GetUtcNow() => now;

        public override long GetTimestamp() => now.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        internal void Advance(TimeSpan by) => now += by;
    }

    private sealed class Scratch : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vc-mcp-limit-test-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
