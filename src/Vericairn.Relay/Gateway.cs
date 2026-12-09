// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Microsoft.Extensions.Logging;
using Vericairn.Protocol;

namespace Vericairn.Relay;

internal sealed partial class RelayServer
{
    private const int GatewayConnectionLimit = 256;
    private const int GatewayWindowLimit = 1024;
    // Before the relay knows the name, one source can hold only this many setup slots.
    private const int GatewayClientHelloSourceLimit = 8;
    // Forward through the runtime's hard TLS limits, including its HTTP refusal reserve.
    private const int GatewayNameConnectionLimit = 136;
    private const int GatewayNameSourceConnectionLimit = 50;
    // Across names, bound the share held by one client or registration peer without constraining one name below its cap.
    private const int GatewaySourceConnectionLimit = 64;
    private const int GatewayOwnerConnectionLimit = 144;
    // Ten-second windows limit handshake churn. Allow one full replacement of admitted streams in each window.
    private const int GatewaySourceWindowLimit = 2 * GatewaySourceConnectionLimit;
    private const int GatewayNameWindowLimit = 2 * GatewayNameConnectionLimit;
    private const int GatewayNameSourceWindowLimit = 2 * GatewayNameSourceConnectionLimit;
    private readonly Dictionary<string, Registration> gatewayNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConnectionRate gatewayRate = new("gateway-starts", GatewayWindowLimit, GatewaySourceWindowLimit);
    private readonly Dictionary<string, int> gatewaySources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> gatewayClientHelloSources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> gatewayOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Limit, string PeerClass), long> gatewayRefusalLog = [];
    private int gatewayConnections;

    internal async Task ForwardGatewayAsync(Stream client, IPAddress sourceAddress, CancellationToken cancellationToken, ILogger? logger = null)
    {
        string source = PeerOf(sourceAddress);
        lock (gate)
        {
            if (gatewayDomain is null) return;
            if (gatewayConnections >= GatewayConnectionLimit)
            {
                ReportGatewayRefusal(logger, sourceAddress, new("gateway-streams-total", gatewayConnections, GatewayConnectionLimit));
                return;
            }

            int fromSource = gatewaySources.GetValueOrDefault(source);
            if (fromSource >= GatewaySourceConnectionLimit)
            {
                ReportGatewayRefusal(logger, sourceAddress, new("gateway-streams-source", fromSource, GatewaySourceConnectionLimit));
                return;
            }
            int awaitingClientHello = gatewayClientHelloSources.GetValueOrDefault(source);
            if (awaitingClientHello >= GatewayClientHelloSourceLimit)
            {
                ReportGatewayRefusal(logger, sourceAddress,
                    new("gateway-client-hello-source", awaitingClientHello, GatewayClientHelloSourceLimit));
                return;
            }
            if (gatewayRate.Refusal(source, Now()) is { } refusal)
            {
                ReportGatewayRefusal(logger, sourceAddress, refusal);
                return;
            }

            gatewaySources[source] = fromSource + 1;
            gatewayClientHelloSources[source] = awaitingClientHello + 1;
            gatewayConnections++;
        }

        try
        {
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ClientHello? hello;
            try
            {
                setup.CancelAfter(SetupTimeout);
                hello = await ClientHello.ReadAsync(client, setup.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (gate)
                {
                    if (--gatewayClientHelloSources[source] == 0) gatewayClientHelloSources.Remove(source);
                }
            }
            if (hello is null) return;

            GatewayRegistration gateway;
            GatewayStream stream;
            string nonce;
            lock (gate)
            {
                if (!gatewayNames.TryGetValue(hello.ServerName, out Registration? registration)
                    || registration.Gateway is not { } candidate)
                {
                    return;
                }
                if (candidate.Streams.Count >= GatewayNameConnectionLimit)
                {
                    ReportGatewayRefusal(logger, sourceAddress, new("gateway-streams-name", candidate.Streams.Count, GatewayNameConnectionLimit));
                    return;
                }
                int fromSource = candidate.Streams.Values.Count(item => item.Source == source);
                if (fromSource >= GatewayNameSourceConnectionLimit)
                {
                    ReportGatewayRefusal(logger, sourceAddress, new("gateway-streams-name-source", fromSource, GatewayNameSourceConnectionLimit));
                    return;
                }
                int forOwner = gatewayOwners.GetValueOrDefault(candidate.Owner);
                if (forOwner >= GatewayOwnerConnectionLimit)
                {
                    ReportGatewayRefusal(logger, sourceAddress, new("gateway-streams-owner", forOwner, GatewayOwnerConnectionLimit));
                    return;
                }
                if (candidate.Rate.Refusal(source, Now()) is { } refusal)
                {
                    ReportGatewayRefusal(logger, sourceAddress, refusal);
                    return;
                }

                gateway = candidate;
                nonce = RelayProtocol.RandomId();
                if (!registration.TryRequest(new("gateway-stream", Nonce: nonce, ServerName: gateway.Name)
                    { SourceAddress = sourceAddress.ToString() }))
                {
                    ReportGatewayRefusal(logger, sourceAddress, new("gateway-request-queue", registration.QueuedGateway, GatewayNameConnectionLimit));
                    return;
                }

                stream = new GatewayStream(source);
                gateway.Streams.Add(nonce, stream);
                gatewayOwners[gateway.Owner] = forOwner + 1;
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
                        if (--gatewayOwners[gateway.Owner] == 0) gatewayOwners.Remove(gateway.Owner);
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
                if (--gatewaySources[source] == 0) gatewaySources.Remove(source);
                gatewayConnections--;
            }
        }
    }

    private void ReportGatewayRefusal(ILogger? logger, IPAddress sourceAddress, GatewayCapacity refusal)
    {
        // The relay cannot send HTTP on the public port. Only the runtime holds the TLS identity for the name.
        if (logger is null) return;
        string peerClass = sourceAddress.AddressFamily == AddressFamily.InterNetwork || sourceAddress.IsIPv4MappedToIPv6
            ? "ipv4" : "ipv6-/64";
        var key = (refusal.Name, peerClass);
        long now = clock.GetTimestamp();
        if (gatewayRefusalLog.TryGetValue(key, out long previous) && clock.GetElapsedTime(previous, now) < TimeSpan.FromMinutes(1))
        {
            return;
        }
        gatewayRefusalLog[key] = now;
        LogGatewayRefusal(logger, refusal.Name, peerClass, refusal.Count, refusal.Limit);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Public MCP gateway limit {Limit} refused: peer={PeerClass}, count={Count}, capacity={Capacity}")]
    private static partial void LogGatewayRefusal(ILogger logger, string limit, string peerClass, int count, int capacity);

    private async Task AcceptGatewayAsync(WebSocket socket, RelayMessage message, Action releaseSocket, CancellationToken cancellationToken)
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

            // A proven accept is already bounded by the public stream's lease. Release its general WebSocket slot.
            releaseSocket();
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

    private readonly record struct GatewayCapacity(string Name, int Count, int Limit);

    private sealed class ConnectionRate(string name, int limit, int sourceLimit)
    {
        private long window = -1;
        private int starts;
        private readonly Dictionary<string, int> sources = new(StringComparer.Ordinal);

        internal GatewayCapacity? Refusal(string source, long now)
        {
            long current = now / WindowSeconds;
            if (window != current)
            {
                window = current;
                starts = 0;
                sources.Clear();
            }

            int fromSource = sources.GetValueOrDefault(source);
            if (starts >= limit) return new(name + "-total", starts, limit);
            if (fromSource >= sourceLimit) return new(name + "-source", fromSource, sourceLimit);

            starts++;
            sources[source] = fromSource + 1;
            return null;
        }
    }

    private sealed class GatewayRegistration(string name, string owner)
    {
        internal string Name { get; } = name;
        // Each registration key gives one name. The registration peer groups an owner's names across keys.
        internal string Owner { get; } = owner;
        internal ConnectionRate Rate { get; } = new("gateway-name-starts", GatewayNameWindowLimit, GatewayNameSourceWindowLimit);
        internal Dictionary<string, GatewayStream> Streams { get; } = new(StringComparer.Ordinal);
    }

    private sealed class GatewayStream(string source) : IDisposable
    {
        internal string Source { get; } = source;
        internal CancellationTokenSource Stop { get; } = new();
        internal TaskCompletionSource<WebSocket> Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => Stop.Dispose();
    }
}
