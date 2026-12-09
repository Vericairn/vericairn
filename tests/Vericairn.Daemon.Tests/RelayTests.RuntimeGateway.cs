// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("unassigned.gateway.invalid")]
    public async Task RuntimeRefusesRegistrationWithoutItsAssignedGatewayName(string? serverName)
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        using var relay = new RuntimeRelayWire();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runtime = new RuntimeRelay(RelayStateDirectory(estate), new Uri("https://relay.invalid"), service, TimeProvider.System, message =>
        {
            if (message == "relay registration current") finished.TrySetResult(true);
            if (message.StartsWith("relay registration ended", StringComparison.Ordinal)) finished.TrySetResult(false);
        }, relay.ConnectAsync, GatewayDomain);
        Task running = runtime.RunAsync(stop);
        try
        {
            using WebSocket control = await relay.NextAsync(stop);
            Assert.Equal(runtime.GatewayName, (await ProveRegistrationAsync(control, stop)).ServerName);
            await RelayProtocol.SendAsync(control, new("registered", ServerName: serverName), stop);
            Assert.False(await finished.Task.WaitAsync(stop));
        }
        finally
        {
            await deadline.CancelAsync();
            await running;
        }
    }

    [Fact]
    public async Task RuntimeLogsDroppedGatewayStreamsAtMostOncePerMinute()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        using var relay = new RuntimeRelayWire();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var warnings = new ConcurrentQueue<string>();
        using var runtime = new RuntimeRelay(RelayStateDirectory(estate), new Uri("https://relay.invalid"), service, clock, message =>
        {
            if (message.Contains("public MCP gateway stream", StringComparison.Ordinal)) warnings.Enqueue(message);
        }, relay.ConnectAsync, GatewayDomain);
        runtime.EnableGatewayMcp();
        await using RelayListener listener = runtime.GatewayListener!;
        Task running = runtime.RunAsync(stop);
        try
        {
            using WebSocket control = await relay.NextAsync(stop);
            string name = Assert.IsType<string>((await ProveRegistrationAsync(control, stop)).ServerName);
            await RelayProtocol.SendAsync(control, new("registered", ServerName: name), stop);

            await CheckDroppedStreamAsync(null);
            Assert.Contains("no valid source address", Assert.Single(warnings), StringComparison.Ordinal);

            clock.Advance(TimeSpan.FromSeconds(59));
            await CheckDroppedStreamAsync("not an IP address");
            Assert.Single(warnings);

            clock.Advance(TimeSpan.FromSeconds(1));
            await CheckDroppedStreamAsync(null);
            Assert.Equal(2, warnings.Count);

            async Task CheckDroppedStreamAsync(string? address)
            {
                await RelayProtocol.SendAsync(control, new RelayMessage("gateway-stream", Nonce: RelayProtocol.RandomId(), ServerName: name)
                {
                    SourceAddress = address,
                }, stop);

                // Accept the following valid stream to ensure the runtime has handled the bad address.
                string nonce = RelayProtocol.RandomId();
                await RelayProtocol.SendAsync(control, new RelayMessage("gateway-stream", Nonce: nonce, ServerName: name)
                {
                    SourceAddress = "192.0.2.1",
                }, stop);
                using WebSocket stream = await relay.NextAsync(stop);
                RelayMessage accepted = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(stream, stop));
                Assert.Equal("gateway-accept", accepted.Kind);
                Assert.Equal(nonce, accepted.Nonce);
                await using ConnectionContext connection = Assert.IsAssignableFrom<ConnectionContext>(await listener.AcceptAsync(stop));
            }
        }
        finally
        {
            await deadline.CancelAsync();
            await running;
        }
    }

    [Theory]
    [InlineData("192.0.2.1", "::ffff:192.0.2.1", "192.0.2.2", "ipv4")]
    [InlineData("2001:db8:1:1::1", "2001:db8:1:1::2", "2001:db8:1:2::1", "ipv6-/64")]
    public void AcmeForwardingsRefuseOneSourceAndLeaveSlotsForAnother(string source, string samePeer, string otherPeer, string peerClass)
    {
        var messages = new List<string>();
        var forwards = new RuntimeRelay.GatewayForwardings(acme: true, new McpPublicLimitLog(TimeProvider.System, messages.Add));
        var pending = new List<TaskCompletionSource>();

        for (int index = 0; index < 3; index++) Open(source);
        Open(samePeer);
        Assert.Equal(3, pending.Count);
        Assert.Equal($"public MCP limit gateway-acme-peer-streams refused: peer={peerClass}, peer-count=3, total-count=3",
            Assert.Single(messages));

        Open(otherPeer);
        Assert.Equal(4, pending.Count);

        pending[0].SetResult();
        Open(samePeer);
        Assert.Equal(5, pending.Count);

        for (int index = 10; index < 18; index++) Open($"192.0.2.{index}");
        Open("192.0.2.18");
        Assert.Equal(13, pending.Count);
        Assert.Equal("public MCP limit gateway-acme-streams refused: peer=ipv4, total-count=12", messages[1]);

        void Open(string address) => forwards.Open(IPAddress.Parse(address), () =>
        {
            var forward = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Add(forward);
            return forward.Task;
        });
    }

    [Theory]
    [InlineData(false, 144, "gateway-streams")]
    [InlineData(true, 12, "gateway-acme-streams")]
    public async Task PublicRelayStreamsLeavePairedCapacityAvailable(bool acme, int capacity, string limitName)
    {
        if (acme) TestPrerequisites.RequireLoopback();
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        WriteOutcome created = service.DeviceCreate(new DeviceCreateRequest(estate.OperatorId, "Fixture paired device", "file", ["relay"]));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        WriteOutcome admitted = service.DeviceAdmit(new AdmitRequest(device, estate.OperatorId, "Fixture admission."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);

        using var relay = new RuntimeRelayWire();
        using TcpListener? responder = acme ? new TcpListener(IPAddress.Loopback, 0) : null;
        responder?.Start();
        int? port = (responder?.LocalEndpoint as IPEndPoint)?.Port;
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new ConcurrentQueue<string>();
        using var runtime = new RuntimeRelay(RelayStateDirectory(estate), new Uri("https://relay.invalid"), service, TimeProvider.System,
            message =>
            {
                log.Enqueue(message);
                if (message == "relay registration current") registered.TrySetResult();
            }, relay.ConnectAsync, GatewayDomain, port);
        if (!acme) runtime.EnableGatewayMcp();
        await using RelayListener? gatewayListener = runtime.GatewayListener;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var heldSockets = new List<IDisposable>();
        var heldConnections = new List<ConnectionContext>();
        Task running = runtime.RunAsync(stop);
        try
        {
            using WebSocket control = await relay.NextAsync(stop);
            RelayMessage registration = await ProveRegistrationAsync(control, stop);
            string name = Assert.IsType<string>(registration.ServerName);
            await RelayProtocol.SendAsync(control, new("registered", ServerName: name), stop);
            await registered.Task.WaitAsync(stop);
            RelayTicket ticket = Assert.IsType<RelayRoute>(runtime.Issue(device)).Ticket;

            // The runtime starts public streams only after the registered relay supplies a valid peer.
            await RelayProtocol.SendAsync(control, new("gateway-stream", Nonce: RelayProtocol.RandomId(), ServerName: name), stop);
            await RelayProtocol.SendAsync(control, new RelayMessage("gateway-stream", Nonce: RelayProtocol.RandomId(), ServerName: name)
            {
                SourceAddress = "not an IP address",
            }, stop);

            // Fill the public allowance with ordinary streams and leave each stream open.
            for (int index = 1; index <= capacity; index++)
            {
                if (acme && index == 4)
                {
                    await RelayProtocol.SendAsync(control, new RelayMessage("gateway-stream", Nonce: RelayProtocol.RandomId(), ServerName: name)
                    {
                        SourceAddress = "::ffff:192.0.2.1",
                    }, stop);
                }

                string nonce = RelayProtocol.RandomId();
                string source = acme && index <= 3 ? "192.0.2.1" : $"192.0.2.{index}";
                await RelayProtocol.SendAsync(control, new RelayMessage("gateway-stream", Nonce: nonce, ServerName: name)
                {
                    SourceAddress = source,
                }, stop);
                WebSocket stream = await relay.NextAsync(stop);
                heldSockets.Add(stream);
                RelayMessage accepted = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(stream, stop));
                Assert.Equal("gateway-accept", accepted.Kind);
                Assert.Equal(nonce, accepted.Nonce);
                if (responder is not null)
                {
                    heldSockets.Add(await responder.AcceptTcpClientAsync(stop));
                }
            }

            if (acme)
            {
                Assert.Contains("public MCP limit gateway-acme-peer-streams refused: peer=ipv4, peer-count=3, total-count=3", log);
            }

            // With a shared pool these paired streams would compete with the full public pool.
            for (int index = 0; index < 5; index++)
            {
                if (index == 4)
                {
                    // A full public budget must decline this request without consuming a paired slot.
                    await RelayProtocol.SendAsync(control, new RelayMessage("gateway-stream", Nonce: RelayProtocol.RandomId(), ServerName: name)
                    {
                        SourceAddress = "192.0.2.99",
                    }, stop);
                }

                string nonce = RelayProtocol.RandomId();
                await RelayProtocol.SendAsync(control, new RelayMessage("stream", Nonce: nonce, Ticket: ticket)
                {
                    SourceAddress = "192.0.2.100",
                }, stop);
                WebSocket stream = await relay.NextAsync(stop);
                heldSockets.Add(stream);
                RelayMessage accepted = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(stream, stop));
                Assert.Equal("accept", accepted.Kind);
                Assert.Equal(nonce, accepted.Nonce);
                ConnectionContext connection = Assert.IsAssignableFrom<ConnectionContext>(await runtime.Listener.AcceptAsync(stop));
                heldConnections.Add(connection);
                Assert.Equal(device, connection.Items[RelayListener.TicketDevice]);
                Assert.Null(connection.RemoteEndPoint);
            }

            Assert.Contains($"public MCP limit {limitName} refused: peer=ipv4, total-count={capacity}", log);

            if (gatewayListener is not null)
            {
                // Drain only after all streams have been opened and paired joins have worked. The queued streams must all survive.
                var sources = new HashSet<IPAddress>(Enumerable.Range(1, capacity).Select(index => IPAddress.Parse($"192.0.2.{index}")));
                for (int index = 0; index < capacity; index++)
                {
                    ConnectionContext connection = Assert.IsAssignableFrom<ConnectionContext>(await gatewayListener.AcceptAsync(stop));
                    heldConnections.Add(connection);
                    Assert.True(sources.Remove(Assert.IsType<IPEndPoint>(connection.RemoteEndPoint).Address));
                    Assert.False(connection.Items.ContainsKey(RelayListener.TicketDevice));
                }
            }
        }
        finally
        {
            await deadline.CancelAsync();
            await running;
            foreach (ConnectionContext connection in heldConnections) await connection.DisposeAsync();
            foreach (IDisposable socket in heldSockets) socket.Dispose();
        }
    }

    private static string RelayStateDirectory(TestEstate estate)
    {
        string directory = Path.Combine(estate.Root, "local", "relay");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<RelayMessage> ProveRegistrationAsync(WebSocket control, CancellationToken stop)
    {
        RelayMessage registration = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(control, stop));
        Assert.Equal("register", registration.Kind);
        string nonce = RelayProtocol.RandomId();
        await RelayProtocol.SendAsync(control, new("challenge", Nonce: nonce), stop);
        RelayMessage proof = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(control, stop));
        Assert.Equal("prove", proof.Kind);
        Assert.True(RelayProtocol.VerifyProof(registration.Address!, nonce, registration.PublicKey!, proof.Signature!));
        Assert.Equal("ready", (await RelayProtocol.ReceiveAsync(control, stop))?.Kind);
        return registration;
    }

    private sealed class RuntimeRelayWire : IDisposable
    {
        private readonly Channel<WebSocket> incoming = Channel.CreateUnbounded<WebSocket>();

        internal Task<WebSocket> ConnectAsync(Uri _, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var toRuntime = new Pipe();
            var toRelay = new Pipe();
            var runtime = new Wire(toRuntime.Reader.AsStream(), toRelay.Writer.AsStream());
            var relay = new Wire(toRelay.Reader.AsStream(), toRuntime.Writer.AsStream());
            Assert.True(incoming.Writer.TryWrite(WebSocket.CreateFromStream(relay, true, null, Timeout.InfiniteTimeSpan)));
            return Task.FromResult(WebSocket.CreateFromStream(runtime, false, null, Timeout.InfiniteTimeSpan));
        }

        internal ValueTask<WebSocket> NextAsync(CancellationToken stop) => incoming.Reader.ReadAsync(stop);

        public void Dispose()
        {
            incoming.Writer.TryComplete();
            while (incoming.Reader.TryRead(out WebSocket? socket)) socket.Dispose();
        }
    }
}
