// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Microsoft.Extensions.Hosting;
using Vericairn.Protocol;

namespace Vericairn.Relay;

internal sealed partial class RelayServer
{
    private const int GatewayConnectionLimit = 256;
    private const int GatewayWindowLimit = 1024;
    private readonly Dictionary<string, Registration> gatewayNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConnectionRate gatewayRate = new(GatewayWindowLimit);
    private int gatewayConnections;

    internal async Task ForwardGatewayAsync(Stream client, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (gatewayDomain is null || gatewayConnections >= GatewayConnectionLimit || !gatewayRate.TryStart(Now()))
            {
                return;
            }

            gatewayConnections++;
        }

        try
        {
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            setup.CancelAfter(SetupTimeout);
            if (await ClientHello.ReadAsync(client, setup.Token).ConfigureAwait(false) is not { } hello)
            {
                return;
            }

            GatewayRegistration gateway;
            GatewayStream stream;
            string nonce;
            lock (gate)
            {
                if (!gatewayNames.TryGetValue(hello.ServerName, out Registration? registration)
                    || registration.Gateway is not { } candidate || candidate.Streams.Count >= AddressLimit
                    || !candidate.Rate.TryStart(Now()))
                {
                    return;
                }

                gateway = candidate;
                nonce = RelayProtocol.RandomId();
                stream = new GatewayStream();
                gateway.Streams.Add(nonce, stream);
                if (!registration.Requests.Writer.TryWrite(new("gateway-stream", Nonce: nonce, ServerName: gateway.Name)))
                {
                    gateway.Streams.Remove(nonce);
                    stream.Dispose();
                    return;
                }
            }

            using (stream)
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(stream.Stop.Token, cancellationToken))
            using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(setup.Token, stop.Token))
            {
                try
                {
                    WebSocket accepted = await stream.Accepted.Task.WaitAsync(waiting.Token).ConfigureAwait(false);
                    using var owner = new RelayStream(accepted);
                    await owner.WriteAsync(hello.Prefix, waiting.Token).ConfigureAwait(false);

                    // The controller has authenticated the owner. The public connection still consists of untouched TLS bytes.
                    stop.CancelAfter(TimeSpan.FromMinutes(30));
                    await CopyGatewayAsync(client, owner, stop).ConfigureAwait(false);
                }
                finally
                {
                    lock (gate)
                    {
                        gateway.Streams.Remove(nonce);
                    }

                    stream.Ended.TrySetResult();
                }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or WebSocketException or OperationCanceledException)
        {
            // A dropped, malformed or timed-out connection affects only its own stream.
        }
        finally
        {
            lock (gate)
            {
                gatewayConnections--;
            }
        }
    }

    private async Task AcceptGatewayAsync(WebSocket socket, RelayMessage message, CancellationToken cancellationToken)
    {
        if (message.Address is not string address || !RelayProtocol.IsId(address)
            || message.Nonce is not string nonce || !RelayProtocol.IsId(nonce))
        {
            return;
        }

        GatewayStream? stream;
        lock (gate)
        {
            if (!registrations.TryGetValue(address, out Registration? registration) || registration.Gateway is not { } gateway
                || !gateway.Streams.TryGetValue(nonce, out stream)
                || !RelayProtocol.VerifyGatewayStream(registration.Key, gateway.Name, nonce, message.Signature)
                || !stream.Accepted.TrySetResult(socket))
            {
                return;
            }
        }

        await stream.Ended.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyGatewayAsync(Stream client, Stream owner, CancellationTokenSource stop)
    {
        Task toOwner = client.CopyToAsync(owner, 16 * 1024, stop.Token);
        Task toClient = owner.CopyToAsync(client, 16 * 1024, stop.Token);
        await Task.WhenAny(toOwner, toClient).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(toOwner, toClient).ConfigureAwait(false);
    }

    private sealed class ConnectionRate(int limit)
    {
        private long window = -1;
        private int starts;

        internal bool TryStart(long now)
        {
            long current = now / WindowSeconds;
            if (window != current)
            {
                window = current;
                starts = 0;
            }

            if (starts >= limit)
            {
                return false;
            }

            starts++;
            return true;
        }
    }

    private sealed class GatewayRegistration(string name)
    {
        internal string Name { get; } = name;
        internal ConnectionRate Rate { get; } = new(AddressLimit);
        internal Dictionary<string, GatewayStream> Streams { get; } = new(StringComparer.Ordinal);
    }

    private sealed class GatewayStream : IDisposable
    {
        internal CancellationTokenSource Stop { get; } = new();
        internal TaskCompletionSource<WebSocket> Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => Stop.Dispose();
    }
}

/// <summary>The public port is a TCP listener. Only the separate relay control endpoint uses HTTPS at the gateway.</summary>
internal sealed class GatewayListener(IPEndPoint endpoint, RelayServer relay) : BackgroundService
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        listener.Start();
        return base.StartAsync(cancellationToken);
    }

    private readonly TcpListener listener = new(endpoint);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var active = new HashSet<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                active.RemoveWhere(task => task.IsCompleted);
                active.Add(ServeAsync(client, stop.Token));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        finally
        {
            listener.Stop();
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(active).ConfigureAwait(false);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            await relay.ForwardGatewayAsync(client.GetStream(), cancellationToken).ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        listener.Stop();
    }
}
