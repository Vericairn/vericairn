// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

namespace Vericairn.Relay;

/// <summary>The public port is a TCP listener. Only the separate relay control endpoint uses HTTPS at the gateway.</summary>
internal sealed class GatewayListener(IPEndPoint endpoint, RelayServer relay) : BackgroundService
{
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(100);
    private readonly TcpListener listener = new(endpoint);

    internal IPEndPoint BoundEndpoint => (IPEndPoint)listener.LocalEndpoint;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        listener.Start();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var active = new HashSet<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client = await AcceptWithRetryAsync(listener.AcceptTcpClientAsync, stop.Token).ConfigureAwait(false);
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

    internal static async ValueTask<TcpClient> AcceptWithRetryAsync(Func<CancellationToken, ValueTask<TcpClient>> accept,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await accept(cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // A transient failure in the accept queue or exhausted descriptors must not stop the relay host.
                await Task.Delay(AcceptRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                if (client.Client.RemoteEndPoint is IPEndPoint source)
                {
                    await relay.ForwardGatewayAsync(client.GetStream(), source.Address, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (SocketException)
            {
                // The accepted socket may have closed before its endpoint or stream could be read.
            }
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        listener.Stop();
    }
}
