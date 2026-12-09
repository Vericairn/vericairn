// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Relay;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task GatewayNameStartsLeaveAnotherSourceReachableAndReset()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        for (int call = 1; call <= 100; call++)
        {
            await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(1, call));
        }

        byte[] hello = TlsRecord(22, GatewayClientHello(name));
        for (int call = 101; call <= 102; call++)
        {
            await RefuseGatewayAsync(relay, hello, stop, GatewaySource(1, call));
        }

        Assert.Equal("Public MCP gateway limit gateway-name-starts-source refused: peer=ipv6-/64, count=100, capacity=100",
            Assert.Single(log.Warnings));
        await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(2));
        clock.Advance(TimeSpan.FromSeconds(10));
        await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(1));
    }

    [Fact]
    public async Task GatewayClientHelloStartsHaveAPerSourceWindowBeforeANameIsKnown()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        for (int call = 1; call <= 128; call++)
        {
            await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(null)), stop, GatewaySource(1, call));
        }

        await GatewayClosesBeforeReadingAsync(relay, GatewaySource(1, 129), stop);
        Assert.Equal("Public MCP gateway limit gateway-starts-source refused: peer=ipv6-/64, count=128, capacity=128",
            Assert.Single(log.Warnings));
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
    public async Task GatewayClientHelloStartsReportTotalCapacityAndReset()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using var hello = new MemoryStream(TlsRecord(22, GatewayClientHello(null)), writable: false);
        for (int attempt = 0; attempt < 1024; attempt++)
        {
            hello.Position = 0;
            await relay.Server.ForwardGatewayAsync(hello, GatewaySource(1 + attempt / 64), TestStop);
            Assert.Equal(hello.Length, hello.Position);
        }

        await GatewayClosesBeforeReadingAsync(relay, GatewaySource(17), TestStop);
        Assert.Equal("Public MCP gateway limit gateway-starts-total refused: peer=ipv6-/64, count=1024, capacity=1024",
            Assert.Single(log.Warnings));

        clock.Advance(TimeSpan.FromSeconds(10));
        hello.Position = 0;
        await relay.Server.ForwardGatewayAsync(hello, GatewaySource(17), TestStop);
        Assert.Equal(hello.Length, hello.Position);
    }

    [Theory]
    [InlineData("192.0.2.40", "::ffff:192.0.2.40", "192.0.2.41", "ipv4")]
    [InlineData("2001:db8:0:1::1", "2001:db8:0:1::2", "2001:db8:0:2::1", "ipv6-/64")]
    public async Task GatewayPendingClientHellosLeaveACapacityShareForAnotherSource(
        string firstAddress, string samePeerAddress, string anotherPeerAddress, string peerClass)
    {
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        IPAddress first = IPAddress.Parse(firstAddress);
        IPAddress samePeer = IPAddress.Parse(samePeerAddress);
        IPAddress anotherPeer = IPAddress.Parse(anotherPeerAddress);
        byte[] hello = TlsRecord(22, GatewayClientHello(name));
        var held = new List<(Stream Client, Task Forwarding)>();
        try
        {
            for (int call = 0; call < 8; call++)
            {
                (Stream client, Task forwarding) = relay.ConnectGateway(call % 2 == 0 ? first : samePeer);
                held.Add((client, forwarding));
                await client.WriteAsync(hello.AsMemory(0, hello.Length - 1), stop);
                Assert.False(forwarding.IsCompleted);
            }

            await GatewayClosesBeforeReadingAsync(relay, samePeer, stop);
            Assert.Equal($"Public MCP gateway limit gateway-client-hello-source refused: peer={peerClass}, count=8, capacity=8",
                Assert.Single(log.Warnings));
            await OpenGatewayAsync(relay, control, owner, address, name, stop, anotherPeer);

            (Stream released, Task closed) = held[0];
            released.Dispose();
            held.RemoveAt(0);
            await closed.WaitAsync(stop);
            await OpenGatewayAsync(relay, control, owner, address, name, stop, samePeer);
        }
        finally
        {
            foreach (var connection in held) connection.Client.Dispose();
        }
    }

    [Fact]
    public async Task GatewayHeldStreamsOnANameLeaveACapacityShareForAnotherSource()
    {
        await using var relay = new InProcessRelay(new ManualTime(DateTimeOffset.UtcNow), gatewayDomain: GatewayDomain);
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
            for (int call = 1; call <= 50; call++)
            {
                await HoldGatewayAsync(relay, control, owner, address, name, GatewaySource(1, call), held, stop);
            }

            await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(name)), stop, GatewaySource(1, 51));
            await OpenGatewayAsync(relay, control, owner, address, name, stop, GatewaySource(2));
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    [Fact]
    public async Task GatewaySourceCapAcrossNamesLeavesAnotherSourceServed()
    {
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(new ManualTime(DateTimeOffset.UtcNow), gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa firstOwner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa secondOwner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string firstAddress = AddressOf(firstOwner);
        string secondAddress = AddressOf(secondOwner);
        string firstName = GatewayName(firstOwner);
        string secondName = GatewayName(secondOwner);
        using WebSocket first = await relay.RegisterAsync(firstAddress, firstOwner, serverName: firstName);
        using WebSocket second = await relay.RegisterAsync(secondAddress, secondOwner, serverName: secondName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        IPAddress source = GatewaySource(1);
        var held = new List<IDisposable>();
        try
        {
            for (int connection = 0; connection < 32; connection++)
            {
                await HoldGatewayAsync(relay, first, firstOwner, firstAddress, firstName, source, held, stop);
                await HoldGatewayAsync(relay, second, secondOwner, secondAddress, secondName, source, held, stop);
            }

            await GatewayClosesBeforeReadingAsync(relay, source, stop);
            Assert.Equal("Public MCP gateway limit gateway-streams-source refused: peer=ipv6-/64, count=64, capacity=64",
                Assert.Single(log.Warnings));
            await OpenGatewayAsync(relay, second, secondOwner, secondAddress, secondName, stop, GatewaySource(2));
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    [Fact]
    public async Task GatewayIpv4AndMappedIpv4ShareOneSourceLimit()
    {
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(new ManualTime(DateTimeOffset.UtcNow), gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        IPAddress ipv4 = IPAddress.Parse("192.0.2.40");
        IPAddress mapped = ipv4.MapToIPv6();
        var held = new List<IDisposable>();
        try
        {
            for (int connection = 0; connection < 25; connection++)
            {
                await HoldGatewayAsync(relay, control, owner, address, name, ipv4, held, stop);
                await HoldGatewayAsync(relay, control, owner, address, name, mapped, held, stop);
            }

            byte[] hello = TlsRecord(22, GatewayClientHello(name));
            await RefuseGatewayAsync(relay, hello, stop, ipv4);
            await RefuseGatewayAsync(relay, hello, stop, mapped);
            Assert.Equal("Public MCP gateway limit gateway-streams-name-source refused: peer=ipv4, count=50, capacity=50",
                Assert.Single(log.Warnings));
            await OpenGatewayAsync(relay, control, owner, address, name, stop, IPAddress.Parse("192.0.2.41"));
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    [Fact]
    public async Task GatewayNameCanForwardTheFullRuntimeTlsAllowance()
    {
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(new ManualTime(DateTimeOffset.UtcNow), gatewayDomain: GatewayDomain, gatewayLogger: log);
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
            for (int index = 0; index < 136; index++)
            {
                await HoldGatewayAsync(relay, control, owner, address, name, GatewaySource(1 + index / 50), held, stop);
            }

            byte[] hello = TlsRecord(22, GatewayClientHello(name));
            await RefuseGatewayAsync(relay, hello, stop, GatewaySource(4));
            Assert.Equal("Public MCP gateway limit gateway-streams-name refused: peer=ipv6-/64, count=136, capacity=136",
                Assert.Single(log.Warnings));
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    [Fact]
    public async Task ProvenGatewayAcceptReleasesItsGeneralSocketSlot()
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
            // The registration and these idle sockets leave one of the peer's 256 general slots available.
            for (int socket = 0; socket < 254; socket++)
            {
                held.Add(relay.Connect());
            }

            await HoldGatewayAsync(relay, control, owner, address, name, GatewaySource(1), held, stop);

            using ECDsa second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.True(await relay.TryRegisterAsync(AddressOf(second), second),
                "The proven gateway accept should leave room for another registration from the same peer.");
        }
        finally
        {
            foreach (IDisposable item in held) item.Dispose();
        }
    }

    [Fact]
    public async Task FullGatewayRequestQueueLeavesRoomForAPairedJoin()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        using var abandonFirst = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name, waitBeforeRequests: resume.Task);

        RelayTicket ticket = RelayProtocol.Issue(owner, address, Ulid.NewUlid().Value, clock.GetUtcNow().ToUnixTimeSeconds(), 1);
        using var joinFrame = new MemoryStream();
        using WebSocket phone = WebSocket.CreateFromStream(joinFrame, false, null, Timeout.InfiniteTimeSpan);
        await RelayProtocol.SendAsync(phone, new("join", Ticket: ticket), stop);
        joinFrame.Position = 0;
        using WebSocket paired = WebSocket.CreateFromStream(joinFrame, true, null, Timeout.InfiniteTimeSpan);

        byte[] hello = TlsRecord(22, GatewayClientHello(name));
        var pending = new List<(MemoryStream Client, Task Forwarding)>();
        Task joining = Task.CompletedTask;
        try
        {
            // Preload each input so the relay processes it before the control channel can drain.
            for (int source = 1; source <= 136; source++)
            {
                var client = new MemoryStream(hello, writable: false);
                Task forwarding = relay.Server.ForwardGatewayAsync(client, GatewaySource(source), source == 1 ? abandonFirst.Token : stop);
                pending.Add((client, forwarding));
                Assert.False(forwarding.IsCompleted);
            }

            // A closed source frees a live stream slot while its request still waits on the control channel.
            await abandonFirst.CancelAsync();
            await pending[0].Forwarding.WaitAsync(stop);
            await RefuseGatewayAsync(relay, hello, stop, GatewaySource(137));
            Assert.Equal("Public MCP gateway limit gateway-request-queue refused: peer=ipv6-/64, count=136, capacity=136",
                Assert.Single(log.Warnings));

            joining = relay.Server.HandleAsync(paired, "paired", stop);
            Assert.False(joining.IsCompleted, "The paired join should queue even when the gateway queue is full.");
            resume.SetResult();

            for (int queued = 0; queued < pending.Count; queued++)
            {
                await GatewayRequestAsync(control, name, stop);
            }

            RelayMessage request = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(control, stop));
            Assert.Equal("stream", request.Kind);
            Assert.Equal(ticket, request.Ticket);
        }
        finally
        {
            await deadline.CancelAsync();
            resume.TrySetResult();
            foreach ((MemoryStream client, Task forwarding) in pending)
            {
                using (client) await forwarding;
            }
            await joining;
        }
    }

    [Fact]
    public async Task GatewayEightNamesOfOneOwnerLeaveACapacityShareForAnotherOwner()
    {
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(new ManualTime(DateTimeOffset.UtcNow), gatewayDomain: GatewayDomain, gatewayLogger: log);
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
                for (int connection = 0; connection < 18; connection++)
                {
                    await HoldGatewayAsync(relay, control, key, address, name, GatewaySource(2 + index * 18 + connection), held, stop);
                }
            }

            using ECDsa sameOwner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string sameName = GatewayName(sameOwner);
            using WebSocket sameControl = await relay.RegisterAsync(AddressOf(sameOwner), sameOwner,
                RelayServer.PeerOf(GatewaySource(1, 2)), sameName);
            await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(sameName)), stop, GatewaySource(146));
            Assert.Equal("Public MCP gateway limit gateway-streams-owner refused: peer=ipv6-/64, count=144, capacity=144",
                Assert.Single(log.Warnings));

            using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string otherName = GatewayName(other);
            string otherAddress = AddressOf(other);
            using WebSocket otherControl = await relay.RegisterAsync(otherAddress, other,
                RelayServer.PeerOf(GatewaySource(147)), otherName);
            await OpenGatewayAsync(relay, otherControl, other, otherAddress, otherName, stop, GatewaySource(146));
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

    private sealed class GatewayRefusalLogger : ILogger
    {
        internal ConcurrentQueue<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Warnings.Enqueue(formatter(state, exception));
    }
}
