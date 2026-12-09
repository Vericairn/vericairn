// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Vericairn.Relay;

/// <summary>The public port is a TCP listener. Only the separate relay control endpoint uses HTTPS at the gateway.</summary>
internal sealed partial class GatewayListener(TcpListener listener, RelayServer relay, ILogger<GatewayListener> logger) : BackgroundService
{
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(100);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var active = new HashSet<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client = await AcceptWithRetryAsync(listener.AcceptTcpClientAsync, logger, stop.Token).ConfigureAwait(false);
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
        ILogger logger, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await accept(cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException error)
            {
                // A transient failure in the accept queue or exhausted descriptors must not stop the relay host.
                LogAcceptRetry(logger, error.SocketErrorCode);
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
                    await relay.ForwardGatewayAsync(client.GetStream(), source.Address, cancellationToken, logger).ConfigureAwait(false);
                }
            }
            catch (SocketException)
            {
                // The accepted socket may have closed before its endpoint or stream could be read.
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public MCP gateway accept failed ({SocketError}). Retrying.")]
    private static partial void LogAcceptRetry(ILogger logger, SocketError socketError);
}
