// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Vericairn.Protocol;
using Vericairn.Relay;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task GatewayNameStartsLeaveAnotherSourceReachableAndReset()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        for (int call = 1; call <= 8; call++)
        {
            await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(1, call));
        }

        byte[] hello = TlsRecord(22, GatewayClientHello(name));
        for (int call = 9; call <= 32; call++)
        {
            await RefuseGatewayAsync(relay, hello, stop, GatewaySource(1, call));
        }

        await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(2));
        clock.Advance(TimeSpan.FromSeconds(10));
        await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(1));
    }

    [Fact]
    public async Task GatewayClientHelloStartsHaveAPerSourceWindowBeforeANameIsKnown()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        for (int call = 1; call <= 64; call++)
        {
            await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(null)), stop, GatewaySource(1, call));
        }

        await GatewayClosesBeforeReadingAsync(relay, GatewaySource(1, 65), stop);
        (Stream client, Task forwarding) = relay.ConnectGateway(GatewaySource(2));
        using (client)
        {
            Assert.False(forwarding.IsCompleted);
        }
        await forwarding.WaitAsync(stop);

        clock.Advance(TimeSpan.FromSeconds(10));
        (client, forwarding) = relay.ConnectGateway(GatewaySource(1));
        using (client)
        {
            Assert.False(forwarding.IsCompleted);
        }
        await forwarding.WaitAsync(stop);
    }

    [Fact]
    public async Task GatewayPendingClientHellosLeaveACapacityShareForAnotherSource()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var held = new List<Stream>();
        try
        {
            for (int call = 1; call <= 8; call++)
            {
                (Stream client, Task forwarding) = relay.ConnectGateway(GatewaySource(1, call));
                held.Add(client);
                Assert.False(forwarding.IsCompleted);
            }

            await GatewayClosesBeforeReadingAsync(relay, GatewaySource(1, 9), stop);
            (Stream other, Task otherForwarding) = relay.ConnectGateway(GatewaySource(2));
            using (other)
            {
                Assert.False(otherForwarding.IsCompleted);
            }
            await otherForwarding.WaitAsync(stop);
        }
        finally
        {
            foreach (Stream stream in held) stream.Dispose();
        }
    }

    [Fact]
    public async Task GatewayHeldStreamsOnANameLeaveACapacityShareForAnotherSource()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var held = new List<IDisposable>();
        try
        {
            for (int call = 1; call <= 4; call++)
            {
                await HoldGatewayAsync(relay, control, owner, address, name, GatewaySource(1, call), held, stop);
            }

            await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(name)), stop, GatewaySource(1, 5));
            await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(2));
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    [Fact]
    public async Task GatewayEightNamesOfOneOwnerLeaveACapacityShareForAnotherOwner()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var held = new List<IDisposable>();
        string ownerPeer = RelayServer.PeerOf(GatewaySource(1));
        try
        {
            for (int index = 0; index < 8; index++)
            {
                ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                held.Add(key);
                string address = AddressOf(key);
                string name = GatewayName(key);
                WebSocket control = await relay.RegisterAsync(address, key, ownerPeer, name);
                held.Add(control);
                for (int connection = 0; connection < 8; connection++)
                {
                    await HoldGatewayAsync(relay, control, key, address, name, GatewaySource(2 + index * 8 + connection), held, stop);
                }
            }

            using ECDsa sameOwner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string sameName = GatewayName(sameOwner);
            using WebSocket sameControl = await relay.RegisterAsync(AddressOf(sameOwner), sameOwner,
                RelayServer.PeerOf(GatewaySource(1, 2)), sameName);
            await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(sameName)), stop, GatewaySource(66));

            using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string otherName = GatewayName(other);
            string otherAddress = AddressOf(other);
            using WebSocket otherControl = await relay.RegisterAsync(otherAddress, other,
                RelayServer.PeerOf(GatewaySource(67)), otherName);
            await OpenGatewayAsync(relay, otherControl, other, otherAddress, otherName, stop, GatewaySource(66));
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    private static async Task HoldGatewayAsync(InProcessRelay relay, WebSocket control, ECDsa owner, string address, string name,
        IPAddress source, List<IDisposable> held, CancellationToken stop)
    {
        (Stream client, _) = relay.ConnectGateway(source);
        held.Add(client);
        byte[] hello = TlsRecord(22, GatewayClientHello(name));
        await client.WriteAsync(hello, stop);
        RelayMessage open = await GatewayRequestAsync(control, name, stop);
        Assert.Equal(source.ToString(), open.SourceAddress);
        var upstream = new RelayStream(await GatewayAcceptAsync(relay, address, name, open.Nonce!, owner, stop));
        held.Add(upstream);
        byte[] received = new byte[hello.Length];
        await upstream.ReadExactlyAsync(received, stop);
        Assert.Equal(hello, received);
    }

    private static async Task GatewayClosesBeforeReadingAsync(InProcessRelay relay, IPAddress source, CancellationToken stop)
    {
        (Stream client, Task forwarding) = relay.ConnectGateway(source);
        using (client)
        {
            await forwarding.WaitAsync(TimeSpan.FromSeconds(2), stop);
            Assert.Equal(0, await client.ReadAsync(new byte[1], stop));
        }
    }

    private static IPAddress GatewaySource(int subnet, int host = 1) => IPAddress.Parse($"2001:db8:0:{subnet:x}::{host:x}");
}
