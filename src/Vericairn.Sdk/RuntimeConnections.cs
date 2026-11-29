// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Sdk;

/// <summary>
/// The runtimes this machine pairs with over the local network: each added by pairing with a code, kept owner-only under
/// the Vericairn home as machine configuration, never in a repository, checked on demand, and removed on demand. Removing a
/// connection forgets the runtime here; the device stays admitted until an administrator revokes it, since disconnection alone is
/// never revocation.
/// </summary>
public sealed class RuntimeConnections
{
    /// <summary>How long a check waits for a runtime by default.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(10);

    private readonly string directory;
    private readonly IDeviceKeyStore? keys;
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    internal bool UseRuntimeTime { get; init; }
    internal Func<Uri, CancellationToken, Task<WebSocket>>? ConnectRelay { get; init; }

    /// <summary>The connections kept under a home (the Vericairn home by default), with device keys in a given store or in this machine's stores.</summary>
    public RuntimeConnections(string? home = null, IDeviceKeyStore? keys = null)
    {
        directory = Path.Combine(home ?? VericairnHome.Path(), "connections");
        this.keys = keys;
    }

    /// <summary>
    /// Pairs with the runtime at an address using a code and keeps the connection; throws <see cref="PairingException"/> when the pairing
    /// does not complete. Pairing again replaces the earlier connections to the same estate that pin another runtime identity, which
    /// the runtime replaced, or that are for the same principal: their devices stay admitted until an administrator revokes them.
    /// </summary>
    public RuntimeConnection Add(string address, string code, PairingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Keep(RuntimePairing.Pair(address, code, keys is null || options.KeyStore is not null ? options : options with { KeyStore = keys }));
    }

    /// <summary>Pairs and keeps a connection asynchronously. Interruption does not claim that a remote admission was undone.</summary>
    public async Task<RuntimeConnection> AddAsync(string address, string code, PairingOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        PairedRuntime paired = await RuntimePairing.PairAsync(address, code, keys is null || options.KeyStore is not null ? options : options with { KeyStore = keys }, cancellationToken).ConfigureAwait(false);
        return Keep(paired);
    }

    private RuntimeConnection Keep(PairedRuntime paired)
    {
        var connection = new RuntimeConnection(Ulid.NewUlid().Value, paired.Address, paired.Estate, paired.EstateName, paired.Identity, paired.Device, paired.DevicePublicKey, paired.Principal, paired.PrincipalName, paired.Profiles, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
        {
            Relay = paired.Relay,
            PresenceDevice = paired.PresenceDevice,
            PresenceDevicePublicKey = paired.PresenceDevicePublicKey,
            PresenceDevelopmentBuild = paired.PresenceDevice is not null && paired.DevelopmentBuild ? true : null,
        };
        Save(connection);
        foreach (RuntimeConnection earlier in List().Where(c => c.Id != connection.Id && c.Estate == connection.Estate && (c.Identity != connection.Identity || c.Principal == connection.Principal)))
        {
            Remove(earlier.Id);
        }

        return connection;
    }

    /// <summary>
    /// Adds a presence device to a kept connection, from 0.9.0 (REMOTE-11): pairs one more device with a new code an administrator
    /// issued for the same principal, its key made in <paramref name="presenceKeys"/> with presence required, and keeps it with the
    /// connection. The runtime must prove the same identity and name the same estate and principal before any key is made; the
    /// device is recorded and admitted under the code's authority, as any pairing is. Throws as pairing does when it does not complete.
    /// </summary>
    public async Task<RuntimeConnection> AddPresenceAsync(RuntimeConnection connection, string code, string name, IDeviceKeyStore presenceKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(presenceKeys);
        var options = new PairingOptions(name) { KeyStore = presenceKeys, Presence = true, Joining = connection, Timeout = PresencePairingTimeout };
        PairedRuntime paired = await RuntimePairing.PairAsync(connection.Address, code, options, cancellationToken).ConfigureAwait(false);
        using FileStream? held = File.Exists(PathOf(connection.Id))
            ? await AcquireAsync(cancellationToken).ConfigureAwait(false) ?? throw Busy()
            : null;
        RuntimeConnection? kept = held is null ? null : Find(connection.Id);
        RuntimeConnection updated = (kept ?? connection) with
        {
            PresenceDevice = paired.Device,
            PresenceDevicePublicKey = paired.DevicePublicKey,
            PresenceDevelopmentBuild = paired.DevelopmentBuild ? true : null,
        };
        if (kept is not null) Save(updated);
        return updated;
    }

    /// <summary>How long a pairing that asks for its owner's presence waits for the whole exchange, prompt included.</summary>
    public static TimeSpan PresencePairingTimeout { get; } = TimeSpan.FromMinutes(2);

    /// <summary>Every connection kept here, oldest first.</summary>
    public IReadOnlyList<RuntimeConnection> List()
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var connections = new List<RuntimeConnection>();
        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (ReadConnection(file) is { } connection) connections.Add(connection);
        }

        return connections.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    private static RuntimeConnection? ReadConnection(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<RuntimeConnection>(File.ReadAllBytes(file), ProtocolJson.Options) is { } connection
                && Ulid.IsValid(connection.Id) ? connection : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // A file this build cannot read is not a connection it can use.
            return null;
        }
    }

    /// <summary>A connection by its id, or null.</summary>
    public RuntimeConnection? Find(string id) => List().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Forgets a connection here and returns it; null when there is none. The device stays admitted, and its key stays in this machine's custody.</summary>
    public RuntimeConnection? Remove(string id)
    {
        RuntimeConnection? connection = Find(id);
        if (connection is null) return null;
        using FileStream held = AcquireAsync(CancellationToken.None).GetAwaiter().GetResult() ?? throw Busy();
        connection = Find(id);
        if (connection is not null) File.Delete(PathOf(connection.Id));
        return connection;
    }

    /// <summary>The signer of a connection's device: its key held in the given store or in any of this machine's; null when none holds it.</summary>
    public DeviceRequestSigner? Signer(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return keys is not null ? (keys.Has(connection.Device) ? new DeviceRequestSigner(keys, connection.Device) : null) : DeviceRequestSigner.Find(connection.Device);
    }

    /// <summary>A client of the paired runtime, preferring the direct path; refused when this machine no longer holds the device's key.</summary>
    public VericairnClient Connect(RuntimeConnection connection, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        DeviceRequestSigner signer = Signer(connection) ?? throw new InvalidOperationException($"This machine no longer holds the key of device {connection.Device}; pair again.");
        return Open(Latest(connection), signer, timeout).Client;
    }

    private (VericairnClient Client, PairedConnectionTransport Network) Open(RuntimeConnection connection, DeviceRequestSigner signer, TimeSpan? timeout)
    {
        if (!RuntimeConnection.TryParseAddress(connection.Address, out _, out _))
            throw new ArgumentException($"'{connection.Address}' is not an address and port.", nameof(connection));

        var network = new PairedConnectionTransport(connection, Clock, timeout ?? DefaultTimeout,
            () => Ulid.IsValid(connection.Id) && ReadConnection(PathOf(connection.Id)) is { } kept
                && kept.Id == connection.Id && SameBinding(kept, connection) ? kept.Relay : null);
        return (VericairnClient.Paired(connection, signer, timeout, Clock, network, ConnectRelay, UseRuntimeTime), network);
    }

    private static bool SameBinding(RuntimeConnection current, RuntimeConnection other) =>
        current.Estate == other.Estate && current.Identity == other.Identity && current.Principal == other.Principal && current.Device == other.Device;

    // Callers can hold an older connection across reads. Use the latest ticket only for the same paired binding.
    private RuntimeConnection Latest(RuntimeConnection connection)
    {
        RuntimeConnection? kept = Find(connection.Id);
        return kept is not null && SameBinding(kept, connection)
            ? connection with { Relay = kept.Relay, LastCurrent = kept.LastCurrent ?? connection.LastCurrent }
            : connection;
    }

    /// <summary>
    /// Checks a connection now and keeps what the check found. <paramref name="progress"/> hears connecting first and then the state
    /// the check came to: current when the runtime proved the paired identity, accepted the device and answered its reads; partial
    /// when it answered some; denied when it refused the device; otherwise cached when an earlier check was current, or unavailable.
    /// The returned observation reports when the wait for the kept connections lock timed out.
    /// </summary>
    public ConnectionStatus Probe(RuntimeConnection connection, TimeSpan? timeout = null, Action<string>? progress = null) =>
        ProbeCoreAsync(connection, timeout, progress, preserveInterruption: false, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Checks a connection without blocking, distinguishing caller cancellation and deadline from a completed observation.</summary>
    public Task<ConnectionStatus> ProbeAsync(RuntimeConnection connection, TimeSpan? timeout = null, Action<string>? progress = null, CancellationToken cancellationToken = default) =>
        ProbeCoreAsync(connection, timeout, progress, preserveInterruption: true, cancellationToken);

    private async Task<ConnectionStatus> ProbeCoreAsync(RuntimeConnection connection, TimeSpan? timeout, Action<string>? progress, bool preserveInterruption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (cancellationToken.IsCancellationRequested) throw new ClientCancelledException(false, cancellationToken);
        progress?.Invoke(ConnectionStates.Connecting);
        connection = Latest(connection);
        bool answered = false;
        bool denied = false;
        bool complete = false;
        string message;
        string? readPath = null;
        PairedConnectionTransport? network = null;
        DeviceRequestSigner? signer = Signer(connection);
        if (signer is null)
        {
            message = $"This machine no longer holds the key of device {connection.Device}; pair again.";
        }
        else
        {
            try
            {
                (VericairnClient opened, network) = Open(connection, signer, timeout ?? DefaultTimeout);
                using VericairnClient client = opened;
                HealthResponse health = await client.HealthAsync(cancellationToken).ConfigureAwait(false);
                answered = true;
                message = $"Vericairn {health.Vericairn} serving {connection.EstateName ?? health.Estate} at {connection.Address}; the runtime proved its identity.";
                _ = await client.StatusAsync(cancellationToken).ConfigureAwait(false);
                complete = true;
                readPath = network.Path;
                if (answered && !denied && network.NeedsTicket)
                {
                    try
                    {
                        network.Accept(await client.RefreshRelayAsync(cancellationToken).ConfigureAwait(false));
                    }
                    catch (ClientCancelledException) when (preserveInterruption)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or TimeoutException or OperationCanceledException)
                    {
                        // A failed renewal leaves the original ticket available up to its expiry.
                    }
                }
                if (client.DaemonVersionWarning is { } warning) message += " " + warning;
            }
            catch (Exception exception) when (ConnectionFailure(exception) is { } failure)
            {
                denied = failure.State == ConnectionStates.Denied;
                if (!denied && network?.Path == ConnectionPaths.Relayed) answered = false;
                message = failure.Message;
            }
            catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // An HTTP response at this point came over a stream that has already proven the pinned identity.
                denied = true;
                message = exception is ClientRefusedException ? exception.Message : $"The runtime refused device {connection.Device}.";
            }
            catch (ClientTimeoutException exception) when (!preserveInterruption || network?.Path == ConnectionPaths.Relayed)
            {
                if (network?.Path == ConnectionPaths.Relayed) answered = false;
                message = exception.Message;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or SocketException or AuthenticationException or JsonException)
            {
                if (network?.Path == ConnectionPaths.Relayed && exception is not HttpRequestException { StatusCode: not null })
                {
                    answered = false;
                    message = LocalNetworkTransport.RelayedUnavailable;
                }
                else
                {
                    message = answered
                        ? $"The runtime proved its identity and accepted device {connection.Device}, but did not answer every read: {exception.Message}"
                        : $"No answer from the runtime at {connection.Address}: {exception.Message}";
                }
            }
        }

        string? path = readPath ?? network?.Path;
        string state = ConnectionStates.Of(answered, denied, complete, connection.LastCurrent is not null && path != ConnectionPaths.Relayed);
        if (state == ConnectionStates.Cached)
        {
            message += $" Last current at {connection.LastCurrent!.At}.";
        }

        var observation = new ConnectionObservation(state, RecordParser.FormatTimestamp(Clock.GetUtcNow()), message) { Path = path };
        RuntimeConnection updated = connection with
        {
            Relay = network?.Route ?? connection.Relay,
            Observed = observation,
            LastCurrent = state == ConnectionStates.Current ? observation : connection.LastCurrent,
        };
        if (File.Exists(PathOf(connection.Id)))
        {
            try
            {
                RuntimeConnection? kept = await KeepObservationAsync(updated, cancellationToken).ConfigureAwait(false);
                if (kept is not null)
                {
                    updated = kept;
                }
                else
                {
                    message += " Timed out waiting for connections.lock. This check could not save its observation or any renewed relay ticket.";
                    observation = observation with { Message = message };
                    updated = updated with
                    {
                        Observed = observation,
                        LastCurrent = state == ConnectionStates.Current ? observation : updated.LastCurrent,
                    };
                }
            }
            catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new ClientCancelledException(false, cancellationToken, exception);
            }
        }

        progress?.Invoke(state);
        return new ConnectionStatus(updated, state, message);
    }

    private async Task<RuntimeConnection?> KeepObservationAsync(RuntimeConnection observed, CancellationToken cancellationToken)
    {
        using FileStream? held = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (held is null) return null;
        RuntimeConnection? kept = Find(observed.Id);
        if (kept is null || !SameBinding(kept, observed)) return observed;
        RelayRoute? route = RuntimeConnection.NewerRelayRoute(kept.Relay, observed.Relay);
        ConnectionObservation? lastCurrent = NewerObservation(kept.LastCurrent, observed.LastCurrent);
        Save(kept with { Relay = route, Observed = NewerObservation(kept.Observed, observed.Observed), LastCurrent = lastCurrent });
        return observed with { Relay = route, LastCurrent = lastCurrent };
    }

    private static ConnectionObservation? NewerObservation(ConnectionObservation? kept, ConnectionObservation? observed) =>
        observed is not null && (kept is null || string.CompareOrdinal(observed.At, kept.At) >= 0) ? observed : kept;

    private static RuntimeConnectionException? ConnectionFailure(Exception exception)
    {
        for (Exception? inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner is RuntimeConnectionException failure)
            {
                return failure;
            }
        }

        return null;
    }

    private string PathOf(string id) => Ulid.IsValid(id) ? Path.Combine(directory, id + ".json") : throw new ArgumentException("A connection id is a ULID.", nameof(id));

    // Serializes small read/modify/write updates with other clients, including a concurrent remove or ticket renewal.
    private async Task<FileStream?> AcquireAsync(CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        string path = Path.Combine(directory, "connections.lock");
        long start = Stopwatch.GetTimestamp();
        TimeSpan wait = TimeSpan.FromSeconds(2);
        TimeSpan interval = TimeSpan.FromMilliseconds(25);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, options);
            }
            catch (IOException exception) when (exception is not (DirectoryNotFoundException or FileNotFoundException))
            {
                TimeSpan remaining = wait - Stopwatch.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero) return null;
                await Task.Delay(remaining < interval ? remaining : interval, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static IOException Busy() => new("Another client is updating the kept connections. Try again.");

    private void Save(RuntimeConnection connection)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string path = PathOf(connection.Id);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var file = new FileStream(temporary, options))
                JsonSerializer.Serialize(file, connection, ProtocolJson.Options);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
