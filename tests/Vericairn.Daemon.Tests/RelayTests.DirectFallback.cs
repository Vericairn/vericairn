// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task AStoredLocalAddressWithAnotherRuntimeFallsBackToRelay()
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness paired = await StartRelayRuntimeAsync(relay);
        await using LocalNetworkHarness unrelated = await LocalNetworkHarness.StartAsync(systemClock: true);
        await AssertDirectFallbackAsync(paired, unrelated.Address, relay);
    }

    [Fact]
    public async Task AStoredLocalAddressWithPlainHttpFallsBackToRelay()
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness paired = await StartRelayRuntimeAsync(relay);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var until = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        Task responder = AnswerPlainHttpAsync(listener, until.Token);
        try
        {
            await AssertDirectFallbackAsync(paired, $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", relay);
        }
        finally
        {
            await until.CancelAsync();
            await responder;
        }
    }

    private static async Task AssertDirectFallbackAsync(LocalNetworkHarness paired, string otherAddress, InProcessRelay relay)
    {
        RuntimeConnection phone = paired.Pair(paired.Estate.BuilderId) with { Address = otherAddress };
        var connections = new RuntimeConnections(paired.DeviceHome, paired.DeviceKeys)
        {
            ConnectRelay = (_, _) => Task.FromResult(relay.Connect()),
        };
        ConnectionStatus asynchronous = await connections.ProbeAsync(phone, cancellationToken: TestStop);
        ConnectionStatus synchronous = connections.Probe(phone);
        Assert.Equal(ConnectionStates.Current, asynchronous.State);
        Assert.Equal(ConnectionPaths.Relayed, asynchronous.Path);
        Assert.Equal(asynchronous.State, synchronous.State);
        Assert.Equal(asynchronous.Path, synchronous.Path);
    }

    private static async Task AnswerPlainHttpAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                using TcpClient peer = await listener.AcceptTcpClientAsync(cancellationToken);
                await using NetworkStream stream = peer.GetStream();
                if (await stream.ReadAsync(new byte[1], cancellationToken) > 0)
                {
                    await stream.WriteAsync("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), cancellationToken);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
