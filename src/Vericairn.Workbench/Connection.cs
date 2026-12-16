// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Http;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Workbench;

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
}

/// <summary>The production connection: discovers the daemon's endpoint file and connects to its local socket.</summary>
public sealed class DaemonConnection : IEstateConnection
{
    private VericairnClient? client;
    private readonly Func<string, DaemonEndpoint?> discover;
    private readonly Func<DaemonEndpoint, VericairnClient> connect;

    /// <summary>A connection for an estate root.</summary>
    public DaemonConnection(string root) : this(root, DaemonDiscovery.Discover, endpoint => new VericairnClient(endpoint))
    {
    }

    internal DaemonConnection(string root, Func<string, DaemonEndpoint?> discover, Func<DaemonEndpoint, VericairnClient> connect)
    {
        Root = root;
        this.discover = discover;
        this.connect = connect;
    }

    /// <inheritdoc />
    public string Root { get; }

    /// <inheritdoc />
    public IEstateApi? Api => client;

    /// <inheritdoc />
    public string Mode => client is null ? "unavailable" : "daemon";

    /// <inheritdoc />
    public string Where { get; private set; } = "no daemon answers for this estate";

    /// <inheritdoc />
    public void Refresh() => RefreshAsync().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        client?.Dispose();
        client = null;
        try
        {
            DaemonEndpoint? endpoint = discover(Root);
            if (endpoint is not null)
            {
                VericairnClient? probe = connect(endpoint);
                try
                {
                    HealthResponse health = await probe.HealthAsync(cancellationToken).ConfigureAwait(false);
                    Where = $"{endpoint.Kind} endpoint, process {endpoint.ProcessId}, since {endpoint.StartedAt}";
                    if (probe.DaemonVersionWarning is { } warning) Where += ". " + warning;
                    if (health.Api != ApiVersion.Current)
                    {
                        Where += $" The daemon serves API {health.Api}; this client requires API {ApiVersion.Current}.";
                        return;
                    }
                    client = probe;
                    probe = null;
                    return;
                }
                finally { probe?.Dispose(); }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException
            or ClientTimeoutException)
        {
            Where = exception.Message;
            return;
        }

        Where = "no daemon answers for this estate";
    }

    /// <inheritdoc />
    public void Dispose() => client?.Dispose();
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
