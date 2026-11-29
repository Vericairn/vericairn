// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Vericairn.Protocol;

namespace Vericairn.Relay;

internal sealed partial class RelayServer
{
    private const int GatewayConnectionLimit = 256;
    private const int GatewayWindowLimit = 1024;
    private const int GatewaySourceConnectionLimit = 8;
    private const int GatewaySourceWindowLimit = 64;
    private const int GatewayNameSourceConnectionLimit = 4;
    private const int GatewayNameSourceWindowLimit = 8;
    private const int GatewayOwnerConnectionLimit = 64;
    private readonly Dictionary<string, Registration> gatewayNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConnectionRate gatewayRate = new(GatewayWindowLimit, GatewaySourceWindowLimit);
    private readonly Dictionary<string, int> gatewaySources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> gatewayOwners = new(StringComparer.Ordinal);
    private int gatewayConnections;

    internal async Task ForwardGatewayAsync(Stream client, IPAddress sourceAddress, CancellationToken cancellationToken)
    {
        string source = PeerOf(sourceAddress);
        lock (gate)
        {
            int fromSource = gatewaySources.GetValueOrDefault(source);
            if (gatewayDomain is null || gatewayConnections >= GatewayConnectionLimit
                || fromSource >= GatewaySourceConnectionLimit || !gatewayRate.TryStart(source, Now()))
            {
                return;
            }

            gatewaySources[source] = fromSource + 1;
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
                    || candidate.Streams.Values.Count(item => item.Source == source) >= GatewayNameSourceConnectionLimit
                    || gatewayOwners.GetValueOrDefault(candidate.Owner) >= GatewayOwnerConnectionLimit
                    || !candidate.Rate.TryStart(source, Now()))
                {
                    return;
                }

                gateway = candidate;
                nonce = RelayProtocol.RandomId();
                if (!registration.TryRequest(new("gateway-stream", Nonce: nonce, ServerName: gateway.Name)
                    { SourceAddress = sourceAddress.ToString() }))
                {
                    return;
                }

                stream = new GatewayStream(source);
                gateway.Streams.Add(nonce, stream);
                gatewayOwners[gateway.Owner] = gatewayOwners.GetValueOrDefault(gateway.Owner) + 1;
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

    private sealed class ConnectionRate(int limit, int sourceLimit)
    {
        private long window = -1;
        private int starts;
        private readonly Dictionary<string, int> sources = new(StringComparer.Ordinal);

        internal bool TryStart(string source, long now)
        {
            long current = now / WindowSeconds;
            if (window != current)
            {
                window = current;
                starts = 0;
                sources.Clear();
            }

            int fromSource = sources.GetValueOrDefault(source);
            if (starts >= limit || fromSource >= sourceLimit)
            {
                return false;
            }

            starts++;
            sources[source] = fromSource + 1;
            return true;
        }
    }

    private sealed class GatewayRegistration(string name, string owner)
    {
        internal string Name { get; } = name;
        // Each registration key gives one name. The registration peer groups an owner's names across keys.
        internal string Owner { get; } = owner;
        internal ConnectionRate Rate { get; } = new(AddressLimit, GatewayNameSourceWindowLimit);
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
