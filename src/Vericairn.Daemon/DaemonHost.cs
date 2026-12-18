// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Processes;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon;

/// <summary>How a daemon is started beyond its estate: the local-network profile, the custody of the runtime identity, the clock and the log.</summary>
public sealed record DaemonOptions
{
    // Local endpoint metadata for the CLI to verify the service action it just installed.
    internal string? ServiceInvocation { get; init; }

    internal DaemonLaunchReceipt? Launch { get; init; }

    // Stand-in for the local socket or named pipe in tests that exercise the host without a socket bind.
    internal (EndPoint Endpoint, IConnectionListenerFactory Factory)? LocalTransport { get; init; }
    internal Func<DaemonEndpoint, CancellationToken, Task<HealthResponse?>>? ProbeLocalOwner { get; init; }

    /// <summary>
    /// The address the local-network profile listens on. When null, the runtime settings beside the live store say, and the profile
    /// is off unless the operator configured an address there with 'vericairn runtime configure'.
    /// </summary>
    public IPEndPoint? LocalNetwork { get; init; }

    /// <summary>Where the runtime identity's key is made and held; the strongest custody this machine offers when null.</summary>
    public IDeviceKeyStore? IdentityStore { get; init; }

    internal Func<Uri, CancellationToken, Task<WebSocket>>? ConnectRelay { get; init; }

    internal Uri? RelayUrl { get; init; }
    internal string? McpGatewayDomain { get; init; }

    /// <summary>The clock that pairing codes and the certificate's schedule are judged by; the system's when null.</summary>
    public TimeProvider? Time { get; init; }

    /// <summary>Where the daemon says what it did (pairings, rotations, TLS handshake failures); nowhere when null.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>
    /// How many signed requests of one device the runtime remembers at once, each until it is stale: within that window a device's
    /// further requests are refused rather than any remembered signature forgotten.
    /// </summary>
    public int ReplayCapacity { get; init; } = 10_000;

    /// <summary>
    /// From 0.9.2 (MCP-03): whether the daemon serves network MCP at /mcp on its loopback and local-network listeners. When null,
    /// the runtime settings beside the live store say, and it is off unless the operator turned it on with 'vericairn runtime
    /// configure --mcp on'.
    /// </summary>
    public bool? Mcp { get; init; }

    /// <summary>From 0.9.2 (MCP-03): the origins a request to /mcp may name; when null, the runtime settings say, and none by default.</summary>
    public IReadOnlyList<string>? McpAllowedOrigins { get; init; }

    /// <summary>The separate OAuth listener, overriding its persisted settings when specified.</summary>
    public McpPublicEndpoint? PublicMcp { get; init; }

    /// <summary>The token device store override. With no override, the runtime selects the strongest unattended custody.</summary>
    internal IDeviceKeyStore? McpTokenStore { get; init; }

    internal Func<string, CancellationToken, Task<McpClientMetadata?>>? McpClientMetadata { get; init; }

    // Test fixtures can model multiple peers on one loopback address.
    internal Func<IPEndPoint?, IPAddress?>? McpPublicConnectionPeer { get; init; }

    // Test fixtures can exercise the real HTTP keep-alive timeout without waiting 30 seconds.
    internal TimeSpan McpPublicIdleTimeout { get; init; } = McpPublicConnections.IdleTimeout;

    /// <summary>How often the event journal derives what time changed while a reader listens (0.9.2); tests shorten it.</summary>
    internal TimeSpan EventTick { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>From 0.9.4 (ID-11): how often presence leases are swept for lapses; tests shorten it.</summary>
    internal TimeSpan PresenceTick { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The most events the journal keeps; tests lower it to reach the bound.</summary>
    internal int EventCapacity { get; init; } = 100_000;

    /// <summary>How soon after starting the daemon first reads declared security reports, so a daemon that was not running catches up.</summary>
    internal TimeSpan SecurityReportsFirstRead { get; init; } = TimeSpan.FromSeconds(30);

    // In-process hosts can run side by side with independent scratch homes in daemon tests.
    internal Func<IDisposable>? EnterRequestScope { get; init; }
}

/// <summary>
/// The daemon: one process owns one open estate and serves the versioned API over a local socket (a Unix domain socket, or a named
/// pipe on Windows), over loopback TLS pinned to the runtime certificate, and, when the operator configured an address, over the
/// local network with mutual TLS to paired devices. Clients never open the live store; they call this. The endpoints are published
/// in a small file beside the live store so that the CLI and the SDK on the same machine can find them.
/// </summary>
public sealed class DaemonHost : IAsyncDisposable
{
    /// <summary>The most connections admitted at once on each listener, including TLS handshakes.</summary>
    internal const int ConcurrentConnections = 32;

    private static readonly object LoopbackMarker = new();
    private static readonly object LocalSocketMarker = new();
    internal static readonly object LocalNetworkMarker = new();
    internal static readonly object RelayMarker = new();
    private static readonly object PublicMcpMarker = new();
    private static readonly object CertificateMarker = new();
    private static readonly object TlsEstablishedMarker = new();
    private static readonly TimeSpan ScheduleCheck = TimeSpan.FromHours(1);

    private readonly string endpointFile;
    private readonly string directory;
    private readonly DaemonOptions options;
    private readonly ConcurrentDictionary<string, ConnectionContext> open = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private readonly object rotation = new();
    private readonly CancellationTokenSource schedule = new();
    private string? launchSocketDirectory;
    private WebApplication? app;
    private WebApplication? publicMcpApp;
    private Task? scheduled;
    private Task? securityReports;
    private Task? deriving;
    private Task? leasing;
    private Task? sweeping;
    private Task? stopping;
    private Task? registration;
    private ListenOptions? loopbackListener;
    private ListenOptions? localNetworkListener;
    private X509Certificate2? publicMcpCertificate;
    private X509Certificate2Collection? publicMcpChain;
    private DateTimeOffset? publicMcpExpiresAt;
    private PublicMcpFailure? publicMcpFailure;
    private readonly McpPublicConnections publicConnections = new();

    internal DaemonHost(EstateService service, string endpointFile, string directory, DaemonOptions options, RuntimeCertificates? certificates, RuntimeIdentity? identity)
    {
        Service = service;
        this.endpointFile = endpointFile;
        this.directory = directory;
        this.options = options;
        Certificates = certificates;
        Identity = identity;
        Time = options.Time ?? TimeProvider.System;
        PublicLimits = new McpPublicLimitLog(Time, Log);
        Pairings = new PairingRegistry(Time, service.PairingAuthorityRefusal);
        Authenticator = new RequestAuthenticator(service, options.ReplayCapacity, () => Identity?.PublicKey, Time);
        Endpoint = new DaemonEndpoint(string.Empty, string.Empty, Environment.ProcessId, string.Empty, service.Root, ApiVersion.Current);
        Mcp = new McpEndpoint(this, options.Mcp == true, options.McpAllowedOrigins ?? []);
    }

    /// <summary>The service this daemon owns.</summary>
    public EstateService Service { get; }

    /// <summary>Where clients connect, as last published: a rotation publishes the new certificate's fingerprint.</summary>
    public DaemonEndpoint Endpoint { get; private set; }

    /// <summary>The runtime identity's public key (base64url SubjectPublicKeyInfo) that paired devices pin; null without the local-network profile.</summary>
    public string? IdentityPublicKey => Identity?.PublicKey;

    internal RuntimeCertificates? Certificates { get; }

    internal RuntimeIdentity? Identity { get; private set; }

    internal PairingRegistry Pairings { get; }

    internal RuntimeRelay? Relay { get; private set; }

    internal RequestAuthenticator Authenticator { get; }

    internal TimeProvider Time { get; }

    /// <summary>Network MCP at /mcp (MCP-03): served when the operator turned it on, on the loopback and local-network listeners.</summary>
    internal McpEndpoint Mcp { get; }

    internal McpOAuth? OAuth { get; private set; }

    internal McpPublicLimitLog PublicLimits { get; }

    /// <summary>The services of the running application, for the routes network MCP runs in this process.</summary>
    internal IServiceProvider Services => App.Services;

    /// <summary>The event streams and long polls held now, by device and in all.</summary>
    internal EventStreamSlots EventStreams { get; } = new();

    internal RemoteNoticeRate RemoteNoticeRate { get; } = new();

    /// <summary>Signalled when the daemon stops: event streams end, so stopping never waits on a client.</summary>
    internal CancellationToken Stopping => schedule.Token;

    /// <summary>A test's hook told when an event stream or long poll has opened and listens.</summary>
    internal Action? EventStreamOpened { get; set; }

    /// <summary>A test's hook between device authentication and the operation's write, outside the estate's gate.</summary>
    internal Action? BeforeDeviceWrite { get; set; }
    internal Action? ConnectionAccepted { get; set; }

    /// <summary>The endpoint file of an estate on this machine, beside its live store.</summary>
    public static string EndpointFilePath(string root) => DaemonDiscovery.EndpointFilePath(root);

    internal static DaemonEndpoint? DiscoverServiceAt(string file, string invocation)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement endpoint = document.RootElement;
            return endpoint.ValueKind == JsonValueKind.Object
                && endpoint.TryGetProperty(ServiceInstaller.ServiceInvocationProperty, out JsonElement published)
                && published.ValueKind == JsonValueKind.String && published.GetString() == invocation
                ? endpoint.Deserialize<DaemonEndpoint>(ProtocolJson.Options) : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The default local-socket endpoint for an estate on this machine, named by a hash of its live-store directory: a named pipe on
    /// Windows, otherwise a socket file in the user's runtime directory (XDG_RUNTIME_DIR, else TMPDIR, else /tmp/vericairn-user), which is
    /// short enough for a socket path on every platform and owner-only.
    /// </summary>
    public static string DefaultEndpoint(string root)
    {
        string directory = Path.GetDirectoryName(EndpointFilePath(root))!;
        string name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(directory)))[..24];
        if (OperatingSystem.IsWindows())
        {
            return "vericairn-" + name;
        }

        return Path.Combine(SocketDirectory(), name[..16] + ".sock");
    }

    /// <summary>
    /// The user's private runtime directory for socket files. A directory this user owns with a wider mode is restricted to 0700 through
    /// the descriptor that verified its owner; a linked directory, or one owned by another user, is refused.
    /// </summary>
    public static string SocketDirectory()
    {
        string? xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string? tmp = Environment.GetEnvironmentVariable("TMPDIR");
        string[] candidates =
        [
            string.IsNullOrWhiteSpace(xdg) ? string.Empty : Path.Combine(xdg, "vericairn"),
            string.IsNullOrWhiteSpace(tmp) ? string.Empty : Path.Combine(tmp, "vericairn"),
            Path.Combine("/tmp", "vericairn-" + Environment.UserName),
        ];
        foreach (string candidate in candidates.Where(c => c.Length > 0 && Encoding.UTF8.GetByteCount(c) <= 80))
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(candidate);
            else
            {
                using var directory = RegularFileHandle.OpenPrivateDirectory(candidate, create: true, tighten: true);
            }

            return candidate;
        }

        throw new InvalidOperationException("No runtime directory short enough for a socket path is available; set XDG_RUNTIME_DIR or TMPDIR.");
    }

    private static Socket BindLaunchSocket(UnixDomainSocketEndPoint endpoint, string runtimeDirectory,
        string socketDirectory, DaemonLaunchReceipt launch)
    {
        using var sockets = RegularFileHandle.OpenPrivateDirectory(socketDirectory);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new LaunchSocketEndPoint(endpoint));
            launch.RecordBoundSocket(runtimeDirectory, sockets);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    // Socket.Dispose unlinks the pathname when Bind receives a UnixDomainSocketEndPoint. The launch owns
    // unlinking here so stopping the listener also uses the same type and identity checks as stale cleanup.
    private sealed class LaunchSocketEndPoint(UnixDomainSocketEndPoint endpoint) : EndPoint
    {
        public override AddressFamily AddressFamily => endpoint.AddressFamily;
        public override SocketAddress Serialize() => endpoint.Serialize();
        public override EndPoint Create(SocketAddress socketAddress) => endpoint.Create(socketAddress);
        public override string ToString() => endpoint.ToString();
    }

    /// <summary>Reads the endpoint file of an estate, or null when no daemon has published one.</summary>
    public static DaemonEndpoint? Discover(string root) => DaemonDiscovery.Discover(root);

    /// <summary>
    /// Starts a daemon for the estate at a root, publishes the endpoint file, and serves loopback TLS unless told not to. The
    /// local-network profile is served only at an address the options or the operator's runtime settings name; by default nothing
    /// listens beyond the local socket and loopback.
    /// </summary>
    public static async Task<DaemonHost> StartAsync(string root, string? endpoint = null, bool loopback = true, DaemonOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        root = Path.GetFullPath(root);
        options ??= new DaemonOptions();
        if (options.ServiceInvocation is not null)
        {
            await LocalRuntimeOwner.VerifyServiceStartAsync(root, options.ProbeLocalOwner, cancellationToken).ConfigureAwait(false);
        }
        else if (Discover(root) is { } existing && VericairnClient.IsAlive(existing))
        {
            throw new InvalidOperationException($"Daemon {existing.ProcessId} already serves {root}; one process owns an estate's live state. Stop it with 'vericairn runtime stop' first.");
        }

        EstateService service = EstateService.Open(root);
        string address = endpoint ?? options.LocalTransport?.Endpoint.ToString() ?? DefaultEndpoint(root);
        string file = EndpointFilePath(root);
        string directory = Path.GetDirectoryName(file)!;

        // The live store's directory holds the runtime's certificate and key, its identity and settings, and the local-network ledger.
        RuntimeCertificate.OwnerOnly(directory);

        // A write a paired device asked for whose outcome the last runtime never kept is closed now, with what it may have produced.
        int interrupted = new LocalNetworkLedger(directory).Reconcile(Records.Model.RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), service.WrittenSince);
        if (interrupted > 0)
        {
            options.Log?.Invoke($"{interrupted} local-network write(s) had no outcome kept when the last runtime stopped; kept as interrupted");
        }
        bool pipe = OperatingSystem.IsWindows();
        string kind = pipe ? "pipe" : "unix";
        string? launchAddress = options.Launch is { } launch
            ? DaemonLaunchReceipt.LaunchAddress(kind, address, launch.InstanceId) : null;
        if (options.Launch is { } receipt && (launchAddress is null || receipt.SocketPath != (pipe ? null : launchAddress)))
        {
            service.Dispose();
            throw new InvalidOperationException("The launch receipt does not match the daemon's local listener.");
        }

        // This daemon binds its own Unix listeners unless a test supplies the transport. Nothing at the estate's address is removed
        // here: the binding takes a free address, moves aside only a socket that refuses connections, and refuses anything else.
        string? launchSocketDirectory = !pipe && options.LocalTransport is null ? Path.GetDirectoryName(address) : null;
        DaemonLaunchReceipt.ReclaimStale(directory, launchSocketDirectory, options.Log);

        RuntimeCertificates? certificates = null;
        RuntimeIdentity? identity = null;
        IPEndPoint? localNetwork;
        RuntimeSettings settings;
        Uri? relayUrl;
        string? gatewayDomain;
        int? gatewayAcme;
        McpPublicEndpoint? publicMcp;
        try
        {
            settings = RuntimeSettings.Load(directory);
            localNetwork = options.LocalNetwork ?? settings.LocalNetworkEndPoint();
            relayUrl = options.RelayUrl ?? (settings.Relay is null ? null : new Uri(settings.Relay));
            bool paired = localNetwork is not null || relayUrl is not null;
            identity = paired ? RuntimeIdentity.LoadOrCreate(directory, options.IdentityStore, options.Log) : null;
            bool mcpEnabled = options.Mcp ?? settings.Mcp;
            gatewayDomain = mcpEnabled ? options.McpGatewayDomain ?? settings.McpGatewayDomain : null;
            gatewayAcme = gatewayDomain is null ? null : settings.McpGatewayAcmePort;
            if (gatewayDomain is not null && (relayUrl is null || !RelayProtocol.IsGatewayDomain(gatewayDomain)))
            {
                throw new InvalidOperationException("The MCP gateway requires a configured relay and a DNS domain.");
            }

            publicMcp = mcpEnabled && gatewayAcme is null ? options.PublicMcp ?? settings.PublicEndpoint : null;
            certificates = loopback || paired ? new RuntimeCertificates(directory) : null;
        }
        catch
        {
            certificates?.Dispose();
            service.Dispose();
            throw;
        }

        service.DesktopHandoffNode = identity?.Fingerprint;
        service.ChangeLog = options.Log;
        var host = new DaemonHost(service, file, directory, options with
        {
            Mcp = options.Mcp ?? settings.Mcp,
            McpAllowedOrigins = options.McpAllowedOrigins ?? settings.AllowedOrigins,
        }, certificates, identity) { launchSocketDirectory = launchSocketDirectory };
        try
        {
            // The event journal is machine state beside the live store, in the directory just made owner-only.
            service.EnableEvents(directory, host.Time, options.EventCapacity, EventJournal.DefaultRetention, options.Log);
            host.Relay = relayUrl is null ? null : new RuntimeRelay(directory, relayUrl, service, host.Time, host.Log, options.ConnectRelay,
                gatewayDomain, gatewayAcme);
            if (publicMcp is not null && host.Relay is { GatewayName: { } gatewayName } gatewayRelay
                && host.TryConfigurePublicMcp(publicMcp, gatewayName))
            {
                gatewayRelay.EnableGatewayMcp();
            }
        }
        catch
        {
            host.Relay?.Dispose();
            host.DisposePublicMcpCertificate();
            certificates?.Dispose();
            service.Dispose();
            throw;
        }

        WebApplicationBuilder builder = host.CreateApplicationBuilder();
        if (launchSocketDirectory is not null)
        {
            builder.WebHost.UseSockets(sockets => sockets.CreateBoundListenSocket = endpoint => endpoint switch
            {
                UnixDomainSocketEndPoint unix when unix.ToString() == address =>
                    LocalSocketBinding.Bind(address, moveStaleAside: true, options.Log),
                UnixDomainSocketEndPoint unix when launchAddress is not null && options.Launch is { } socketLaunch && unix.ToString() == launchAddress =>
                    BindLaunchSocket(unix, directory, launchSocketDirectory, socketLaunch),
                _ => SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint),
            });
        }
        if (options.LocalTransport is { } localTransport)
            builder.Services.AddSingleton(localTransport.Factory);
        if (host.Relay is { } relay)
        {
            builder.Services.AddSingleton<IConnectionListenerFactory>(relay.Listener);
        }
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            if (options.LocalTransport is { } transport)
            {
                kestrel.Listen(transport.Endpoint, listen => listen.Use(MarkLocalSocket));
            }
            else if (pipe)
            {
                // Kestrel's named-pipe transport creates the pipe with CurrentUserOnly, its default, and no PipeSecurity: the pipe's
                // access list allows only the owner of this process's token, the user that started the daemon (for an elevated
                // process, the owner Windows gives it, by default the Administrators group). A Windows test reads that list.
                kestrel.ListenNamedPipe(address, listen => listen.Use(MarkLocalSocket));
            }
            else
            {
                kestrel.ListenUnixSocket(address, listen => listen.Use(MarkLocalSocket));
            }

            if (launchAddress is not null)
            {
                if (pipe) kestrel.ListenNamedPipe(launchAddress, listen => listen.Use(MarkLocalSocket));
                else kestrel.ListenUnixSocket(launchAddress, listen => listen.Use(MarkLocalSocket));
            }

            if (certificates is not null && loopback)
            {
                kestrel.Listen(IPAddress.Loopback, 0, listen =>
                {
                    host.loopbackListener = listen;

                    // Tracked from the moment the connection is accepted, before TLS, so a compromise also closes handshakes under way.
                    listen.Use(host.Track(LoopbackMarker));
                    listen.UseHttps(new HttpsConnectionAdapterOptions
                    {
                        ServerCertificateSelector = host.SelectCertificate,
                        SslProtocols = TlsScreenStream.Protocols,
                    });
                    listen.Use(TlsEstablished);
                });
            }

            if (localNetwork is not null)
            {
                kestrel.Listen(localNetwork, listen =>
                {
                    host.localNetworkListener = listen;
                    ConfigurePaired(listen, LocalNetworkMarker);
                });
            }

            if (host.Relay is { } registration)
            {
                kestrel.Listen(registration.Listener.EndPoint, listen => ConfigurePaired(listen, RelayMarker));
            }

            void ConfigurePaired(ListenOptions listen, object marker)
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.Use(host.Track(marker));

                // A client certificate is read for what its device's key signed, never by building its chain: nothing it names, no
                // issuer, OCSP or CRL address, is fetched, so no client, paired or not, makes the runtime reach anywhere. A platform's
                // TLS may evaluate a client certificate before any policy applies (macOS's asks its trust service, which fetches), so
                // the listener speaks TLS 1.2 only, where the certificate travels in the clear, and the screen refuses one that names
                // an address before the platform's TLS reads it. The chain policy stays as well.
                listen.Use(host.Screen);
                listen.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificateSelector = host.SelectCertificate,
                    SslProtocols = TlsScreenStream.Protocols,
                    ClientCertificateMode = marker == RelayMarker ? ClientCertificateMode.RequireCertificate : ClientCertificateMode.AllowCertificate,
                    ClientCertificateValidation = (_, _, _) => true,
                    CheckCertificateRevocation = false,
                    OnAuthenticate = (connection, tls) =>
                    {
                        // A renegotiation would carry a new certificate inside the encrypted channel, out of the screen's sight.
                        tls.AllowRenegotiation = false;
                        tls.AllowTlsResume = false;
                        tls.CipherSuitesPolicy = TlsScreenStream.CipherSuites;
                        tls.CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };
                    },
                });
                if (marker == RelayMarker)
                {
                    // Kestrel owns the handshake's validation callback, so a relayed connection's certificate is judged as soon as the
                    // handshake completes and before anything is read from it: only the certificate the ticketed device's key signed.
                    listen.Use(next => async connection =>
                    {
                        X509Certificate2? peer = connection.Features.Get<ITlsConnectionFeature>()?.ClientCertificate;
                        if (peer is null || !connection.Items.TryGetValue(RelayListener.TicketDevice, out object? named) || named is not string device
                            || !host.Relay!.PermitsCertificate(device, peer))
                        {
                            connection.Abort(new ConnectionAbortedException("The relayed device did not present its paired certificate."));
                            return;
                        }

                        await next(connection).ConfigureAwait(false);
                    });
                }

                listen.Use(TlsEstablished);
            }
        });
        WebApplication app = builder.Build();
        host.app = app;
        app.Use(host.HandleRequestAsync);
        // Network MCP (MCP-03) is served once its request is authenticated; it runs each tool's operation through the routes below.
        app.Use(host.Mcp.InvokeAsync);
        app.Use(host.ServeRelayTicketAsync);
        // Every route is reached through one group, whose filter holds a device-signed request to its device's principal once bound.
        RouteGroupBuilder routes = app.MapGroup(string.Empty);
        routes.AddEndpointFilter(new RequestScope(service, new LocalNetworkLedger(directory), host.Log, () => host.BeforeDeviceWrite?.Invoke()));
        string serverObserverFallback = Guid.NewGuid().ToString("N");
        ApiRoutes.Map(routes, service, () => _ = Task.Run(host.StopAsync), () =>
            new RevocationObserver("server", service.RevocationJournalIdentity ?? serverObserverFallback, "write-served",
                RecordParser.FormatTimestamp(host.Time.GetUtcNow())));
        DaemonRoutes.Map(routes, host);
        EventRoutes.Map(routes, host);
        try
        {
            host.Authenticator.StartAccepting();
            // The binding restricts the estate's Unix socket to its owner before the socket takes its address.
            await app.StartAsync(cancellationToken).ConfigureAwait(false);

            if (host.Relay?.GatewayListener is { } gateway)
            {
                await host.StartPublicMcpHostAsync(gateway.EndPoint, gateway, cancellationToken).ConfigureAwait(false);
            }
            else if (publicMcp is not null && host.Relay?.GatewayName is null)
            {
                await host.StartPublicMcpAsync(publicMcp, cancellationToken).ConfigureAwait(false);
            }

            // Request times have whole-second precision. Keep the exact cutoff, and publish readiness only when a freshly
            // signed request can meet it, including after a restart in the same second as the previous instance's last request.
            TimeSpan signingDelay = host.Authenticator.FirstSigningTime - host.Time.GetUtcNow();
            if (signingDelay > TimeSpan.Zero)
            {
                await Task.Delay(signingDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (host.publicMcpApp is not null)
                await host.publicMcpApp.DisposeAsync().ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            options.Launch?.RemoveArtifacts(directory, launchSocketDirectory, host.Log);
            host.DisposePublicMcpCertificate();
            certificates?.Dispose();
            service.Dispose();
            host.schedule.Dispose();
            host.Relay?.Dispose();
            throw;
        }

        LoopbackEndpoint? loopbackEndpoint = host.loopbackListener?.IPEndPoint is IPEndPoint bound
            ? new LoopbackEndpoint(IPAddress.Loopback.ToString(), bound.Port, certificates!.Fingerprint)
            : null;
        LocalNetworkEndpoint? localNetworkEndpoint = host.localNetworkListener?.IPEndPoint is IPEndPoint served
            ? new LocalNetworkEndpoint(served.Address.ToString(), served.Port, identity!.Fingerprint)
            : null;
        host.Publish(new DaemonEndpoint(kind, address, Environment.ProcessId, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), root, ApiVersion.Current, loopbackEndpoint, localNetworkEndpoint)
        {
            Mcp = host.Mcp.Enabled && (loopbackEndpoint is not null || localNetworkEndpoint is not null) ? McpEndpoint.Path : null,
            McpGateway = host.Relay?.GatewayName,
            PublicMcp = host.OAuth is not null && host.publicMcpExpiresAt is DateTimeOffset expires
                ? new PublicMcpEndpoint(host.OAuth.Resource, RecordParser.FormatTimestamp(expires)) : null,
            PublicMcpFailure = host.publicMcpFailure,
            VericairnHome = VericairnHome.Path(),
        });
        if (certificates is not null)
        {
            host.scheduled = Task.Run(() => host.RunScheduleAsync(host.schedule.Token), CancellationToken.None);
        }

        if (host.Relay is { } configuredRelay)
        {
            host.registration = configuredRelay.RunAsync(host.schedule.Token);
        }

        host.deriving = Task.Run(() => service.RunEventDerivationAsync(options.EventTick, host.Log, host.schedule.Token), CancellationToken.None);
        host.leasing = Task.Run(() => service.RunPresenceSweepAsync(options.PresenceTick, host.Log, host.schedule.Token), CancellationToken.None);
        host.securityReports = Task.Run(() => host.RunSecurityReportsAsync(host.schedule.Token), CancellationToken.None);
        if (host.Mcp.Enabled)
        {
            host.sweeping = Task.Run(() => host.SweepMcpAsync(host.schedule.Token), CancellationToken.None);
        }

        return host;
    }

    /// <summary>The routes the running daemon maps, as method and pattern; the contract test compares them with the OpenAPI document.</summary>
    public IReadOnlyList<(string Method, string Path)> MappedRoutes()
    {
        var routes = new List<(string Method, string Path)>();
        foreach (RouteEndpoint endpoint in App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            string path = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            foreach (string method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                routes.Add((method, path));
            }
        }

        return routes;
    }

    /// <summary>The route endpoints the daemon maps, which network MCP runs its tools' operations through.</summary>
    internal IEnumerable<RouteEndpoint> RouteEndpoints() => App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    /// <summary>Every address the daemon listens on, as the local and public servers report them.</summary>
    public IReadOnlyList<string> Addresses() =>
        [.. AddressesOf(App), .. AddressesOf(publicMcpApp)];

    private static IEnumerable<string> AddressesOf(WebApplication? application) =>
        application?.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];

    /// <summary>
    /// Replaces the runtime certificate now. Paired devices keep working, since they pin the runtime identity, which signs the new
    /// certificate's fingerprint; loopback clients read it from the endpoint file. For a compromise every open connection is closed
    /// too, and with <paramref name="identity"/> the runtime identity is replaced as well, after which every paired device pairs again.
    /// </summary>
    public CertificateRotated RotateCertificate(bool compromised = false, string? reason = null, bool identity = false) => RotateCertificate(compromised, reason, identity, keep: null);

    /// <summary>Replaces the certificate when it expires within <see cref="RuntimeCertificate.RenewBefore"/> of a moment: the schedule a running daemon keeps.</summary>
    public bool RotateIfDue(DateTimeOffset now)
    {
        if (Certificates is null || !RuntimeCertificate.IsDue(Certificates.Current, now))
        {
            return false;
        }

        RotateCertificate(compromised: false, reason: "on schedule, before it expires", identity: false, keep: null);
        return true;
    }

    /// <summary>Waits until the daemon is asked to stop.</summary>
    public Task WaitForShutdownAsync(CancellationToken cancellationToken = default) => App.WaitForShutdownAsync(cancellationToken);

    /// <summary>Stops serving, removes the endpoint file and the socket, and closes the estate; safe to call more than once.</summary>
    public Task StopAsync()
    {
        lock (gate)
        {
            stopping ??= Task.Run(StopCoreAsync);
            return stopping;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (publicMcpApp is not null)
            await publicMcpApp.DisposeAsync().ConfigureAwait(false);
        if (app is not null)
            await app.DisposeAsync().ConfigureAwait(false);
        Certificates?.Dispose();
        DisposePublicMcpCertificate();
        schedule.Dispose();
    }

    private static void DisposeChain(X509Certificate2Collection? chain)
    {
        if (chain is null) return;
        foreach (X509Certificate2 certificate in chain) certificate.Dispose();
    }

    internal CertificateRotated RotateCertificate(bool compromised, string? reason, bool identity, string? keep)
    {
        lock (rotation)
        {
            if (Certificates is null)
            {
                throw new InvalidOperationException("This daemon serves no TLS profile, so it presents no certificate to rotate.");
            }

            if (identity && Identity is null)
            {
                throw new InvalidOperationException("This daemon serves no local-network profile, so it has no identity to replace.");
            }

            (string previous, X509Certificate2 next) = Certificates.Rotate();
            if (identity)
            {
                Identity = Identity!.Replace(directory, options.IdentityStore);
            }

            string fingerprint = RuntimeCertificate.Fingerprint(next);
            DaemonEndpoint published = Endpoint;
            Publish(published with
            {
                Loopback = published.Loopback is null ? null : published.Loopback with { Certificate = fingerprint },
                LocalNetwork = published.LocalNetwork is null || Identity is null ? published.LocalNetwork : published.LocalNetwork with { Identity = Identity.Fingerprint },
            });

            // After a compromise nothing continues on a connection that began under the old certificate: every client connects
            // again, sees the new certificate and, on the local network, has the runtime identity prove it.
            bool close = compromised || identity;
            int closed = 0;
            if (close)
            {
                foreach ((string id, ConnectionContext connection) in open)
                {
                    if (id != keep)
                    {
                        connection.Abort(new ConnectionAbortedException("The runtime certificate was replaced after a compromise."));
                        closed++;
                    }
                }
            }

            options.Log?.Invoke($"runtime certificate {previous} replaced by {fingerprint}{(close ? $" after a compromise; {closed} open connections closed" : string.Empty)}{(identity ? $"; runtime identity replaced by {Identity!.Fingerprint}, and every paired device pairs again" : string.Empty)}{(string.IsNullOrWhiteSpace(reason) ? string.Empty : ": " + reason)}");
            return new CertificateRotated(fingerprint, previous, RecordParser.FormatTimestamp(new DateTimeOffset(next.NotAfter.ToUniversalTime())), close, closed, identity ? Identity!.Fingerprint : null);
        }
    }

    internal static bool OnPublicMcp(HttpContext context) => context.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(PublicMcpMarker) == true;

    /// <summary>Whether a request came over the local-network profile.</summary>
    internal static bool OnLocalNetwork(HttpContext context) => context.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(LocalNetworkMarker) == true;

    internal static bool OnRelay(HttpContext context) => context.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(RelayMarker) == true;

    private async Task ServeRelayTicketAsync(HttpContext context, RequestDelegate next)
    {
        if (!HttpMethods.IsGet(context.Request.Method) || context.Request.Path != RelayProtocol.TicketPath)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (context.Items[RequestAuthenticator.DeviceItem] is not AuthenticatedDevice device || Relay?.Issue(device.Identity) is not RelayRoute route)
        {
            await WriteProblemAsync(context, StatusCodes.Status404NotFound, new Problem("unavailable", "No relay ticket is available for this connection.", []), close: true).ConfigureAwait(false);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsJsonAsync(route, ProtocolJson.Options, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Whether a request came over a profile whose requests are device-signed: loopback or the local network, never the local socket.</summary>
    internal static bool OnSignedProfile(HttpContext context) =>
        context.Features.Get<IConnectionItemsFeature>()?.Items is { } items && (items.ContainsKey(LoopbackMarker) || items.ContainsKey(LocalNetworkMarker) || items.ContainsKey(RelayMarker));

    /// <summary>The fingerprint of the certificate the runtime presented on a request's connection; the current one for a connection without TLS.</summary>
    internal string CertificateOf(HttpContext context) =>
        context.Features.Get<IConnectionItemsFeature>()?.Items.TryGetValue(CertificateMarker, out object? presented) == true && presented is X509Certificate2 certificate
            ? RuntimeCertificate.Fingerprint(certificate)
            : Certificates?.Fingerprint ?? string.Empty;

    /// <summary>Proves a network connection's current runtime certificate to the client certificate that asked.</summary>
    internal RuntimeIdentityProof? ProveIdentity(HttpContext context, string nonce)
    {
        string certificate = CertificateOf(context);
        return Identity is { } identity && context.Connection.ClientCertificate is { } client && certificate == Certificates?.Fingerprint
            ? identity.Prove(Service.Session.Manifest.Estate, certificate, RuntimeIdentityScheme.CertificateFingerprint(client.RawData), nonce)
            : null;
    }

    internal void Log(string message) => options.Log?.Invoke(message);

    /// <summary>Answers with a problem whose length is stated, so a client reading the raw exchange knows where it ends.</summary>
    internal static async Task WriteProblemAsync(HttpContext context, int status, Problem problem, bool close = false)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(problem, ProtocolJson.Options);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength = payload.Length;
        if (close)
        {
            context.Response.Headers.Connection = "close";
        }

        await context.Response.Body.WriteAsync(payload).ConfigureAwait(false);
    }

    private WebApplication App => app ?? throw new InvalidOperationException("The daemon has not started.");

    internal async Task HandleRequestAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Features.Get<IConnectionItemsFeature>()?.Items.TryGetValue(PublicMcpMarker, out object? state) == true
            && state is McpPublicConnections.Connection connection && !ServePublicRequest(context, connection))
        {
            await ClosePublicRefusalAsync(context).ConfigureAwait(false);
            return;
        }

        using IDisposable? scope = options.EnterRequestScope?.Invoke();
        await HandleRequestBoundaryAsync(context, request => AuthenticateAsync(request, next), Mcp.Serves(context), Time).ConfigureAwait(false);
    }

    private bool ServePublicRequest(HttpContext context, McpPublicConnections.Connection connection)
    {
        connection.CountRequest(context);
        McpPublicAdmission admission = publicConnections.StartRequest(connection, out McpPublicUsage usage);
        if (admission != McpPublicAdmission.Normal)
        {
            bool peerLimited = admission == McpPublicAdmission.SoftPeer;
            PublicLimits.Write(peerLimited ? "peer-connections" : "total-connections", connection.Peer, usage.Peer, usage.Total);
            context.Response.Headers.Connection = "close";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.RetryAfter = McpPublicConnections.RetryAfter;
            context.Response.ContentLength = 0;
            context.Response.StatusCode = peerLimited
                ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable;
            return false;
        }

        return true;
    }

    private async Task ClosePublicRefusalAsync(HttpContext context)
    {
        await context.Response.CompleteAsync().ConfigureAwait(false);
        // Send TLS close_notify before waiting for a client that may be waiting for the refusal.
        if (context.Features.Get<ISslStreamFeature>() is { } tls)
        {
            try { await tls.SslStream.ShutdownAsync().ConfigureAwait(false); }
            catch (IOException) { /* The peer has already closed. */ }
        }

        if (context.Features.Get<IConnectionTransportFeature>()?.Transport.Input is { } input)
        {
            // Discard unparsed bytes from the closing connection. Completing the input also stops Kestrel
            // from trying to read the advertised request body after this bounded drain.
            await DrainRefusedBodyAsync(input, RefusedBodyLimit, TimeSpan.FromSeconds(1), Time, context.RequestAborted).ConfigureAwait(false);
            await input.CompleteAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Holds every HTTP refusal to one completion and bounded discard, including binding errors and size limits. Kestrel's own
    /// body limit poisons its reader on overflow, so enforce the same limit through a non-owning wrapper and keep its reader for
    /// cleanup. Authentication and JSON binding never receive bytes beyond the limit.
    /// </summary>
    internal static async Task HandleRequestBoundaryAsync(HttpContext context, RequestDelegate next, bool networkMcp, TimeProvider time)
    {
        PipeReader body = context.Request.BodyReader;
        IHttpMaxRequestBodySizeFeature? size = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        long? maximum = size?.MaxRequestBodySize;
        if (RequestAuthenticator.PairingRoutes.Contains(RequestAuthenticator.Operation(context)))
        {
            maximum = Math.Min(maximum ?? long.MaxValue, RequestAuthenticator.PairingBodyLimit);
        }
        else if (context.Connection.LocalIpAddress is not null
            || context.Features.Get<IConnectionItemsFeature>()?.Items is { } items && (items.ContainsKey(LoopbackMarker) || items.ContainsKey(LocalNetworkMarker) || items.ContainsKey(RelayMarker)))
        {
            maximum = Math.Min(maximum ?? long.MaxValue, RequestAuthenticator.SignedBodyLimit);
        }

        // A network MCP message is smaller still (MCP-03): one JSON-RPC message, refused beyond its limit before authentication.
        if (OnPublicMcp(context) && !context.Request.Path.Equals(McpEndpoint.Path, StringComparison.Ordinal))
        {
            maximum = Math.Min(maximum ?? long.MaxValue, McpOAuth.BodyLimit);
        }
        else if (networkMcp)
        {
            maximum = Math.Min(maximum ?? long.MaxValue, McpEndpoint.BodyLimit);
        }

        if (size is { IsReadOnly: false })
        {
            size.MaxRequestBodySize = null;
        }

        var limited = new LimitedBodyReader(body, maximum ?? long.MaxValue);
        bool hasBody = context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody ?? true;
        context.Request.Body = limited.AsStream(leaveOpen: true);
        context.Features.Set<IRequestBodyPipeFeature>(limited);

        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode >= 400 && hasBody && !limited.IsFullyRead)
            {
                context.Response.Headers.Connection = "close";
            }

            return Task.CompletedTask;
        });
        try
        {
            if (context.Request.ContentLength is long length && maximum is long bound && length > bound
                && (!OnPublicMcp(context) || McpOAuth.ServesPath(context.Request.Path.Value)))
            {
                await WriteProblemAsync(context, StatusCodes.Status413PayloadTooLarge, new Problem("refused", $"The request body exceeds its limit of {bound} bytes.", []), close: true).ConfigureAwait(false);
            }
            else
            {
                await next(context).ConfigureAwait(false);
            }
        }
        catch (EstatePathRefusedException exception) when (!context.Response.HasStarted)
        {
            await WriteProblemAsync(context, StatusCodes.Status409Conflict, new Problem("refused", exception.Message, []), close: true).ConfigureAwait(false);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException exception) when (!context.Response.HasStarted)
        {
            await WriteProblemAsync(context, exception.StatusCode, new Problem("refused", exception.Message, []), close: true).ConfigureAwait(false);
        }

        if (context.Response.StatusCode >= 400)
        {
            await CompleteRefusalAsync(context, body, time).ConfigureAwait(false);
        }
    }

    /// <summary>Authenticates every request by the profile it came over: device-signed on loopback; on the local network a paired device by its certificate and its signature; the local socket by operating-system identity.</summary>
    private async Task AuthenticateAsync(HttpContext context, RequestDelegate next)
    {
        if (OnPublicMcp(context))
        {
            if (!PublicMcpCertificateCurrent)
            {
                await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable,
                    new Problem("unavailable", "The public MCP certificate has expired.", []), close: true).ConfigureAwait(false);
            }
            else if (OAuth is not null)
            {
                await OAuth.InvokeAsync(context, request => Mcp.InvokeAsync(request, _ => Task.CompletedTask)).ConfigureAwait(false);
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }

            return;
        }

        // Network MCP's Host and Origin are judged before anything is authenticated, so a rebinding page runs nothing (MCP-03).
        if (Mcp.Screen(context) is (int status, Problem screened))
        {
            await WriteProblemAsync(context, status, screened, close: true).ConfigureAwait(false);
            return;
        }

        IDictionary<object, object?>? items = context.Features.Get<IConnectionItemsFeature>()?.Items;
        bool localNetwork = items?.ContainsKey(LocalNetworkMarker) == true;
        bool localSocket = OverLocalSocket(items);
        // These explicit Workbench observations require the opening person's device, even on the same-user socket.
        bool signedHandoff = localSocket && RequestAuthenticator.Operation(context) is
            "POST /v1/handoff/desktop/open" or "POST /v1/handoff/desktop/remove";
        bool viaRelay = items?.ContainsKey(RelayMarker) == true;
        Problem? denied = viaRelay
            ? await Authenticator.VerifyLocalNetworkAsync(context, RequestAuthenticator.RelayProfile, items![RelayListener.TicketDevice] as string).ConfigureAwait(false)
            : localNetwork
                ? await Authenticator.VerifyLocalNetworkAsync(context).ConfigureAwait(false)
            : signedHandoff || items?.ContainsKey(LoopbackMarker) == true || context.Connection.LocalIpAddress is not null
                ? await Authenticator.VerifyAsync(context, signedHandoff
                    ? "Use your admitted Workbench device on this desktop to open or remove this handoff."
                    : null).ConfigureAwait(false)
                : null;
        if (denied is not null)
        {
            if (Mcp.Enabled && context.Request.Headers[RequestSigning.DeviceHeader].ToString() is { Length: > 0 } named && Mcp.Sessions.TakeDeviceSweep(named))
            {
                // The device a refused request names, on any route, may hold network MCP sessions: if the records say it no longer
                // stands, they end now, streams included. A device that stands keeps them, whoever named it, and its sessions are
                // swept this way at most once in a few seconds.
                Mcp.Sessions.Sweep(Service, named);
            }

            // The client can trust this refusal only after verifying that this TLS connection reached its pinned runtime.
            if ((localNetwork || viaRelay) && RequestAuthenticator.Operation(context) == RequestAuthenticator.ProofRoute)
            {
                string? nonce = context.Request.Query["nonce"];
                string? ticketDevice = viaRelay ? items![RelayListener.TicketDevice] as string : null;
                if (PairingProtocol.IsNonce(nonce) && Authenticator.TakeIdentityProof(context, ticketDevice)
                    && ProveIdentity(context, nonce!) is { } proof)
                {
                    context.Response.Headers[RuntimeIdentityScheme.RefusalProofHeader] = proof.Signature;
                }
            }

            bool retryClockProof = context.Items.ContainsKey(RequestAuthenticator.RetryClockProofItem)
                && (!viaRelay || context.Response.Headers.ContainsKey(RuntimeIdentityScheme.RefusalProofHeader));
            await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, denied, close: !retryClockProof).ConfigureAwait(false);
            return;
        }

        // From 0.9.4 (ID-16) a request over the local socket or named pipe, and only one, is named the local-socket profile, on which a
        // presence session may open; the profile is named positively, from the listener that accepted the connection.
        if (localSocket)
        {
            using IDisposable profile = Service.ForLocalSocketRequest();
            await next(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    /// <summary>Whether a connection was accepted by the daemon's local socket or named pipe listener, and by no other.</summary>
    internal static bool IsLocalSocketRequest(HttpContext context) => OverLocalSocket(context.Features.Get<IConnectionItemsFeature>()?.Items);

    /// <summary>Whether the listener marked this connection as the local socket or named pipe.</summary>
    internal static bool OverLocalSocket(IDictionary<object, object?>? items) =>
        items?.ContainsKey(LocalSocketMarker) == true && !items.ContainsKey(LoopbackMarker) && !items.ContainsKey(LocalNetworkMarker) && !items.ContainsKey(RelayMarker) && !items.ContainsKey(PublicMcpMarker);

    // The local socket's and named pipe's listener names each connection it accepts.
    private static ConnectionDelegate MarkLocalSocket(ConnectionDelegate next) => connection =>
    {
        connection.Items[LocalSocketMarker] = true;
        return next(connection);
    };

    /// <summary>Completes any HTTP refusal before discarding its unread transport bytes, without parsing or binding them.</summary>
    internal static async Task CompleteRefusalAsync(HttpContext context, PipeReader body, TimeProvider? clock = null)
    {
        await context.Response.CompleteAsync().ConfigureAwait(false);
        await DrainRefusedBodyAsync(body, RefusedBodyLimit, TimeSpan.FromSeconds(10), clock ?? TimeProvider.System, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>The most unread bytes discarded after a refusal, independently of its parsing or request-size limit.</summary>
    internal const long RefusedBodyLimit = 64 * 1024;

    /// <summary>Discards a refused body's remainder within byte and time limits, leaving the response and transport live.</summary>
    internal static Task<long> DrainRefusedBodyAsync(PipeReader reader, long maximum, TimeSpan limit, CancellationToken aborted) =>
        DrainRefusedBodyAsync(reader, maximum, limit, TimeProvider.System, aborted);

    internal static async Task<long> DrainRefusedBodyAsync(PipeReader reader, long maximum, TimeSpan limit, TimeProvider clock, CancellationToken aborted)
    {
        long consumed = 0;
        using var timeout = new CancellationTokenSource(limit, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(aborted, timeout.Token);
        // As in authentication, cancelling the pipe's pending read preserves TLS; cancelling a stream read need not.
        using CancellationTokenRegistration pending = deadline.Token.Register(reader.CancelPendingRead);
        try
        {
            while (consumed < maximum && !deadline.IsCancellationRequested)
            {
                ReadResult read = await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false);
                long take = Math.Min(read.Buffer.Length, maximum - consumed);
                reader.AdvanceTo(read.Buffer.GetPosition(take));
                consumed += take;
                if (read.IsCompleted || read.IsCanceled)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            // The refusal is already complete. A disconnected peer or malformed remainder changes no authentication outcome.
        }

        return consumed;
    }

    /// <summary>Presents the current certificate to a new TLS connection and remembers which one it was.</summary>
    private X509Certificate2? SelectCertificate(ConnectionContext? connection, string? name)
    {
        X509Certificate2? current = Certificates?.Current;
        if (connection is not null && current is not null)
        {
            connection.Items[CertificateMarker] = current;
        }

        return current;
    }

    /// <summary>
    /// Reads a local-network connection through the TLS certificate screen, so a client certificate that names an address to fetch
    /// is refused before the platform's TLS sees it.
    /// </summary>
    private ConnectionDelegate Screen(ConnectionDelegate next) => async connection =>
    {
        IDuplexPipe transport = connection.Transport;
        var screen = new TlsScreenStream(transport.Input.AsStream(leaveOpen: true), transport.Output.AsStream(leaveOpen: true), leaveOpen: true);
        PipeReader reader = PipeReader.Create(screen, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter writer = PipeWriter.Create(screen, new StreamPipeWriterOptions(leaveOpen: true));
        connection.Transport = new ScreenedTransport(reader, writer);
        try
        {
            await next(connection).ConfigureAwait(false);
        }
        finally
        {
            connection.Transport = transport;
            await reader.CompleteAsync().ConfigureAwait(false);
            await writer.CompleteAsync().ConfigureAwait(false);
            await screen.DisposeAsync().ConfigureAwait(false);
            if (screen.RefusedPeer)
            {
                // No HTTP or established TLS exists at this point. Complete a fatal TLS handshake_failure alert first, then
                // discard raw transport bytes: never run rejected certificates or their remainder through the screen again.
                await transport.Output.WriteAsync(new byte[] { 21, 3, 3, 0, 2, 2, 40 }, connection.ConnectionClosed).ConfigureAwait(false);
                await DrainRefusedBodyAsync(transport.Input, RefusedBodyLimit, TimeSpan.FromSeconds(10), Time, connection.ConnectionClosed).ConfigureAwait(false);
            }
        }
    };

    /// <summary>Marks a TLS connection with its profile and keeps it in view while it is open, so a compromise can close it.</summary>
    private Func<ConnectionDelegate, ConnectionDelegate> Track(object marker) => next => async connection =>
    {
        connection.Items[marker] = true;
        open[connection.ConnectionId] = connection;
        try
        {
            ConnectionAccepted?.Invoke();
            await next(connection).ConfigureAwait(false);
        }
        catch (Exception exception) when (!connection.Items.ContainsKey(TlsEstablishedMarker))
        {
            // Kestrel reports ordinary authentication exceptions itself; selector/validation exceptions can escape it.
            // Once TLS has succeeded, later transport or request failures are not handshake failures.
            Log(TlsHandshakeLog.Message(exception));
            throw;
        }
        finally
        {
            open.TryRemove(connection.ConnectionId, out _);
        }
    };

    internal ConnectionDelegate TrackPublic(ConnectionDelegate next, bool direct) => async connection =>
    {
        // RelayListener supplies the authenticated gateway stream's source address as the remote endpoint.
        var remote = connection.RemoteEndPoint as IPEndPoint;
        IPAddress? testPeer = direct ? options.McpPublicConnectionPeer?.Invoke(remote) : null;
        IPAddress peer = McpPublicPeer.Of(testPeer ?? remote?.Address);
        McpPublicConnections.Connection? slot = publicConnections.Enter(peer, out McpPublicAdmission admission, out McpPublicUsage usage);
        if (slot is null)
        {
            connection.Abort(new ConnectionAbortedException("The public MCP listener is at its connection limit."));
            PublicLimits.Write(admission == McpPublicAdmission.HardPeer ? "reserve-peer-connections" : "reserve-total-connections",
                peer, usage.Peer, usage.Total);
            return;
        }

        try
        {
            connection.Items[PublicMcpMarker] = slot;
            await next(connection).ConfigureAwait(false);
        }
        finally
        {
            publicConnections.Leave(slot);
        }
    };

    private WebApplicationBuilder CreateApplicationBuilder()
    {
        // Development diagnostics, such as stack traces in responses, must never reach a client.
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "vericairnd",
            EnvironmentName = Environments.Production,
        });
        builder.Logging.ClearProviders();
        if (options.Log is not null)
        {
            builder.Logging.AddProvider(new TlsHandshakeLog(Log));
            builder.Logging.AddFilter<TlsHandshakeLog>(TlsHandshakeLog.Category, LogLevel.Debug);
        }

        builder.Services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.PropertyNamingPolicy = ProtocolJson.Options.PropertyNamingPolicy;
            json.SerializerOptions.PropertyNameCaseInsensitive = true;
        });
        builder.WebHost.UseKestrelHttpsConfiguration();
        // The public listener runs in a separate Kestrel host with its own connection budget.
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxConcurrentConnections = ConcurrentConnections);
        return builder;
    }

    private const string RestartPublicMcp = " Then run 'vericairn runtime stop' and 'vericairn runtime start'.";
    private const string RenewPublicMcp = "Install a current certificate and key at the configured paths." + RestartPublicMcp;
    private const string FixPublicMcpCertificate =
        "Supply a current, readable server certificate and key for the published host, or configure the matching host." + RestartPublicMcp;
    private const string RenewGatewayCertificate = "Install a current certificate and key at the configured paths, then restart the runtime.";

    private bool TryConfigurePublicMcp(McpPublicEndpoint endpoint, string? gatewayName = null)
    {
        try
        {
            if (gatewayName is not null && (endpoint.Bind is not null
                || !new Uri(endpoint.Issuer).IdnHost.Equals(gatewayName, StringComparison.OrdinalIgnoreCase)))
            {
                string problem = $"The MCP gateway endpoint must use {gatewayName} and have no direct public bind address.";
                Log(problem);
                Service.McpGatewayAttention = problem;
                return false;
            }

            publicMcpCertificate = endpoint.LoadCertificate(Time.GetUtcNow());
            publicMcpChain = endpoint.LoadChain(publicMcpCertificate);
            DateTimeOffset expires = publicMcpCertificate.NotAfter.ToUniversalTime();
            publicMcpExpiresAt = expires;
            OAuth = new McpOAuth(this, endpoint, directory, options.McpTokenStore, options.McpClientMetadata);
            Service.McpPublicAttention = () => McpPublicEndpoint.ExpiryAttention(expires, Time.GetUtcNow()) is { } notice
                ? ("Public MCP certificate", "public-mcp-certificate", notice.State, notice.Why,
                    gatewayName is null ? RenewPublicMcp : RenewGatewayCertificate)
                : null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException or ArgumentException)
        {
            DisposePublicMcpCertificate();
            string reason = "The public MCP listener could not load its configured certificate and key. " + exception.Message;
            if (gatewayName is null)
            {
                ReportPublicMcpFailure(reason, FixPublicMcpCertificate, certificate: true);
            }
            else
            {
                Log(reason);
                Service.McpPublicAttention = () => ("Public MCP certificate", "public-mcp-certificate", "unavailable", reason, RenewGatewayCertificate);
            }
            return false;
        }
    }

    private void ConfigurePublicMcpListener(ListenOptions listen, bool direct)
    {
        listen.Protocols = HttpProtocols.Http1;
        listen.Use(next => TrackPublic(next, direct));
        listen.Use(CheckPublicCertificate);
        listen.UseHttps(new HttpsConnectionAdapterOptions
        {
            ServerCertificate = publicMcpCertificate,
            ServerCertificateChain = publicMcpChain,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
            HandshakeTimeout = McpPublicConnections.HandshakeTimeout,
        });
        listen.Use(TlsEstablished);
    }

    private async Task StartPublicMcpAsync(McpPublicEndpoint endpoint, CancellationToken cancellationToken)
    {
        IPEndPoint bind;
        try
        {
            bind = endpoint.BindAddress();
        }
        catch (InvalidOperationException exception)
        {
            ReportPublicMcpFailure(exception.Message,
                "Use 'vericairn runtime configure' to set the published host and port and a matching public bind port." + RestartPublicMcp);
            return;
        }

        if (!TryConfigurePublicMcp(endpoint)) return;

        // Start in a separate Kestrel host after the required listeners have bound. A failed bind cannot stop them
        // or take their address, and the public host maps no local or signed API routes.
        try
        {
            await StartPublicMcpHostAsync(bind, gateway: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (PublicBindError(exception) is SocketError error)
        {
            (string reason, string remedy) = error switch
            {
                SocketError.AccessDenied => ($"The runtime user does not have permission to bind the public MCP listener at {bind}.",
                    "Use a port the runtime user can bind, and set the published endpoint and public bind to that port."),
                SocketError.AddressNotAvailable => ($"The public MCP bind address {bind.Address} is not assigned to this machine.",
                    "Bring up the interface with that address or set --public-bind to an address assigned to this machine."),
                SocketError.AddressAlreadyInUse => ($"The public MCP bind address {bind} is already in use.",
                    "Free the address and port, or configure the public listener to use an available address and port."),
                _ => ($"The public MCP listener could not bind to {bind} ({error}).",
                    "Configure an available address and port that the runtime user can bind."),
            };
            ReportPublicMcpFailure(reason, remedy + RestartPublicMcp);
        }
        catch (Exception exception) when (exception is InvalidOperationException or CryptographicException)
        {
            ReportPublicMcpFailure("The public MCP listener could not start TLS. " + exception.Message,
                FixPublicMcpCertificate, certificate: true);
        }
        finally
        {
            if (publicMcpApp is null)
            {
                OAuth = null;
                DisposePublicMcpCertificate();
            }
        }
    }

    private async Task StartPublicMcpHostAsync(EndPoint endpoint, RelayListener? gateway, CancellationToken cancellationToken)
    {
        WebApplicationBuilder builder = CreateApplicationBuilder();
        if (gateway is not null)
        {
            builder.Services.AddSingleton<IConnectionListenerFactory>(gateway);
        }
        builder.WebHost.PreferHostingUrls(false);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            // This host serves just the configured public endpoint. TrackPublic owns the hard cap, including before TLS.
            kestrel.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            kestrel.Limits.MaxConcurrentConnections = null;
            kestrel.Limits.KeepAliveTimeout = options.McpPublicIdleTimeout;
            kestrel.Listen(endpoint, listen => ConfigurePublicMcpListener(listen, direct: gateway is null));
        });
        WebApplication publicApp = builder.Build();
        try
        {
            publicApp.Use(HandleRequestAsync);
            await publicApp.StartAsync(cancellationToken).ConfigureAwait(false);
            publicMcpApp = publicApp;
        }
        catch
        {
            await publicApp.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static SocketError? PublicBindError(Exception exception) => exception switch
    {
        AddressInUseException => SocketError.AddressAlreadyInUse,
        _ => (exception.GetBaseException() as SocketException)?.SocketErrorCode,
    };

    private void ReportPublicMcpFailure(string reason, string remedy, bool certificate = false)
    {
        publicMcpFailure = new(reason, remedy);
        Log(reason + " " + remedy);
        Service.McpPublicAttention = () => certificate
            ? ("Public MCP certificate", "public-mcp-certificate", "unavailable", reason, remedy)
            : ("Public MCP listener", "public-mcp-listener", "unavailable", reason, remedy);
    }

    private void DisposePublicMcpCertificate()
    {
        DisposeChain(publicMcpChain);
        publicMcpChain = null;
        publicMcpCertificate?.Dispose();
        publicMcpCertificate = null;
        publicMcpExpiresAt = null;
    }

    internal bool PublicMcpCertificateCurrent => publicMcpExpiresAt > Time.GetUtcNow();

    private ConnectionDelegate CheckPublicCertificate(ConnectionDelegate next) => async connection =>
    {
        if (publicMcpExpiresAt is not DateTimeOffset expires || expires <= Time.GetUtcNow())
        {
            connection.Abort(new ConnectionAbortedException("The public MCP certificate has expired."));
            return;
        }

        // A certificate may outlive the timer's maximum delay. A public connection checks again each day until expiry.
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
        Task expiry = ClosePublicConnectionAtExpiryAsync(connection, expires, closing.Token);
        try
        {
            await next(connection).ConfigureAwait(false);
        }
        finally
        {
            await closing.CancelAsync().ConfigureAwait(false);
            await expiry.ConfigureAwait(false);
        }
    };

    private async Task ClosePublicConnectionAtExpiryAsync(ConnectionContext connection, DateTimeOffset expires, CancellationToken stop)
    {
        try
        {
            TimeSpan remaining = expires - Time.GetUtcNow();
            while (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining < TimeSpan.FromDays(1) ? remaining : TimeSpan.FromDays(1), Time, stop).ConfigureAwait(false);
                remaining = expires - Time.GetUtcNow();
            }
            stop.ThrowIfCancellationRequested();
            connection.Abort(new ConnectionAbortedException("The public MCP certificate has expired."));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The connection closed before the certificate expired.
        }
    }

    /// <summary>Runs only after HTTPS has authenticated the connection, before the HTTP pipeline.</summary>
    private static ConnectionDelegate TlsEstablished(ConnectionDelegate next) => connection =>
    {
        connection.Items[TlsEstablishedMarker] = true;
        return next(connection);
    };

    private void Publish(DaemonEndpoint endpoint)
    {
        lock (gate)
        {
            if (stopping is null)
                WriteEndpoint(endpointFile, endpoint, options);
            Endpoint = endpoint;
        }
    }

    internal static void WriteEndpoint(string endpointFile, DaemonEndpoint endpoint, DaemonOptions options)
    {
        byte[] bytes;
        if (options.ServiceInvocation is { } invocation)
        {
            JsonObject local = JsonSerializer.SerializeToNode(endpoint, ProtocolJson.Options)!.AsObject();
            local[ServiceInstaller.ServiceInvocationProperty] = invocation;
            bytes = JsonSerializer.SerializeToUtf8Bytes(local, ProtocolJson.Options);
        }
        else
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(endpoint, ProtocolJson.Options);
        }

        string temporary = endpointFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            OwnerOnlyState.WriteAllBytes(temporary, bytes);
            ReplaceEndpointFile(temporary, endpointFile);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void ReplaceEndpointFile(string temporary, string endpointFile)
    {
        const int accessDenied = unchecked((int)0x80070005);
        const int sharingViolation = unchecked((int)0x80070020);
        for (int retries = 0; ; retries++)
        {
            try
            {
                File.Move(temporary, endpointFile, overwrite: true);
                return;
            }
            catch (Exception exception) when (OperatingSystem.IsWindows() && retries < 20
                && exception.HResult is accessDenied or sharingViolation)
            {
                // Windows can refuse to replace an open file even when the reader shares delete access.
                Thread.Sleep(25);
            }
        }
    }

    /// <summary>Ends idle network MCP sessions, and those of devices no longer standing, every half minute while the daemon serves.</summary>
    private async Task SweepMcpAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                Mcp.Sessions.Sweep(Service);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
        {
            Log($"network MCP sessions are no longer swept: {exception.Message}");
        }
    }

    private async Task RunScheduleAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(ScheduleCheck, Time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    RotateIfDue(Time.GetUtcNow());
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException)
                {
                    Log($"the runtime certificate could not be replaced on schedule: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// Reads declared security reports on the daemon's schedule (OPS-11): shortly after start, then every interval. An estate whose
    /// products declare none reads nothing. A read already started finishes on its own and is never awaited by a stop.
    /// </summary>
    private async Task RunSecurityReportsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(options.SecurityReportsFirstRead, Time, cancellationToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(EstateService.SecurityReportsInterval, Time);
            do
            {
                await Task.Run(ReadSecurityReports, CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    // A failed read is shown as unconfirmed security reports in the operator's attention; the log repeats no provider text.
    private void ReadSecurityReports()
    {
        try
        {
            Service.SecurityReportsScheduled();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!schedule.IsCancellationRequested) Log("security reports could not be read on schedule; the operator's attention shows them as unconfirmed until a read completes.");
        }
    }

    private async Task StopCoreAsync()
    {
        await schedule.CancelAsync().ConfigureAwait(false);
        try
        {
            Mcp.Stop();
            if (registration is not null)
            {
                await registration.ConfigureAwait(false);
            }
            await Task.WhenAll(app?.StopAsync() ?? Task.CompletedTask, publicMcpApp?.StopAsync() ?? Task.CompletedTask).ConfigureAwait(false);
            if (sweeping is not null)
            {
                await sweeping.ConfigureAwait(false);
            }

            if (scheduled is not null)
            {
                await scheduled.ConfigureAwait(false);
            }

            if (deriving is not null)
            {
                try
                {
                    await deriving.ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // The event journal's derivation never stops the daemon from stopping cleanly.
                    Log($"the event derivation ended with {exception.GetType().Name}: {exception.Message}");
                }
            }

            if (securityReports is not null)
            {
                await securityReports.ConfigureAwait(false);
            }

            if (leasing is not null)
            {
                try
                {
                    await leasing.ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Presence never stops the daemon from stopping cleanly.
                    Log($"the presence sweep ended with {exception.GetType().Name}: {exception.Message}");
                }
            }
        }
        finally
        {
            if (File.Exists(endpointFile))
            {
                File.Delete(endpointFile);
            }

            if (launchSocketDirectory is not null)
            {
                // No operation on macOS or Linux removes a name only while it still holds the socket this daemon bound.
                Log($"Left this daemon's socket {Endpoint.Address} in place: no operation on this platform removes exactly the socket it bound, so the next daemon for this estate moves it aside.");
            }

            options.Launch?.RemoveArtifacts(directory, launchSocketDirectory, Log);

            Relay?.Dispose();
            Service.Dispose();
        }
    }
}

/// <summary>A connection's transport read through the TLS certificate screen.</summary>
internal sealed record ScreenedTransport(PipeReader Input, PipeWriter Output) : IDuplexPipe;
