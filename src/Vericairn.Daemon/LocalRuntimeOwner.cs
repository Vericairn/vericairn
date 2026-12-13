// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon;

/// <summary>Correlates a published local endpoint with its live store and the runtime that answers there.</summary>
internal static class LocalRuntimeOwner
{
    // A discovery read before registration must distinguish an absent endpoint from an unreadable one.
    internal sealed record Publication(DaemonEndpoint Endpoint, string? ServiceInvocation);

    internal static Publication? ReadEndpoint(string file)
    {
        try
        {
            // A reader can hold the old snapshot open while the daemon atomically publishes its replacement.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement publication = document.RootElement;
            DaemonEndpoint? endpoint = publication.Deserialize<DaemonEndpoint>(ProtocolJson.Options);
            if (endpoint is null || endpoint.ProcessId <= 0 || string.IsNullOrWhiteSpace(endpoint.Address)
                || string.IsNullOrWhiteSpace(endpoint.Root) || endpoint.Kind is not ("pipe" or "unix"))
                throw new JsonException("The daemon endpoint is incomplete.");
            string? invocation = null;
            if (publication.TryGetProperty(ServiceInstaller.ServiceInvocationProperty, out JsonElement property))
            {
                if (property.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    throw new JsonException("The daemon service invocation is invalid.");
                invocation = property.GetString();
            }

            return new Publication(endpoint, invocation);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            throw new IOException($"Could not verify whether a daemon already serves this estate. The endpoint file '{file}' could not be read.", exception);
        }
    }

    internal static bool CouldServe(DaemonEndpoint endpoint, string root, string home, EstateManifest manifest)
    {
        if (endpoint.ProcessId <= 0 || string.IsNullOrEmpty(endpoint.Root) || !Path.IsPathFullyQualified(endpoint.Root))
            return false;

        string liveStore = EstateLocations.LiveStorePath(root, manifest.Estate, manifest.Profile, home);
        string publishedStore = EstateLocations.LiveStorePath(endpoint.Root, manifest.Estate, manifest.Profile, home);
        return VericairnHome.SamePath(liveStore, publishedStore)
            && (endpoint.VericairnHome is null || VericairnHome.SamePath(endpoint.VericairnHome, home));
    }

    // Before 0.9.5, the default socket or pipe name was the only home binding in the publication.
    internal static bool HomeIsVerified(DaemonEndpoint endpoint, string root, string home, EstateManifest manifest)
    {
        if (endpoint.VericairnHome is { } publishedHome)
            return VericairnHome.SamePath(publishedHome, home);

        string? publishedHash = LegacyAddressHash(endpoint);
        if (publishedHash is null)
            return false;

        string liveStore = EstateLocations.LiveStorePath(root, manifest.Estate, manifest.Profile, home);
        string directory = Path.GetDirectoryName(liveStore)!;
        return MatchesDirectory(directory) || MatchesDirectory(VericairnHome.CanonicalIdentity(directory));

        bool MatchesDirectory(string path) =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path))).StartsWith(publishedHash, StringComparison.Ordinal);
    }

    // The name shape alone cannot identify a home. Callers can use it to guide inspection of a legacy launch.
    internal static bool HasLegacyDefaultAddress(DaemonEndpoint endpoint) =>
        endpoint.VericairnHome is null && LegacyAddressHash(endpoint) is not null;

    private static string? LegacyAddressHash(DaemonEndpoint endpoint)
    {
        if (OperatingSystem.IsWindows())
        {
            const string prefix = "vericairn-";
            return endpoint.Kind == "pipe" && endpoint.Address.StartsWith(prefix, StringComparison.Ordinal)
                && endpoint.Address.Length == prefix.Length + 24 && endpoint.Address[prefix.Length..].All(IsLowerHex)
                ? endpoint.Address[prefix.Length..] : null;
        }

        string name = Path.GetFileName(endpoint.Address);
        return endpoint.Kind == "unix" && name.Length == 21 && name.EndsWith(".sock", StringComparison.Ordinal)
            && name[..16].All(IsLowerHex) ? name[..16] : null;
    }

    private static bool IsLowerHex(char character) => character is (>= '0' and <= '9') or (>= 'a' and <= 'f');

    internal static bool MatchesHealth(DaemonEndpoint endpoint, HealthResponse health, EstateManifest manifest) =>
        health.ProcessId == endpoint.ProcessId && health.Estate == manifest.Estate && health.Profile == manifest.Profile
        && !string.IsNullOrEmpty(health.Root) && VericairnHome.SamePath(health.Root, endpoint.Root);

    internal static async Task VerifyServiceStartAsync(string root, Func<DaemonEndpoint, CancellationToken, Task<HealthResponse?>>? probe,
        CancellationToken cancellationToken)
    {
        string home = VericairnHome.Path();
        EstateManifest manifest = EstateManifest.Load(root, new FindingList())
            ?? throw new InvalidOperationException("The selected estate manifest could not be read.");
        string file = EstateLocations.EndpointFilePath(root, manifest.Estate, manifest.Profile, home);
        Publication? publication = ReadEndpoint(file);
        HealthResponse? health = null;
        bool processAbsent = false;
        if (publication is { Endpoint: var endpoint })
        {
            if (!CouldServe(endpoint, root, home, manifest))
                throw Inconclusive();
            health = await (probe ?? ProbeLocalHealthAsync)(endpoint, cancellationToken).ConfigureAwait(false);
            processAbsent = health is null && ProcessIsAbsent(endpoint.ProcessId);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (ReadEndpoint(file) != publication || EstateManifest.Load(root, new FindingList()) is not { } current
            || current.Estate != manifest.Estate || current.Profile != manifest.Profile)
            throw Inconclusive();

        if (publication is null)
            return;
        if (health is not null && MatchesHealth(publication.Endpoint, health, manifest))
            throw new InvalidOperationException($"Daemon {health.ProcessId} already serves {health.Root}; one process owns an estate's live state. Stop it with 'vericairn runtime stop' first.");
        if (!processAbsent)
            throw Inconclusive();

        InvalidOperationException Inconclusive() => new($"Could not verify whether a daemon already serves '{root}' in Vericairn home '{home}'. Check the runtime before retrying.");
    }

    private static async Task<HealthResponse?> ProbeLocalHealthAsync(DaemonEndpoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new VericairnClient(endpoint);
            return await client.HealthAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new IOException("The daemon endpoint returned no health information.");
        }
        catch (Exception exception) when (exception.GetBaseException() is SocketException
            { SocketErrorCode: SocketError.ConnectionRefused or SocketError.AddressNotAvailable }
            || endpoint.Kind == "pipe" && exception.InnerException is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError }
                && exception.GetBaseException() is TimeoutException)
        {
            // The connection never opened. A missing response alone is insufficient evidence of a stale owner.
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or SocketException or IOException or TimeoutException or JsonException
            or UnauthorizedAccessException)
        {
            throw new IOException($"Could not verify whether a daemon already serves '{endpoint.Root}'. Check the runtime before retrying.", exception);
        }
    }

    internal static bool ProcessIsAbsent(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
