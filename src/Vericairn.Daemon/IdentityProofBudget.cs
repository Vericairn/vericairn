// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Sockets;

namespace Vericairn.Daemon;

/// <summary>Bounds identity signatures by device, by peer and in total. Refusals use a smaller share of each allowance.</summary>
internal sealed class IdentityProofBudget(TimeProvider time)
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly Count DeviceLimit = new(64, 8);
    private static readonly Count PeerLimit = new(256, 32);
    private static readonly Count TotalLimit = new(1024, 128);
    private readonly object gate = new();
    private readonly Dictionary<string, Count> devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Count> peers = new(StringComparer.Ordinal);
    private long started = time.GetTimestamp();
    private Count total;

    internal bool Take(string device, IPAddress? address, bool refused)
    {
        string peer = PeerOf(address);
        lock (gate)
        {
            long now = time.GetTimestamp();
            if (time.GetElapsedTime(started, now) >= Window)
            {
                started = now;
                total = default;
                devices.Clear();
                peers.Clear();
            }

            Count byDevice = devices.GetValueOrDefault(device);
            Count byPeer = peers.GetValueOrDefault(peer);
            if (byDevice.AtLimit(DeviceLimit, refused) || byPeer.AtLimit(PeerLimit, refused) || total.AtLimit(TotalLimit, refused))
            {
                return false;
            }

            devices[device] = byDevice.Add(refused);
            peers[peer] = byPeer.Add(refused);
            total = total.Add(refused);
            return true;
        }
    }

    private static string PeerOf(IPAddress? address)
    {
        // Relayed TLS has no end-client IP address. Those connections share the unknown peer allowance.
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    private readonly record struct Count(int All, int Refused)
    {
        internal bool AtLimit(Count limit, bool refused) => All >= limit.All || refused && Refused >= limit.Refused;

        internal Count Add(bool refused) => new(All + 1, Refused + (refused ? 1 : 0));
    }
}
