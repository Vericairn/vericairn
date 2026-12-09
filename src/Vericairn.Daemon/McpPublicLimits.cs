// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;

namespace Vericairn.Daemon;

/// <summary>Counts the socket peer. An IPv6 subnet shares one budget so rotating its host addresses cannot bypass it.</summary>
internal static class McpPublicPeer
{
    internal static IPAddress Of(IPAddress? address)
    {
        if (address is null) return IPAddress.IPv6None;
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork) return address;

        byte[] bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return new IPAddress(bytes, address.ScopeId);
    }

    internal static string ClassOf(IPAddress peer) =>
        peer.AddressFamily == AddressFamily.InterNetwork ? "ipv4" :
        // Only Of(null) returns the sentinel itself. A real IPv6 peer can normalize to the same address.
        ReferenceEquals(peer, IPAddress.IPv6None) ? "unknown" : "ipv6-/64";
}

internal enum McpPublicAdmission
{
    Normal,
    SoftPeer,
    SoftTotal,
    HardPeer,
    HardTotal,
}

internal readonly record struct McpPublicUsage(int Peer, int Total);

/// <summary>Bounds the public listener's share of connections independently of the other listeners.</summary>
internal sealed class McpPublicConnections
{
    internal const int TotalLimit = 128;
    internal const int PeerLimit = 48;
    // Small reserves let HTTPS explain saturation without leaving TLS and socket state unbounded.
    internal const int HardTotalLimit = 136;
    internal const int HardPeerLimit = 50;
    internal const string RetryAfter = "5";
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    internal const int RequestsPerConnection = 256;
    private const int TotalReserve = HardTotalLimit - TotalLimit;
    private const int PeerReserve = HardPeerLimit - PeerLimit;
    private readonly Dictionary<IPAddress, int> servingPeers = [];
    private readonly Dictionary<IPAddress, int> reservePeers = [];
    private int serving;
    private int reserved;

    internal sealed class Connection(IPAddress peer, bool inReserve)
    {
        internal IPAddress Peer { get; } = peer;
        internal bool InReserve { get; set; } = inReserve;
        private int requests;

        internal void CountRequest(HttpContext context)
        {
            // The public listener serves HTTP/1.1, with one request at a time on each connection.
            if (++requests != RequestsPerConnection) return;

            context.Response.Headers.Connection = "close";
            // Kestrel can replace the headers on an exception. End keep-alive after it sends any final response.
            context.Response.OnCompleted(() =>
            {
                context.Features.Get<IConnectionLifetimeNotificationFeature>()?.RequestClose();
                return Task.CompletedTask;
            });
        }
    }

    internal Connection? Enter(IPAddress peer, out McpPublicAdmission admission, out McpPublicUsage usage)
    {
        lock (servingPeers)
        {
            int count = servingPeers.GetValueOrDefault(peer);
            admission = ServingAdmission(count);
            usage = new(count, serving);
            if (admission == McpPublicAdmission.Normal)
            {
                Change(servingPeers, peer, 1);
                ++serving;
                return new(peer, inReserve: false);
            }

            int peerReserved = reservePeers.GetValueOrDefault(peer);
            if (reserved >= TotalReserve || peerReserved >= PeerReserve)
            {
                admission = reserved >= TotalReserve ? McpPublicAdmission.HardTotal : McpPublicAdmission.HardPeer;
                usage = new(count + peerReserved, serving + reserved);
                return null;
            }

            Change(reservePeers, peer, 1);
            ++reserved;
            return new(peer, inReserve: true);
        }
    }

    internal McpPublicAdmission StartRequest(Connection connection, out McpPublicUsage usage)
    {
        usage = default;
        if (!connection.InReserve) return McpPublicAdmission.Normal;

        lock (servingPeers)
        {
            IPAddress peer = connection.Peer;
            int count = servingPeers.GetValueOrDefault(peer);
            McpPublicAdmission admission = ServingAdmission(count);
            usage = new(count, serving);
            if (admission == McpPublicAdmission.Normal)
            {
                Change(reservePeers, peer, -1);
                --reserved;
                Change(servingPeers, peer, 1);
                ++serving;
                connection.InReserve = false;
            }
            return admission;
        }
    }

    internal void Leave(Connection connection)
    {
        lock (servingPeers)
        {
            if (connection.InReserve)
            {
                Change(reservePeers, connection.Peer, -1);
                --reserved;
            }
            else
            {
                Change(servingPeers, connection.Peer, -1);
                --serving;
            }
        }
    }

    private McpPublicAdmission ServingAdmission(int peerCount) =>
        peerCount >= PeerLimit ? McpPublicAdmission.SoftPeer :
        serving >= TotalLimit ? McpPublicAdmission.SoftTotal : McpPublicAdmission.Normal;

    private static void Change(Dictionary<IPAddress, int> peers, IPAddress peer, int delta)
    {
        int count = peers.GetValueOrDefault(peer) + delta;
        if (count == 0) peers.Remove(peer);
        else peers[peer] = count;
    }
}

/// <summary>Reports saturation even before TLS without making refusal traffic an unbounded log source.</summary>
internal sealed class McpPublicLimitLog(TimeProvider clock, Action<string> log)
{
    // Both dimensions are fixed labels from the callers, never addresses or request data.
    private readonly Dictionary<(string Limit, string PeerClass), long> last = [];

    internal void Write(string limit, IPAddress peer, int? peerCount = null, int? totalCount = null)
    {
        string peerClass = McpPublicPeer.ClassOf(peer);
        lock (last)
        {
            long now = clock.GetTimestamp();
            var key = (limit, peerClass);
            if (last.TryGetValue(key, out long previous) && clock.GetElapsedTime(previous, now) < TimeSpan.FromMinutes(1))
            {
                return;
            }

            last[key] = now;
        }

        string counts = peerCount is int count ? $", peer-count={count}" : string.Empty;
        if (totalCount is int total)
        {
            counts += $", total-count={total}";
        }
        log($"public MCP limit {limit} refused: peer={peerClass}{counts}");
    }
}

/// <summary>Counts requests in separate budgets so traffic on one set of paths cannot consume another's allowance.</summary>
internal sealed class McpPublicThrottle(TimeProvider clock, int totalLimit, int peerLimit)
{
    private readonly Dictionary<IPAddress, int> peers = [];
    private long current;
    private int total;

    internal string? Refusal(IPAddress peer, out McpPublicUsage usage)
    {
        lock (peers)
        {
            long minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
            if (minute != current)
            {
                current = minute;
                peers.Clear();
                total = 0;
            }

            // Only admitted requests create entries, so the total request budget also bounds the peer table.
            int count = peers.GetValueOrDefault(peer);
            usage = new(count, total);
            if (total >= totalLimit) return "total";
            if (count >= peerLimit) return "peer";

            peers[peer] = count + 1;
            ++total;
            return null;
        }
    }
}
