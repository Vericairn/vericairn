// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vericairn.Protocol;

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
        Assert.Equal(new McpPublicUsage(50, 50), usage);

        // The two connections that can answer an overload are in addition to 128 serving slots.
        for (int peer = 1; peer <= 80; ++peer)
            Admit(connections, Peer(peer), McpPublicAdmission.Normal);
        for (int peer = 81; peer <= 86; ++peer)
            Admit(connections, Peer(peer), McpPublicAdmission.SoftTotal);
        Assert.Equal(McpPublicAdmission.SoftPeer, connections.StartRequest(peerReserve, out usage));
        Assert.Equal(new McpPublicUsage(48, 128), usage);
        Assert.Null(connections.Enter(Peer(87), out admission, out usage));
        Assert.Equal(McpPublicAdmission.HardTotal, admission);
        Assert.Equal(new McpPublicUsage(0, 136), usage);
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
    public void PublicConnectionFinishesAtMost256Requests()
    {
        var connections = new McpPublicConnections();
        McpPublicConnections.Connection connection = Admit(connections, Peer(0), McpPublicAdmission.Normal);
        for (int request = 1; request < 256; ++request)
            Assert.False(connection.CloseAfterRequest());
        Assert.True(connection.CloseAfterRequest());
        connections.Leave(connection);
        Assert.False(Admit(connections, Peer(0), McpPublicAdmission.Normal).CloseAfterRequest());
    }

    [Fact]
    public void RefusalLogsExposeOnlyClassAndCountsAndAreRateLimitedByLimitAndClass()
    {
        var clock = new LimitClock();
        var messages = new List<string>();
        var log = new McpPublicLimitLog(clock, messages.Add);
        IPAddress v4 = Peer(0);
        IPAddress v6 = McpPublicPeer.Of(IPAddress.Parse("2001:db8:7:1::3"));
        log.Write("hard-peer-connections", v4, 50, 52);
        log.Write("hard-peer-connections", Peer(1), 50, 55);
        log.Write("loopback-test", McpPublicPeer.Of(IPAddress.IPv6Loopback));
        log.Write("loopback-test", McpPublicPeer.Of(null));
        log.Write("hard-peer-connections", v6, 50, 58);
        log.Write("hard-total-connections", v4, 49, 136);
        clock.Advance(TimeSpan.FromMinutes(1));
        log.Write("hard-peer-connections", v4, 50, 51);

        Assert.Equal(
            [
                "public MCP limit hard-peer-connections refused: peer=ipv4, peer-count=50, total-count=52",
                "public MCP limit loopback-test refused: peer=ipv6-/64",
                "public MCP limit loopback-test refused: peer=unknown",
                "public MCP limit hard-peer-connections refused: peer=ipv6-/64, peer-count=50, total-count=58",
                "public MCP limit hard-total-connections refused: peer=ipv4, peer-count=49, total-count=136",
                "public MCP limit hard-peer-connections refused: peer=ipv4, peer-count=50, total-count=51",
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
