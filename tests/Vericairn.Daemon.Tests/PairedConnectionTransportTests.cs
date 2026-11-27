// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Sockets;
using System.Security.Cryptography;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed class PairedConnectionTransportTests
{
    [Fact]
    public async Task DirectWinsAndRelayFollowsOnlyAConnectivityFailure()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        RuntimeConnection connection = Paired(now);
        var transport = new PairedConnectionTransport(connection, TimeProvider.System, TimeSpan.FromSeconds(5));
        var paths = new List<string>();
        bool unplugged = false;
        ValueTask<Stream> Dial(RelayRoute? route, CancellationToken _)
        {
            paths.Add(route is null ? ConnectionPaths.Direct : ConnectionPaths.Relayed);
            return unplugged && route is null
                ? ValueTask.FromException<Stream>(new SocketException((int)SocketError.NetworkUnreachable))
                : ValueTask.FromResult(Stream.Null);
        }

        await using Stream direct = await transport.ConnectAsync(Dial, TestContext.Current.CancellationToken);
        Assert.Equal([ConnectionPaths.Direct], paths);
        Assert.Equal(ConnectionPaths.Direct, transport.Path);

        unplugged = true;
        paths.Clear();
        await using Stream relay = await transport.ConnectAsync(Dial, TestContext.Current.CancellationToken);
        Assert.Equal([ConnectionPaths.Direct, ConnectionPaths.Relayed], paths);
        Assert.Equal(ConnectionPaths.Relayed, transport.Path);

        await Assert.ThrowsAsync<RuntimeConnectionException>(async () => await transport.ConnectAsync((route, _) =>
        {
            Assert.Null(route);
            throw new RuntimeConnectionException(ConnectionStates.Denied, "The runtime denied this device.");
        }, TestContext.Current.CancellationToken));
        Assert.Equal(ConnectionPaths.Direct, transport.Path);
    }

    [Fact]
    public async Task RenewalIsDueBeforeExpiryAndAcceptsOnlyAValidRouteForThePairedDevice()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new ManualTime(now);
        RuntimeConnection connection = Paired(now);
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5));
        Assert.False(transport.NeedsTicket);

        clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(15));
        Assert.True(transport.NeedsTicket);
        RelayRoute first = connection.Relay!;
        Assert.False(transport.Accept(first with { Ticket = first.Ticket with { Device = Ulid.NewUlid().Value } }));
        Assert.Equal(first, transport.Route);
        using ECDsa replacement = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var renewed = new RelayRoute("https://second-relay.invalid",
            RelayProtocol.Issue(replacement, RelayProtocol.RandomId(), connection.Device, clock.GetUtcNow().ToUnixTimeSeconds(), 1));
        Assert.True(transport.Accept(renewed));
        Assert.False(transport.NeedsTicket);

        clock.Advance(TimeSpan.FromHours(24));
        Assert.False(transport.Accept(renewed));
        await Assert.ThrowsAsync<IOException>(async () => await transport.ConnectAsync((route, _) =>
        {
            Assert.Null(route);
            throw new SocketException((int)SocketError.NetworkUnreachable);
        }, TestContext.Current.CancellationToken));
    }

    private static RuntimeConnection Paired(DateTimeOffset now)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string device = Ulid.NewUlid().Value;
        return new RuntimeConnection(device, "runtime.invalid:7443", "estate", null, "pin", device, "key", "principal", null, ["local-network", "relay"], "")
        {
            Relay = new RelayRoute("https://relay.invalid", RelayProtocol.Issue(key, RelayProtocol.RandomId(), device, now.ToUnixTimeSeconds(), 1)),
        };
    }
}
