// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Http;
using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Sdk;

namespace Vericairn.Workbench;

/// <summary>The outcome of looking for the daemon Workbench started.</summary>
public enum LaunchReconnect
{
    /// <summary>No compatible response arrived.</summary>
    Unavailable,
    /// <summary>The launched instance answered and can serve requests.</summary>
    Connected,
    /// <summary>The available evidence no longer identifies the launched instance.</summary>
    Mismatch,
}

/// <summary>
/// How Workbench reaches an estate: through the daemon that owns it, never by hosting the runtime. When no daemon answers the
/// estate is unavailable to this client until the runtime manager starts one.
/// </summary>
public interface IEstateConnection : IDisposable
{
    /// <summary>The estate root this connection is for.</summary>
    string Root { get; }

    /// <summary>The API, or null while unavailable.</summary>
    IEstateApi? Api { get; }

    /// <summary>daemon or unavailable (the state language's runtime vocabulary).</summary>
    string Mode { get; }

    /// <summary>Where the daemon serves, for the target context.</summary>
    string Where { get; }

    /// <summary>Re-discovers the daemon.</summary>
    void Refresh();

    /// <summary>Re-discovers the daemon without blocking the UI thread.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync("Connect", () => { Refresh(); return true; }, false, cancellationToken);

    /// <summary>
    /// Confirms the given launch from that instance's health. The launch becomes this connection's only once
    /// <see cref="ReadLaunchStatusAsync"/> has read its first status and confirmed it again.
    /// </summary>
    Task<LaunchReconnect> ReconnectAsync(DaemonInstance launch, CancellationToken cancellationToken) =>
        Task.FromResult(LaunchReconnect.Unavailable);

    /// <summary>
    /// Reads the first estate status of the launch that <see cref="ReconnectAsync"/> confirmed, under the client's ordinary Status
    /// deadline, and connects to that instance once its launch is confirmed again. A status read that fails throws, as any status read
    /// does, and leaves the instance that answered health connected.
    /// </summary>
    Task<(LaunchReconnect Result, StatusResponse? Status)> ReadLaunchStatusAsync(CancellationToken cancellationToken) =>
        Task.FromResult<(LaunchReconnect, StatusResponse?)>((LaunchReconnect.Unavailable, null));
}

// Drafts and unknown sends belong to the physical checkout and the store that discovery selected.
internal sealed record LocalDraftTarget(string? Checkout, string? Store, object? Unconfirmed)
{
    internal static LocalDraftTarget Capture(string root, string? publication)
    {
        string? checkout = DirectoryIdentity(root);
        string? store = publication is null ? null : DirectoryIdentity(Path.GetDirectoryName(publication)!);
        return new(checkout, store, checkout is null || store is null ? new object() : null);
    }

    internal bool MayBeSame(LocalDraftTarget other) =>
        (Checkout is null || other.Checkout is null || Checkout == other.Checkout)
        && (Store is null || other.Store is null || Store == other.Store);

    private static string? DirectoryIdentity(string path)
    {
        try
        {
            using var directory = RegularFileHandle.OpenRoot(path);
            return directory.Identity;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>The production connection: discovers the daemon's endpoint file and connects to its local socket.</summary>
public sealed class DaemonConnection : IEstateConnection
{
    internal const string LaunchReceiptRefusal = "The local launch receipt is missing, unreadable, or does not identify the requested daemon";

    private VericairnClient? client;
    // The launched process a launch-address client verifies every stream against, held for as long as that client.
    private DaemonLaunchProcess? clientLaunch;
    // A launch confirmed from its health, held until its first status read.
    private ConfirmedLaunch? confirmed;
    private readonly Func<string, DaemonEndpoint?>? discover;
    private LocalDraftTarget? draftTarget;
    private readonly Func<DaemonEndpoint, DaemonLaunchProcess?, VericairnClient> connect;

    // The daemon's endpoint publication is a small JSON document; nothing it holds comes near this size.
    private const int PublicationLimit = 64 * 1024;

    /// <summary>A connection for an estate root.</summary>
    public DaemonConnection(string root) : this(root, Connect)
    {
    }

    // The production publication read with another transport.
    internal DaemonConnection(string root, Func<DaemonEndpoint, DaemonLaunchProcess?, VericairnClient> connect)
        : this(root, null, connect)
    {
    }

    internal DaemonConnection(string root, Func<string, DaemonEndpoint?> discover, Func<DaemonEndpoint, VericairnClient> connect)
        : this(root, discover, (endpoint, _) => connect(endpoint))
    {
    }

    internal DaemonConnection(string root, Func<string, DaemonEndpoint?>? discover,
        Func<DaemonEndpoint, DaemonLaunchProcess?, VericairnClient> connect)
    {
        Root = root;
        this.discover = discover;
        this.connect = connect;
    }

    /// <summary>
    /// Reads the estate's endpoint publication as <see cref="DaemonDiscovery.Discover"/> does, without waiting on whatever holds its
    /// name: only a regular file is opened, an entry of any other kind or a link is refused without blocking, and at most
    /// <see cref="PublicationLimit"/> bytes are read. A refusal names the publication and why, and the connection shows it.
    /// </summary>
    internal static DaemonEndpoint? ReadPublication(string root) =>
        PublicationPath(root) is string publication ? ReadPublicationFile(publication) : null;

    internal static string? PublicationPath(string root)
    {
        try { return DaemonDiscovery.EndpointFilePath(root); }
        catch (InvalidOperationException) { return null; }
    }

    private static DaemonEndpoint? ReadPublicationFile(string file)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(RegularFileHandle.Open(file), FileAccess.Read);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (IOException exception)
        {
            throw new IOException($"Workbench did not read the daemon's endpoint publication {file}: {exception.Message}", exception);
        }

        using (stream)
        {
            byte[] bytes = new byte[PublicationLimit + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > PublicationLimit)
                throw new IOException($"Workbench did not read the daemon's endpoint publication {file}: it is larger than {PublicationLimit} bytes.");
            try
            {
                return JsonSerializer.Deserialize<DaemonEndpoint>(bytes.AsSpan(0, length), ProtocolJson.Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The production transport. A launch's private address is reached only through streams whose operating-system peer is the
    /// launched process (Unix socket peer credentials on macOS and Linux, the named pipe's server process on Windows).
    /// </summary>
    internal static VericairnClient Connect(DaemonEndpoint endpoint, DaemonLaunchProcess? launch) =>
        launch is null ? new VericairnClient(endpoint) : VericairnClient.ForLaunch(endpoint, launch);

    /// <summary>
    /// The client that signs an explicit Workbench request, such as a desktop handoff, with the acting device, for the address of a
    /// connection's client. A client of a launch's private address hands on its launch, so the signed client checks every stream it
    /// opens there against the launched process too.
    /// </summary>
    internal static VericairnClient Signing(VericairnClient client, IRequestSigner signer) => client.WithSigner(signer);

    /// <inheritdoc />
    public string Root { get; }

    // The first accepted discovery establishes this connection's target. Refresh can replace the client or fail.
    internal LocalDraftTarget DraftTarget => draftTarget ??= LocalDraftTarget.Capture(Root, null);

    /// <inheritdoc />
    public IEstateApi? Api => client;

    /// <inheritdoc />
    public string Mode => client is null ? "unavailable" : "daemon";

    /// <inheritdoc />
    public string Where { get; private set; } = "no daemon answers for this estate";

    /// <inheritdoc />
    public void Refresh() => RefreshAsync().GetAwaiter().GetResult();

    /// <inheritdoc />
    public Task RefreshAsync(CancellationToken cancellationToken = default) => ProbeAsync(null, cancellationToken);

    /// <inheritdoc />
    public Task<LaunchReconnect> ReconnectAsync(DaemonInstance launch, CancellationToken cancellationToken) =>
        ProbeAsync(launch, cancellationToken);

    /// <inheritdoc />
    public async Task<(LaunchReconnect Result, StatusResponse? Status)> ReadLaunchStatusAsync(CancellationToken cancellationToken)
    {
        if (confirmed is not { } launch)
        {
            Where = "No launch was confirmed before its first status read";
            return (LaunchReconnect.Unavailable, null);
        }

        confirmed = null;
        StatusResponse? status;
        try
        {
            // Read after the launch window, as any status read is: since 0.9.7 (FIX-224) a status read can wait on live confirmations
            // longer than the window, and the client's ordinary Status deadline bounds it. Each stream is still checked against the
            // launched process, and the launch address keeps transport retries within this instance.
            status = await launch.Client.StatusAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (LocalPeerException.Find(exception) is { } refusal)
        {
            launch.Dispose();
            Where = refusal.Message;
            return (LaunchReconnect.Mismatch, null);
        }
        catch
        {
            // As before 0.9.7, the instance that answered health stays connected when the status read fails, and the caller reports
            // that failure as it reports any status read.
            Accept(launch);
            throw;
        }

        LaunchReconnect result = ConfirmAgain(launch);
        if (result == LaunchReconnect.Connected && status is null)
        {
            Where = "The launch endpoint returned no estate status";
            result = LaunchReconnect.Unavailable;
        }

        if (result != LaunchReconnect.Connected)
        {
            launch.Dispose();
            return (result, null);
        }

        Accept(launch);
        return (LaunchReconnect.Connected, status);
    }

    private async Task<LaunchReconnect> ProbeAsync(DaemonInstance? launch, CancellationToken cancellationToken)
    {
        Dispose();
        DaemonLaunchProcess? process = null;
        try
        {
            process = launch is { } expected ? OpenLaunch(expected) : null;
            if (launch.HasValue && process is null) return RefuseLaunchReceipt();

            string? publication = PublicationPath(Root);
            DaemonEndpoint? endpoint = discover is { } read ? read(Root)
                : publication is null ? null : ReadPublicationFile(publication);
            if (endpoint is null)
            {
                Where = "no daemon answers for this estate";
                return LaunchReconnect.Unavailable;
            }

            DaemonEndpoint address = endpoint;
            if (process is not null)
            {
                DaemonLaunchReceipt receipt = process.Receipt;
                if (endpoint.ProcessId != receipt.ProcessId)
                {
                    Where = $"The published endpoint names process {endpoint.ProcessId}";
                    return LaunchReconnect.Mismatch;
                }

                string? launchAddress = DaemonLaunchReceipt.LaunchAddress(endpoint.Kind, endpoint.Address, receipt.InstanceId);
                if (launchAddress is null || receipt.SocketPath != (endpoint.Kind == "unix" ? launchAddress : null))
                    return RefuseLaunchReceipt();

                address = endpoint with { Address = launchAddress };
            }

            Where = $"waiting for health at the {endpoint.Kind} endpoint for process {endpoint.ProcessId}";
            // Each stream to the launch address is refused unless its operating-system peer is the launched process.
            VericairnClient? probe = connect(address, process);
            try
            {
                HealthResponse? health = await probe.HealthAsync(cancellationToken).ConfigureAwait(false);
                if (health is null)
                {
                    Where = "the endpoint returned no health observation";
                    return LaunchReconnect.Unavailable;
                }

                if (launch is { } observed && health.ProcessId != observed.ProcessId)
                {
                    Where = $"A different daemon answered health from process {health.ProcessId}";
                    return LaunchReconnect.Mismatch;
                }

                Where = $"{endpoint.Kind} endpoint, process {health.ProcessId}, since {health.StartedAt}";
                if (probe.DaemonVersionWarning is { } warning) Where += ". " + warning;
                if (health.Api != ApiVersion.Current)
                {
                    Where += $" The daemon serves API {health.Api}; this client requires API {ApiVersion.Current}.";
                    return LaunchReconnect.Unavailable;
                }

                if (process is not null)
                {
                    // The launch is confirmed. No view is accepted until its first status read, after the launch window, finishes
                    // and the same launch is still live and published (ReadLaunchStatusAsync).
                    confirmed = new ConfirmedLaunch(probe, process, endpoint, publication);
                }
                else
                {
                    draftTarget ??= LocalDraftTarget.Capture(Root, publication);
                    client = probe;
                }

                probe = null;
                process = null;
                return LaunchReconnect.Connected;
            }
            finally { probe?.Dispose(); }
        }
        catch (Exception exception) when (LocalPeerException.Find(exception) is { } refusal)
        {
            Where = refusal.Message;
            return LaunchReconnect.Mismatch;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException
            or ClientTimeoutException or JsonException or System.ComponentModel.Win32Exception)
        {
            Where = exception.Message;
            return LaunchReconnect.Unavailable;
        }
        finally
        {
            process?.Dispose();
        }
    }

    // After the first status read: the launch's receipt is unchanged, its process is live, and the endpoint publication still names
    // the instance the launch was confirmed at.
    private LaunchReconnect ConfirmAgain(ConfirmedLaunch launch)
    {
        try
        {
            if (ReadLaunch(launch.Process.Receipt.InstanceId) != launch.Process.Receipt) return RefuseLaunchReceipt();

            DaemonEndpoint endpoint = launch.Endpoint;
            if (launch.Process.IsAlive && (discover is { } read ? read(Root) : ReadPublication(Root)) is { } published && published.ProcessId == endpoint.ProcessId
                && published.StartedAt == endpoint.StartedAt && published.Kind == endpoint.Kind && published.Address == endpoint.Address)
                return LaunchReconnect.Connected;

            Where = "The launched daemon could not be confirmed after the first status read";
            return LaunchReconnect.Mismatch;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or JsonException or System.ComponentModel.Win32Exception)
        {
            Where = exception.Message;
            return LaunchReconnect.Unavailable;
        }
    }

    private void Accept(ConfirmedLaunch launch)
    {
        draftTarget ??= LocalDraftTarget.Capture(Root, launch.Publication);
        client = launch.Client;
        clientLaunch = launch.Process;
    }

    private LaunchReconnect RefuseLaunchReceipt()
    {
        Where = LaunchReceiptRefusal;
        return LaunchReconnect.Mismatch;
    }

    private DaemonLaunchReceipt? ReadLaunch(Guid instanceId) =>
        DaemonLaunchReceipt.ReadFor(Root, instanceId);

    private DaemonLaunchProcess? OpenLaunch(DaemonInstance launch)
    {
        try
        {
            DaemonLaunchReceipt? receipt = ReadLaunch(launch.InstanceId);
            return receipt is not null && receipt.ProcessId == launch.ProcessId && receipt.InstanceId == launch.InstanceId
                ? DaemonLaunchProcess.Open(receipt) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        client?.Dispose();
        client = null;
        clientLaunch?.Dispose();
        clientLaunch = null;
        confirmed?.Dispose();
        confirmed = null;
    }

    // A launch confirmed from its health: the client of its launch address, the launched process that client checks every stream
    // against, and the endpoint publication it was confirmed at.
    private sealed record ConfirmedLaunch(VericairnClient Client, DaemonLaunchProcess Process, DaemonEndpoint Endpoint,
        string? Publication) : IDisposable
    {
        public void Dispose()
        {
            Client.Dispose();
            Process.Dispose();
        }
    }
}

/// <summary>A Workbench session using a connection already paired on this machine.</summary>
internal sealed class PairedEstateConnection : IEstateConnection
{
    private readonly Func<RuntimeConnection, CancellationToken, Task<ConnectionStatus>> probe;
    private readonly Func<RuntimeConnection, IEstateApi> connect;
    private IEstateApi? client;
    private string state = ConnectionStates.Connecting;
    private string? checkedPath;

    internal event EventHandler? PathChanged;

    internal PairedEstateConnection(RuntimeConnection connection, RuntimeConnections connections)
        : this(connection, (target, token) => connections.ProbeAsync(target, cancellationToken: token), target => connections.Connect(target))
    {
    }

    internal PairedEstateConnection(RuntimeConnection connection, Func<RuntimeConnection, CancellationToken, Task<ConnectionStatus>> probe,
        Func<RuntimeConnection, IEstateApi> connect)
    {
        Connection = connection;
        checkedPath = connection.Observed?.Path;
        this.probe = probe;
        this.connect = connect;
    }

    internal RuntimeConnection Connection { get; private set; }

    internal string Label
    {
        get
        {
            string label = StateLanguage.Label("connection", state);
            return ((client as IPairedConnectionPath)?.ConnectionPath ?? checkedPath) is string path ? $"{label} · {path}" : label;
        }
    }

    public string Root => Connection.EstateName ?? Connection.Estate;
    public IEstateApi? Api => client;
    public string Mode => client is null ? "unavailable" : "daemon";
    public string Where { get; private set; } = string.Empty;

    public void Refresh() => RefreshAsync().GetAwaiter().GetResult();

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Dispose();
        try
        {
            ConnectionStatus status = await probe(Connection, cancellationToken).ConfigureAwait(false);
            Connection = status.Connection;
            state = status.State;
            checkedPath = status.Path;
            Where = status.Message;
            if (status.State is ConnectionStates.Current or ConnectionStates.Partial)
            {
                client = connect(Connection);
                if (client is IPairedConnectionPath path) path.ConnectionPathChanged += OnClientPathChanged;
            }
        }
        catch
        {
            state = ConnectionStates.Unavailable;
            throw;
        }
    }

    internal void Unavailable()
    {
        state = ConnectionStates.Unavailable;
        checkedPath = (client as IPairedConnectionPath)?.ConnectionPath ?? checkedPath;
        Dispose();
    }

    private void OnClientPathChanged(object? sender, EventArgs args) => PathChanged?.Invoke(this, args);

    public void Dispose()
    {
        if (client is IPairedConnectionPath path) path.ConnectionPathChanged -= OnClientPathChanged;
        (client as IDisposable)?.Dispose();
        client = null;
    }
}
