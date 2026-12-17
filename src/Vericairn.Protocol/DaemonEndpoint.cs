// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Serialization;

namespace Vericairn.Protocol;

/// <summary>The loopback profile of a daemon: TLS on the loopback interface pinned to the runtime certificate; requests are device-signed.</summary>
/// <param name="Host">Loopback address.</param>
/// <param name="Port">Port.</param>
/// <param name="Certificate">SHA-256 fingerprint of the runtime certificate as sha256:hex; clients accept no other.</param>
public sealed record LoopbackEndpoint(string Host, int Port, string Certificate);

/// <summary>
/// The local-network profile of a daemon, from 0.6.0: mutual TLS at the address the operator configured, served only when one is
/// configured. A paired device presents a certificate its device key issued, checks the runtime's identity on every connection,
/// and signs every request.
/// </summary>
/// <param name="Host">The address it listens on, as configured.</param>
/// <param name="Port">The port it listens on.</param>
/// <param name="Identity">The fingerprint of the runtime identity that paired devices pin, as sha256:hex of its public key.</param>
public sealed record LocalNetworkEndpoint(string Host, int Port, string Identity);

/// <summary>Where a daemon serves an estate on a machine, as published beside the estate's live store.</summary>
/// <param name="Kind">unix (a socket file) or pipe (a named pipe); local-network for a client of a runtime on another machine.</param>
/// <param name="Address">Socket path or pipe name.</param>
/// <param name="ProcessId">The daemon's process id.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="Root">The estate root it serves.</param>
/// <param name="Api">API version.</param>
/// <param name="Loopback">The loopback profile, when served.</param>
/// <param name="LocalNetwork">The local-network profile, when the operator configured an address; from 0.6.0.</param>
public sealed record DaemonEndpoint(string Kind, string Address, int ProcessId, string StartedAt, string Root, string Api, LoopbackEndpoint? Loopback = null, LocalNetworkEndpoint? LocalNetwork = null)
{
    /// <summary>The local launch identifier, when the runtime was started by the CLI.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? InstanceId { get; init; }

    // A different launch never binds this address. Keep the entire GUID and leave the ordinary discovery address in the record.
    internal DaemonEndpoint? ForLaunch() => LaunchAddress(Kind, Address, InstanceId) is string launch
        ? this with { Address = launch } : null;

    internal static string? LaunchAddress(string kind, string address, Guid? instanceId)
    {
        if (instanceId is not { } id || id == Guid.Empty) return null;
        return kind switch
        {
            "pipe" => "vericairn-launch-" + id.ToString("N"),
            // 22 ASCII bytes for a GUID, short enough even in an 80-byte directory on macOS.
            "unix" when Path.GetDirectoryName(address) is { Length: > 0 } directory =>
                Path.Combine(directory, System.Buffers.Text.Base64Url.EncodeToString(id.ToByteArray())),
            _ => null,
        };
    }

    /// <summary>
    /// From 0.9.2 (MCP-03): the path at which the daemon serves network MCP over Streamable HTTP on its loopback and local-network
    /// listeners, /mcp, when the operator turned it on; null when it is off. Older daemons omit it.
    /// </summary>
    public string? Mcp { get; init; }

    /// <summary>The public token listener and its certificate's expiry, when startup succeeded.</summary>
    public PublicMcpEndpoint? PublicMcp { get; init; }

    /// <summary>Why the configured public token listener could not start, when startup failed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PublicMcpFailure? PublicMcpFailure { get; init; }

    /// <summary>The Vericairn home the local daemon opened. Endpoints from before 0.9.5 omit it.</summary>
    public string? VericairnHome { get; init; }

    /// <summary>The gateway server name derived for this runtime, including while obtaining a certificate.</summary>
    public string? McpGateway { get; init; }
}

/// <summary>The HTTPS MCP URL and its certificate's expiry.</summary>
public sealed record PublicMcpEndpoint(string Url, string CertificateExpiresAt);

/// <summary>The startup failure of the public MCP listener and the action the operator can take.</summary>
public sealed record PublicMcpFailure(string Reason, string Remedy);
