// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Threading.Channels;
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
