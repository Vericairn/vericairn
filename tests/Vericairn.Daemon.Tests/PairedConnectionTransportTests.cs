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
    public async Task ALocalPeerThatCannotProveThePinnedIdentityFallsThroughToTheRelay()
    {
        RuntimeConnection connection = Paired(DateTimeOffset.UtcNow);
        var transport = new PairedConnectionTransport(connection, TimeProvider.System, TimeSpan.FromSeconds(5));
        await using Stream relay = await transport.ConnectAsync((route, _) =>
        {
            if (route is null) throw new RuntimeConnectionException(ConnectionStates.Unavailable, "The peer did not prove the paired identity.");
            return ValueTask.FromResult(Stream.Null);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(ConnectionPaths.Relayed, transport.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectProfileRefusalFallsThroughOnlyWithAUsableRelayTicket(bool classified)
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        RuntimeConnection connection = Paired(clock.GetUtcNow()) with { Profiles = ["relay"] };
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5));
        var refusal = new RuntimeConnectionException(ConnectionStates.Denied, "The device is refused on the local network.")
        {
            LocalNetworkProfileRefused = true,
        };
        Exception failure = classified ? new ClientRefusedException(refusal.Message, refusal) : refusal;
        var routes = new List<RelayRoute?>();

        await using Stream relayed = await transport.ConnectAsync(Dial, TestContext.Current.CancellationToken);
        Assert.Equal([null, connection.Relay], routes);
        Assert.Equal(ConnectionPaths.Relayed, transport.Path);

        routes.Clear();
        clock.Advance(TimeSpan.FromHours(24));
        Exception? expired = await Record.ExceptionAsync(async () => await transport.ConnectAsync(Dial, TestContext.Current.CancellationToken));
        Assert.Same(failure, expired);
        Assert.Equal([null], routes);
        Assert.Equal(ConnectionPaths.Direct, transport.Path);

        ValueTask<Stream> Dial(RelayRoute? route, CancellationToken _)
        {
            routes.Add(route);
            return route is null ? ValueTask.FromException<Stream>(failure) : ValueTask.FromResult(Stream.Null);
        }
    }

    [Fact]
    public async Task ADirectProofRateLimitUsesTheRelayOnlyWhenItsTicketIsUsable()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        RuntimeConnection connection = Paired(clock.GetUtcNow());
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5));
        var limited = new RuntimeConnectionException(ConnectionStates.Unavailable, "The peer answered the identity proof request with a rate limit.")
        {
            ProofRateLimited = true,
        };
        CancellationToken stop = TestContext.Current.CancellationToken;

        await using Stream relayed = await transport.ConnectAsync(Dial, stop);
        Assert.Equal(ConnectionPaths.Relayed, transport.Path);

        clock.Advance(TimeSpan.FromHours(24));
        RuntimeConnectionException expired = await Assert.ThrowsAsync<RuntimeConnectionException>(async () => await transport.ConnectAsync(Dial, stop));
        Assert.Same(limited, expired);
        Assert.Equal(ConnectionPaths.Direct, transport.Path);

        ValueTask<Stream> Dial(RelayRoute? route, CancellationToken _) =>
            route is null ? ValueTask.FromException<Stream>(limited) : ValueTask.FromResult(Stream.Null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedRelayFallbackKeepsTheDirectClockDiagnostic(bool expired)
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        RuntimeConnection connection = Paired(clock.GetUtcNow());
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5));
        var diagnostic = new RuntimeConnectionException(ConnectionStates.Unavailable, "The phone's clock may be wrong.")
        {
            ClockDiagnostic = true,
        };
        if (expired) clock.Advance(TimeSpan.FromHours(24));
        var routes = new List<RelayRoute?>();

        RuntimeConnectionException unavailable = await Assert.ThrowsAsync<RuntimeConnectionException>(async () =>
            await transport.ConnectAsync(Dial, TestContext.Current.CancellationToken));

        Assert.Same(diagnostic, unavailable);
        Assert.Equal(expired ? [null] : new[] { null, connection.Relay }, routes);
        Assert.Equal(ConnectionPaths.Direct, transport.Path);

        ValueTask<Stream> Dial(RelayRoute? route, CancellationToken _)
        {
            routes.Add(route);
            return ValueTask.FromException<Stream>(route is null ? diagnostic
                : new RuntimeConnectionException(ConnectionStates.Unavailable, LocalNetworkTransport.RelayedUnavailable));
        }
    }

    [Fact]
    public async Task RenewalIsDueBeforeExpiryAndAcceptsOnlyAValidRouteForThePairedDevice()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new ManualTime(now);
        RuntimeConnection connection = Paired(now);
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5));
        Assert.False(transport.NeedsTicket);

        clock.Advance(TimeSpan.FromHours(10));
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

    [Fact]
    public async Task DailyAwayChecksKeepRenewingTheRelayTicket()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        RuntimeConnection connection = Paired(clock.GetUtcNow());
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5));
        using ECDsa issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        RelayRoute first = connection.Relay!;
        int renewals = 0;

        ValueTask<Stream> Dial(RelayRoute? route, CancellationToken _)
        {
            if (route is null) throw new SocketException((int)SocketError.NetworkUnreachable);
            Assert.True(route.Ticket.Expires > clock.GetUtcNow().ToUnixTimeSeconds());
            return ValueTask.FromResult(Stream.Null);
        }

        clock.Advance(TimeSpan.FromHours(10));
        for (int day = 0; day < 4; day++)
        {
            await using Stream relayed = await transport.ConnectAsync(Dial, TestContext.Current.CancellationToken);
            Assert.Equal(ConnectionPaths.Relayed, transport.Path);
            if (transport.NeedsTicket)
            {
                RelayTicket ticket = RelayProtocol.Issue(issuer, first.Ticket.Address, connection.Device,
                    clock.GetUtcNow().ToUnixTimeSeconds(), first.Ticket.Counter + ++renewals);
                Assert.True(transport.Accept(first with { Ticket = ticket }));
            }

            // A ticket is valid for 24 hours, so keep each daily interval strictly within that window.
            clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(30));
        }

        Assert.Equal(4, renewals);
    }

    [Fact]
    public async Task HeldTransportReadsTheNewTicketBeforeItRejoins()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        RuntimeConnection connection = Paired(clock.GetUtcNow());
        RelayRoute? kept = connection.Relay;
        var transport = new PairedConnectionTransport(connection, clock, TimeSpan.FromSeconds(5), () => kept);
        RelayRoute first = connection.Relay!;
        using ECDsa issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        clock.Advance(TimeSpan.FromHours(10));
        kept = first with { Ticket = RelayProtocol.Issue(issuer, first.Ticket.Address, connection.Device,
            clock.GetUtcNow().ToUnixTimeSeconds(), first.Ticket.Counter + 1) };
        clock.Advance(TimeSpan.FromHours(14));

        await using Stream relayed = await transport.ConnectAsync((route, _) =>
        {
            if (route is null) throw new SocketException((int)SocketError.NetworkUnreachable);
            Assert.Equal(kept, route);
            return ValueTask.FromResult(Stream.Null);
        }, TestContext.Current.CancellationToken);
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
