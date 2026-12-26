// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Processes;

namespace Vericairn.Sdk;

/// <summary>
/// The typed client of the Vericairn API. Over the local socket (a Unix domain socket or a named pipe) the operating system
/// identifies the caller; over loopback TLS the client pins the runtime certificate and signs every request with a device key; over
/// the local network a paired device presents a certificate its key issued, has the runtime identity it pinned prove each
/// connection, and signs every request. It presents, requests and observes; it never evaluates authority.
/// </summary>
public sealed partial class VericairnClient : IEstateApi, IDaemonVersion, IPairedConnectionPath, IDisposable
{
    private readonly HttpClient http;
    private readonly HttpClient asyncHttp;
    private readonly LocalNetworkCredential? credential;
    private readonly string transport;
    // The launched process that a client of a launch's private address checks every stream against; null for every other client.
    private readonly DaemonLaunchProcess? launch;

    /// <summary>Connects over the local socket of a published endpoint.</summary>
    public VericairnClient(DaemonEndpoint endpoint) : this(endpoint, signer: null)
    {
    }

    /// <summary>Connects over the published local socket, optionally signing explicit Workbench requests with the named device.</summary>
    public VericairnClient(DaemonEndpoint endpoint, IRequestSigner? signer) : this(endpoint, signer, launch: null)
    {
    }

    /// <summary>
    /// Connects to a launched daemon's private local address. Every stream this client opens is refused unless the operating system
    /// names the launched process as its peer while the held reference still identifies that process; a refusal carries a
    /// <see cref="LocalPeerException"/>. The packable surface is unchanged: this is an internal hook for the runtime's own launchers.
    /// </summary>
    internal static VericairnClient ForLaunch(DaemonEndpoint endpoint, DaemonLaunchProcess launch, Func<string, TimeSpan?>? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        return new VericairnClient(endpoint, signer: null, launch) { OperationTimeout = operationTimeout };
    }

    /// <summary>
    /// A client for this client's local endpoint that signs explicit Workbench requests with the named device. A client of a launch's
    /// private address hands on its launch, so the signed client checks every stream it opens there against the same process.
    /// </summary>
    internal VericairnClient WithSigner(IRequestSigner signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        return new VericairnClient(Endpoint, signer, launch);
    }

    private VericairnClient(DaemonEndpoint endpoint, IRequestSigner? signer, DaemonLaunchProcess? launch)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (signer is not null && endpoint.Kind is not ("unix" or "pipe"))
            throw new ArgumentException("A local socket endpoint is required.", nameof(endpoint));
        Endpoint = endpoint;
        transport = endpoint.Kind;
        this.launch = launch;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                if (endpoint.Kind == "pipe")
                {
                    var pipe = new NamedPipeClientStream(".", endpoint.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
                    try
                    {
                        await pipe.ConnectAsync(5000, cancellationToken).ConfigureAwait(false);
                        launch?.RequirePeer(pipe);
                        return pipe;
                    }
                    catch
                    {
                        pipe.Dispose();
                        throw;
                    }
                }

                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint.Address), cancellationToken).ConfigureAwait(false);
                    if (launch is null) return new NetworkStream(socket, ownsSocket: true);
                    launch.RequirePeer(socket);
                    return launch.WatchPeer(socket, new NetworkStream(socket, ownsSocket: true));
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        HttpMessageHandler chain = signer is null ? handler : new SigningHandler(signer, handler);
        http = new HttpClient(chain, disposeHandler: true) { BaseAddress = new Uri("http://vericairn/"), Timeout = ClientOperation.EffectDeadline };
        asyncHttp = AsyncTransport(chain, http.BaseAddress);
    }

    /// <summary>The local host's request marker for an unlaunched MCP session. This carries no authority.</summary>
    public const string McpScopeHeader = "Vericairn-Mcp-Scope";

    /// <summary>Applies the runtime's MCP read boundary to every call by this local session.</summary>
    internal void EnableMcpScope(string? principal = null)
    {
        string marker = "session:" + Guid.NewGuid().ToString("N");
        if (global::Vericairn.Records.Identity.Ulid.IsValid(principal)) marker += ":" + principal;
        http.DefaultRequestHeaders.Add(McpScopeHeader, marker);
        asyncHttp.DefaultRequestHeaders.Add(McpScopeHeader, marker);
    }

    private VericairnClient(DaemonEndpoint endpoint, LoopbackEndpoint loopback, IRequestSigner? signer)
    {
        Endpoint = endpoint;
        transport = "loopback";
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                CertificateChainPolicy = LocalNetworkTransport.OfflineChainPolicy(),
                RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && Fingerprint(certificate) == loopback.Certificate,
            },
        };
        HttpMessageHandler chain = signer is null ? handler : new SigningHandler(signer, handler);
        http = new HttpClient(chain, disposeHandler: true) { BaseAddress = new Uri($"https://{loopback.Host}:{loopback.Port}/"), Timeout = ClientOperation.EffectDeadline };
        asyncHttp = AsyncTransport(chain, http.BaseAddress);
    }

    private VericairnClient(RuntimeConnection connection, IRequestSigner signer, TimeSpan? timeout, TimeProvider clock,
        RelayRoute? route = null, Func<Uri, CancellationToken, Task<WebSocket>>? relayConnect = null,
        PairedConnectionTransport? preferred = null, bool useRuntimeTime = false)
    {
        transport = route is null ? "local-network" : "relay";
        Endpoint = new DaemonEndpoint(transport, connection.Address, 0, string.Empty, string.Empty, ApiVersion.Current);
        OperationTimeout = _ => timeout;
        OperationClock = clock;
        var runtimeClock = useRuntimeTime ? new PairedRuntimeClock(clock) : null;
        byte[] publicKey = Base64Url.DecodeFromChars(connection.DevicePublicKey);
        // A newly issued client credential must reach the clock proof even when the phone is fast.
        credential = useRuntimeTime ? new LocalNetworkCredential(signer, publicKey, clock, TimeSpan.FromMinutes(10)) : new LocalNetworkCredential(signer, publicKey);
        LocalNetworkCredential own = credential;
        async ValueTask<Stream> Connect(bool classifyRefusal, CancellationToken cancellationToken)
        {
            async ValueTask<Stream> Dial(RelayRoute? candidate, CancellationToken token)
            {
                Stream stream = await LocalNetworkTransport.ConnectAsync(connection, signer, own, token, classifyRefusal,
                    route: candidate, relayConnect: relayConnect, clock: runtimeClock).ConfigureAwait(false);
                string path = candidate is null ? ConnectionPaths.Direct : ConnectionPaths.Relayed;
                return TrackConnectionPath(stream, path);
            }

            try
            {
                return preferred is null
                    ? await Dial(route, cancellationToken).ConfigureAwait(false)
                    : await preferred.ConnectAsync(Dial, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    ObserveConnectionPath(preferred?.Path ?? (route is null ? ConnectionPaths.Direct : ConnectionPaths.Relayed));
                }
                throw;
            }
        }

        TimeSpan asyncConnectTimeout = timeout ?? TimeSpan.FromSeconds(30);
        http = new HttpClient(SignedTransport(false, Timeout.InfiniteTimeSpan), disposeHandler: true)
            { BaseAddress = new Uri($"http://{connection.Address}/"), Timeout = timeout ?? ClientOperation.EffectDeadline };
        asyncHttp = new HttpClient(SignedTransport(true, asyncConnectTimeout), disposeHandler: true)
            { BaseAddress = http.BaseAddress, Timeout = Timeout.InfiniteTimeSpan };

        HttpMessageHandler SignedTransport(bool classifyRefusal, TimeSpan connectTimeout)
        {
            if (runtimeClock is not null)
                return new CalibratedConnectionHandler(token => Connect(classifyRefusal, token), runtimeClock, connectTimeout, clock,
                    (request, body, at) => SignRequest(signer, connection, request, body, at));

            // TLS and the pinned identity proof run before HTTP can dispatch any signed application request.
            return new SigningHandler(signer, new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectTimeout = connectTimeout,
                ConnectCallback = (_, token) => Connect(classifyRefusal, token),
            }, connection);
        }
    }

    internal void SetRunMcpBinding(string header, string token)
    {
        http.DefaultRequestHeaders.Add(header, token);
        asyncHttp.DefaultRequestHeaders.Add(header, token);
    }

    /// <summary>The endpoint this client talks to.</summary>
    public DaemonEndpoint Endpoint { get; }

    /// <summary>The transport selected when this client is created. See <see cref="ConnectionPath"/> for the path used by a paired client.</summary>
    public string Transport => transport;

    /// <summary>Connects over loopback TLS pinned to the runtime certificate; every request is signed by the device, and an unsigned client is denied.</summary>
    public static VericairnClient Loopback(DaemonEndpoint endpoint, IRequestSigner? signer)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        LoopbackEndpoint loopback = endpoint.Loopback ?? throw new InvalidOperationException("The daemon publishes no loopback endpoint.");
        return new VericairnClient(endpoint, loopback, signer);
    }

    /// <summary>
    /// Connects to a paired runtime over the local network, from 0.6.0: mutual TLS with a certificate the device's key issued, the
    /// runtime identity pinned at pairing proving each connection before anything else is sent, and every request device-signed. A
    /// refusal before any request surfaces as an <see cref="HttpRequestException"/> whose inner <see cref="RuntimeConnectionException"/>
    /// says denied or unavailable.
    /// </summary>
    public static VericairnClient LocalNetwork(RuntimeConnection connection, IRequestSigner signer, TimeSpan? timeout = null) =>
        LocalNetwork(connection, signer, timeout, TimeProvider.System);

    internal static VericairnClient LocalNetwork(RuntimeConnection connection, IRequestSigner signer, TimeSpan? timeout, TimeProvider clock, bool useRuntimeTime = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(signer);
        if (!RuntimeConnection.TryParseAddress(connection.Address, out _, out _))
        {
            throw new ArgumentException($"'{connection.Address}' is not an address and port.", nameof(connection));
        }

        return new VericairnClient(connection, signer, timeout, clock, useRuntimeTime: useRuntimeTime);
    }

    internal static VericairnClient Paired(RuntimeConnection connection, IRequestSigner signer, TimeSpan? timeout, TimeProvider clock,
        PairedConnectionTransport preferred, Func<Uri, CancellationToken, Task<WebSocket>>? relayConnect, bool useRuntimeTime) =>
        new(connection, signer, timeout, clock, relayConnect: relayConnect, preferred: preferred, useRuntimeTime: useRuntimeTime);

    /// <summary>Connects through the paired runtime's relay using the same pinned identity and signed operations.</summary>
    public static VericairnClient ViaRelay(RuntimeConnection connection, IRequestSigner signer, TimeSpan? timeout = null) =>
        ViaRelay(connection, signer, timeout, null);

    internal static VericairnClient ViaRelay(RuntimeConnection connection, IRequestSigner signer, TimeSpan? timeout,
        Func<Uri, CancellationToken, Task<WebSocket>>? connect)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(signer);
        if (connection.Relay is not { } route || !RuntimeConnection.TryParseAddress(connection.Address, out _, out _))
        {
            throw new ArgumentException("This paired connection has no usable relay route.", nameof(connection));
        }

        return new VericairnClient(connection, signer, timeout, TimeProvider.System, route, connect);
    }

    /// <summary>Fetches a new ticket for this client's authenticated device over an existing direct or relayed route.</summary>
    public Task<RelayRoute?> RefreshRelayAsync(CancellationToken cancellationToken = default) =>
        RunOperationAsync(nameof(RefreshRelayAsync), token => GetAsync<RelayRoute>(RelayProtocol.TicketPath, allowNotFound: true, cancellationToken: token),
            false, OperationTimeout?.Invoke(nameof(RefreshRelayAsync)), cancellationToken);

    /// <summary>
    /// The signed HTTP transport of a paired connection, from 0.9.2, for network MCP's bridge (MCP-03): mutual TLS with a certificate
    /// the device's key issued, the pinned runtime identity proving each connection, and every request signed by the device for this
    /// estate and identity, as the client's own requests are.
    /// </summary>
    internal static HttpClient SignedHttp(RuntimeConnection connection, IRequestSigner signer, TimeSpan? connectTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(signer);
        if (!RuntimeConnection.TryParseAddress(connection.Address, out _, out _))
        {
            throw new ArgumentException($"'{connection.Address}' is not an address and port.", nameof(connection));
        }

        var credential = new LocalNetworkCredential(signer, Base64Url.DecodeFromChars(connection.DevicePublicKey));
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(30),
            ConnectCallback = (_, cancellationToken) => LocalNetworkTransport.ConnectAsync(connection, signer, credential, cancellationToken, classifyRefusal: true),
        };
        return new HttpClient(new SigningHandler(signer, handler, connection), disposeHandler: true) { BaseAddress = new Uri($"http://{connection.Address}/"), Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>The signed HTTP transport of a daemon's loopback profile, from 0.9.2: pinned to its certificate, every request signed by the device.</summary>
    internal static HttpClient SignedHttp(DaemonEndpoint endpoint, IRequestSigner signer)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(signer);
        LoopbackEndpoint loopback = endpoint.Loopback ?? throw new InvalidOperationException("The daemon publishes no loopback endpoint.");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                CertificateChainPolicy = LocalNetworkTransport.OfflineChainPolicy(),
                RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && Fingerprint(certificate) == loopback.Certificate,
            },
        };
        return new HttpClient(new SigningHandler(signer, handler), disposeHandler: true) { BaseAddress = new Uri($"https://{loopback.Host}:{loopback.Port}/"), Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>True when a daemon answers at the endpoint's local socket.</summary>
    public static bool IsAlive(DaemonEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        try
        {
            using var client = new VericairnClient(endpoint);
            return client.Health().Api == ApiVersion.Current;
        }
        catch (Exception exception) when (exception is HttpRequestException or SocketException or IOException or TimeoutException or TaskCanceledException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public HealthResponse Health() => ObserveHealth(Get<HealthResponse>("/v1/health"))!;

    /// <inheritdoc />
    public CommunicationProfile Communication(string? recipient = null, string? assignment = null, CommunicationValues? view = null)
    {
        try
        {
            return Get<CommunicationProfile>("/v1/communication" + CommunicationQuery(recipient, assignment, view))!;
        }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new CommunicationProfile(recipient, assignment, new Dictionary<string, CommunicationValue>(), [], [], Unavailable: exception is ClientRefusedException ? exception.Message : "This runtime does not support communication settings.");
        }
    }

    /// <inheritdoc />
    public WriteOutcome CommunicationSet(CommunicationSetRequest request) => Post<CommunicationSetRequest, WriteOutcome>("/v1/communication", request)!;

    /// <inheritdoc />
    public WriteOutcome CommunicationDelegate(CommunicationDelegateRequest request) => Post<CommunicationDelegateRequest, WriteOutcome>("/v1/communication/delegations", request)!;

    /// <inheritdoc />
    public StatusResponse Status() => Get<StatusResponse>("/v1/status")!;

    /// <inheritdoc />
    public StatusResponse Status(bool includeRunHistory) => Get<StatusResponse>(StatusPath(includeRunHistory))!;

    private static string StatusPath(bool includeRunHistory) => includeRunHistory ? "/v1/status?runHistory=true" : "/v1/status";

    /// <inheritdoc />
    public WriteOutcome ObserveEstate(EstateObserveRequest request) => Post<EstateObserveRequest, WriteOutcome>("/v1/status/observations", request)!;

    /// <inheritdoc />
    public ProgressResponse Progress() => Get<ProgressResponse>("/v1/progress")!;

    /// <inheritdoc />
    public HandoffResponse Handoff(long? maxBytes = null) => Get<HandoffResponse>("/v1/handoff" + (maxBytes is null ? string.Empty : "?maxBytes=" + maxBytes.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))!;

    /// <inheritdoc />
    public ResumeResponse ResumeHandoff(HandoffPackage package) => Post<HandoffPackage, ResumeResponse>("/v1/resume", package)!;

    /// <inheritdoc />
    public BriefResponse? BriefContext(string workOrder, long? maxBytes = null, string? recipient = null, string? assignment = null, CommunicationValues? view = null)
    {
        string query = CommunicationQuery(recipient, assignment, view);
        if (maxBytes is not null)
        {
            query += (query.Length == 0 ? "?" : "&") + "maxBytes=" + maxBytes.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Get<BriefResponse>("/v1/context/work/" + Uri.EscapeDataString(workOrder) + "/brief" + query, allowNotFound: true);
    }

    /// <inheritdoc />
    public ContextResponse Context(string workOrder, long? maxBytes = null) => Get<ContextResponse>("/v1/context/work/" + Uri.EscapeDataString(workOrder) +
        (maxBytes is null ? string.Empty : "?maxBytes=" + maxBytes.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))!;

    /// <inheritdoc />
    public ContextReadResponse ContextRead(string pin) => Get<ContextReadResponse>("/v1/context/original/" + Uri.EscapeDataString(pin))!;

    /// <inheritdoc />
    public ContextReadResponse ContextRead(string manifest, string source) => Get<ContextReadResponse>("/v1/context/" + Uri.EscapeDataString(manifest) + "/sources/" + Uri.EscapeDataString(source))!;

    /// <inheritdoc />
    public FindingsResponse Validate() => Get<FindingsResponse>("/v1/validate")!;

    /// <inheritdoc />
    public FindingsResponse Check() => Get<FindingsResponse>("/v1/check")!;

    /// <inheritdoc />
    public RecordResponse? Record(string id) => Get<RecordResponse>("/v1/records/" + Uri.EscapeDataString(id), allowNotFound: true);

    /// <inheritdoc />
    public IReadOnlyList<RecordResponse> Records(string type) => Get<List<RecordResponse>>("/v1/records?type=" + Uri.EscapeDataString(type))!;

    /// <inheritdoc />
    public WriteOutcome NewRecord(NewRecordRequest request) => Post<NewRecordRequest, WriteOutcome>("/v1/records", request)!;

    /// <inheritdoc />
    public DecisionsResponse Decisions() => Get<DecisionsResponse>("/v1/decisions")!;

    /// <inheritdoc />
    public DecisionResponse? Decision(string id) => Get<DecisionResponse>("/v1/decisions/" + Uri.EscapeDataString(id), allowNotFound: true);

    /// <inheritdoc />
    public BriefResponse? BriefFor(string workOrder, string? recipient = null, string? assignment = null, CommunicationValues? view = null) =>
        Get<BriefResponse>("/v1/work/" + Uri.EscapeDataString(workOrder) + "/brief" + CommunicationQuery(recipient, assignment, view), allowNotFound: true);

    /// <inheritdoc />
    public BriefResponse? Brief(string workOrder) => Get<BriefResponse>("/v1/work/" + Uri.EscapeDataString(workOrder) + "/brief", allowNotFound: true);

    /// <inheritdoc />
    public ObserveResponse? Observe(string workOrder) => Get<ObserveResponse>("/v1/work/" + Uri.EscapeDataString(workOrder), allowNotFound: true);

    /// <inheritdoc />
    public WriteOutcome WorkNew(WorkNewRequest request) => Post<WorkNewRequest, WriteOutcome>("/v1/work/new", request)!;

    /// <inheritdoc />
    public WriteOutcome Assign(AssignRequest request) => Post<AssignRequest, WriteOutcome>("/v1/work/assign", request)!;

    /// <inheritdoc />
    public WriteOutcome Attempt(AttemptRequest request) => Post<AttemptRequest, WriteOutcome>("/v1/work/attempt", request)!;

    /// <inheritdoc />
    public WorkProgressResponse WorkProgress(WorkProgressRequest request) => Post<WorkProgressRequest, WorkProgressResponse>("/v1/work/progress", request)!;

    /// <inheritdoc />
    public WriteOutcome Result(ResultRequest request) => Post<ResultRequest, WriteOutcome>("/v1/work/result", request)!;

    /// <summary>Review an exact result revision, including the evidence read; this records no acceptance.</summary>
    public WriteOutcome ReviewResult(ResultReviewRequest request) => Post<ResultReviewRequest, WriteOutcome>("/v1/work/review", request)!;

    /// <inheritdoc />
    public WriteOutcome Amend(AmendRequest request) => Post<AmendRequest, WriteOutcome>("/v1/work/amend", request)!;

    /// <inheritdoc />
    public WriteOutcome StandingOutput(StandingOutputRequest request) => Post<StandingOutputRequest, WriteOutcome>("/v1/standing/outputs", request)!;

    /// <inheritdoc />
    public IReadOnlyList<DeviceRow> Devices() => Get<List<DeviceRow>>("/v1/devices")!;

    /// <inheritdoc />
    public DeviceRevocationReachReport? DeviceRevocationReach(string device) =>
        Get<DeviceRevocationReachReport>("/v1/devices/" + Uri.EscapeDataString(device) + "/revocation-reach", allowNotFound: true);

    /// <inheritdoc />
    public WriteOutcome DeviceCreate(DeviceCreateRequest request) => Post<DeviceCreateRequest, WriteOutcome>("/v1/devices", request)!;

    /// <inheritdoc />
    public WriteOutcome DeviceAdmit(AdmitRequest request) => Post<AdmitRequest, WriteOutcome>("/v1/devices/admit", request)!;

    /// <inheritdoc />
    public WriteOutcome DeviceRename(DeviceRenameRequest request) => Post<DeviceRenameRequest, WriteOutcome>("/v1/devices/rename", request)!;

    /// <inheritdoc />
    public WriteOutcome DeviceRotate(DeviceRotateRequest request) => Post<DeviceRotateRequest, WriteOutcome>("/v1/devices/rotate", request)!;

    /// <inheritdoc />
    public WriteOutcome DeviceRecovery(DeviceRecoveryRequest request) => Post<DeviceRecoveryRequest, WriteOutcome>("/v1/devices/recovery", request)!;

    /// <inheritdoc />
    public WriteOutcome DeviceRevoke(RevokeRequest request) => Post<RevokeRequest, WriteOutcome>("/v1/devices/revoke", request)!;

    /// <inheritdoc />
    public IReadOnlyList<ReleaseRow> Releases() => Get<List<ReleaseRow>>("/v1/releases")!;

    /// <inheritdoc />
    public IReadOnlyList<DocumentRow> Documents() => Get<List<DocumentRow>>("/v1/documents")!;

    /// <inheritdoc />
    public WriteOutcome DocumentReview(string declaration, DocumentReviewRequest request) => Post<DocumentReviewRequest, WriteOutcome>("/v1/documents/" + Uri.EscapeDataString(declaration) + "/reviews", request)!;

    /// <inheritdoc />
    public DecisionNewResponse DecisionFromAsk(DecisionNewRequest request)
    {
        // Transport and parse failures reach the caller unchanged, as other synchronous operations' do; a success reply without a
        // definite outcome leaves the write unknown, as the asynchronous call reports it.
        DecisionNewResponse? response = Post<DecisionNewRequest, DecisionNewResponse>("/v1/decisions/new", request);
        return response is null || InvalidDecisionOutcome(response)
            ? throw new ClientUnavailableException(true, new JsonException("The runtime returned no definite write outcome."))
            : response;
    }

    /// <inheritdoc />
    public DocumentPinResponse DocumentPin(DocumentPinRequest request) => Post<DocumentPinRequest, DocumentPinResponse>("/v1/documents/pin", request)!;

    /// <inheritdoc />
    public AsksResponse Asks(string? principal = null) => Get<AsksResponse>(principal is null ? "/v1/asks" : "/v1/asks?to=" + Uri.EscapeDataString(principal))!;

    /// <inheritdoc />
    public OperatorActionsResponse OperatorActions(string? recipient = null, string? assignment = null, CommunicationValues? view = null) =>
        Get<OperatorActionsResponse>("/v1/operator/actions" + CommunicationQuery(recipient, assignment, view))!;

    /// <inheritdoc />
    public OperatorRecordResponse OperatorRecord(OperatorRecordRequest request) => Post<OperatorRecordRequest, OperatorRecordResponse>("/v1/operator/record", request)!;

    /// <inheritdoc />
    public OperatorUnfinishedResponse OperatorUnfinished() => Get<OperatorUnfinishedResponse>("/v1/operator/unfinished")!;

    /// <inheritdoc />
    public OperatorRecordResponse OperatorFinish(OperatorFinishRequest request) => Post<OperatorFinishRequest, OperatorRecordResponse>("/v1/operator/unfinished", request)!;

    /// <inheritdoc />
    public OperatorRecordResponse OperatorAbandon(OperatorAbandonRequest request) => Post<OperatorAbandonRequest, OperatorRecordResponse>("/v1/operator/unfinished/abandon", request)!;

    /// <inheritdoc />
    public OperatorCloseCandidatesResponse OperatorCloseCandidates() => Get<OperatorCloseCandidatesResponse>("/v1/operator/close")!;

    /// <inheritdoc />
    public OperatorCloseResponse OperatorClose(OperatorCloseRequest request) => CloseOutcome(request, Post<OperatorCloseRequest, OperatorCloseResponse>("/v1/operator/close", request));

    private static OperatorCloseResponse CloseOutcome(OperatorCloseRequest request, OperatorCloseResponse? response)
    {
        if (response?.Written is null || response.Written.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Hash) || string.IsNullOrWhiteSpace(r.Path))
            || response.Written.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != response.Written.Count
            || response.Ok && (request.Selection is null || response.Written.Count != request.Selection.Count)
            || response.Written.Count > 0 && response.Problem is not null and not { Code: "reconcile-required" })
            throw new JsonException("The runtime returned no definite operator-close outcome. Inspect the selected results' acceptances before retrying.");
        return response;
    }

    /// <inheritdoc />
    public IReadOnlyList<GoalRow> Goals() => Get<List<GoalRow>>("/v1/goals")!;

    /// <inheritdoc />
    public GoalResponse? Goal(string id) => Get<GoalResponse>("/v1/goals/" + Uri.EscapeDataString(id), allowNotFound: true);

    /// <inheritdoc />
    public NextResponse? GoalNext(string goal) => Get<NextResponse>(GoalPath(goal, "next"), allowNotFound: true);

    /// <inheritdoc />
    public NextResponse? GoalNext(string goal, string? exposureStep, int exposureOffset = 0) =>
        Get<NextResponse>(GoalNextPath(goal, exposureStep, exposureOffset), allowNotFound: true);

    private static string GoalNextPath(string goal, string? exposureStep, int exposureOffset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(exposureOffset);
        return GoalPath(goal, "next") + (exposureStep is null ? string.Empty
            : FormattableString.Invariant($"?exposureStep={Uri.EscapeDataString(exposureStep)}&exposureOffset={exposureOffset}"));
    }

    /// <inheritdoc />
    public GoalDueResponse? GoalDue(string goal, string? asOf = null) => Get<GoalDueResponse>(GoalPath(goal, "due") + (asOf is null ? string.Empty : "?asOf=" + Uri.EscapeDataString(asOf)), allowNotFound: true);

    /// <inheritdoc />
    public OverlapResponse WorkOverlap(string? repository = null) => Get<OverlapResponse>(repository is null ? "/v1/overlaps" : "/v1/overlaps?repository=" + Uri.EscapeDataString(repository))!;

    /// <inheritdoc />
    public OverlapResponse WorkOverlapPreview(OverlapPreviewRequest request) => Post<OverlapPreviewRequest, OverlapResponse>("/v1/overlaps/preview", request)!;

    /// <inheritdoc />
    public GoalStepResponse GoalStep(string goal, GoalStepRequest request) => Post<GoalStepRequest, GoalStepResponse>(GoalStepPath(goal, request), request)!;

    /// <inheritdoc />
    public TakeoverResponse WorkTakeover(TakeoverRequest request) => Post<TakeoverRequest, TakeoverResponse>("/v1/work/takeover", request)!;

    /// <inheritdoc />
    public WriteOutcome GoalPropose(GoalProposeRequest request) => Post<GoalProposeRequest, WriteOutcome>("/v1/goals", request)!;

    /// <inheritdoc />
    public GoalProposeCheckResponse GoalProposeCheck(GoalProposeCheckRequest request) =>
        Post<GoalProposeCheckRequest, GoalProposeCheckResponse>("/v1/goals/check", request)!;

    /// <inheritdoc />
    public WriteOutcome GoalActivate(string goal, GoalActionRequest request) => Post<GoalActionRequest, WriteOutcome>(GoalPath(goal, "activate"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalPause(string goal, GoalActionRequest request) => Post<GoalActionRequest, WriteOutcome>(GoalPath(goal, "pause"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalResume(string goal, GoalActionRequest request) => Post<GoalActionRequest, WriteOutcome>(GoalPath(goal, "resume"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalStop(string goal, GoalActionRequest request) => Post<GoalActionRequest, WriteOutcome>(GoalPath(goal, "stop"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalEvaluate(string goal, GoalEvaluateRequest request) => Post<GoalEvaluateRequest, WriteOutcome>(GoalPath(goal, "evaluate"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalAccept(string goal, GoalAcceptRequest request) => Post<GoalAcceptRequest, WriteOutcome>(GoalPath(goal, "accept"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalClose(string goal, GoalCloseRequest request) => Post<GoalCloseRequest, WriteOutcome>(GoalPath(goal, "close"), request)!;

    /// <inheritdoc />
    public WriteOutcome GoalDecide(string goal, GoalDecideRequest request) => Post<GoalDecideRequest, WriteOutcome>(GoalPath(goal, "decide"), request)!;

    /// <inheritdoc />
    public IReadOnlyList<ProviderRow> Providers() => Get<List<ProviderRow>>("/v1/providers")!;

    /// <inheritdoc />
    public IReadOnlyList<ProviderRow> Launchers() => Get<List<ProviderRow>>("/v1/launchers")!;

    /// <inheritdoc />
    public WriteOutcome QualifyHarness(HarnessQualifyRequest request) => Post<HarnessQualifyRequest, WriteOutcome>("/v1/harness-qualifications", request)!;

    /// <inheritdoc />
    public RunResponse RunPrepare(RunStartRequest request) => Post<RunStartRequest, RunResponse>("/v1/runs/prepare", request)!;

    /// <inheritdoc />
    public RunResponse RunStart(RunStartRequest request) => Post<RunStartRequest, RunResponse>("/v1/runs", request)!;

    /// <inheritdoc />
    public RunsResponse Runs() => Get<RunsResponse>("/v1/runs")!;

    /// <inheritdoc />
    public RunStopResponse RunStop(string run, RunStopRequest request) => Post<RunStopRequest, RunStopResponse>("/v1/runs/" + Uri.EscapeDataString(run) + "/stop", request)!;

    /// <inheritdoc />
    public RunReconcileResponse RunReconcile(RunReconcileRequest request) =>
        Post<RunReconcileRequest, RunReconcileResponse>("/v1/runs/reconcile", request)!;

    /// <inheritdoc />
    public RunSettleResponse RunSettle(string run, RunSettleRequest request) => Post<RunSettleRequest, RunSettleResponse>("/v1/runs/" + Uri.EscapeDataString(run) + "/settle", request)!;

    /// <inheritdoc />
    public WorkMovePlanResponse WorkMovePlan(string key, WorkMovePlanRequest request) => Post<WorkMovePlanRequest, WorkMovePlanResponse>("/v1/work/" + Uri.EscapeDataString(key) + "/move-plan", request)!;

    /// <inheritdoc />
    public ReleaseResponse ReleaseWithdraw(ReleaseWithdrawRequest request) => Post<ReleaseWithdrawRequest, ReleaseResponse>("/v1/releases/withdraw", request)!;

    /// <inheritdoc />
    public ReleaseResponse ReleaseCheck(ReleaseSubmitRequest request) => Post<ReleaseSubmitRequest, ReleaseResponse>("/v1/releases/check", request)!;

    /// <inheritdoc />
    public ReleaseResponse ReleaseSubmit(ReleaseSubmitRequest request) => Post<ReleaseSubmitRequest, ReleaseResponse>("/v1/releases/submit", request)!;

    /// <inheritdoc />
    public ReleaseResponse ReleaseObserve(ReleaseObserveRequest request) =>
        Post<ReleaseObserveRequest, ReleaseResponse>(ReleaseObservationPath(request), request, missingRouteOnNotFound: request is { IsRecovery: true })!;

    /// <inheritdoc />
    public ChangeResponse ChangesPush(ChangesPushRequest request) => Post<ChangesPushRequest, ChangeResponse>("/v1/changes/push", request)!;

    /// <inheritdoc />
    public ChangeResponse ChangesOpen(ChangesOpenRequest request) => Post<ChangesOpenRequest, ChangeResponse>("/v1/changes/open", request)!;

    /// <inheritdoc />
    public ChangeResponse ChangesMerge(ChangesMergeRequest request) => Post<ChangesMergeRequest, ChangeResponse>("/v1/changes/merge", request)!;

    /// <inheritdoc />
    public ChangeResponse ChangesScan(ChangesScanRequest request) => Post<ChangesScanRequest, ChangeResponse>("/v1/changes/scan", request)!;

    /// <inheritdoc />
    public ChangeResponse ChangesObserve(ChangesObserveRequest request) => Post<ChangesObserveRequest, ChangeResponse>("/v1/changes/observe", request)!;

    /// <inheritdoc />
    public ChangeResponse ChangesAudit(ChangesAuditRequest request) => Post<ChangesAuditRequest, ChangeResponse>("/v1/changes/audit", request)!;


    /// <inheritdoc />
    public (UpgradeResponse? Plan, Problem? Problem) Upgrade(UpgradeRequest request) => PostOrProblem<UpgradeRequest, UpgradeResponse>("/v1/estate/upgrade", request);

    /// <inheritdoc />
    public (ExportResponse? Export, Problem? Problem) Export(ExportRequest request) => PostOrProblem<ExportRequest, ExportResponse>("/v1/estate/export", request);

    /// <inheritdoc />
    public IReadOnlyList<ReconcileTask> Reconcile() => Get<List<ReconcileTask>>("/v1/reconcile")!;

    /// <inheritdoc />
    public string RecoverInspect()
    {
        using HttpResponseMessage response = http.GetAsync(new Uri("/v1/recover/inspect", UriKind.Relative)).GetAwaiter().GetResult();
        EnsureSuccess(response);
        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public IReadOnlyList<ObjectRow> Objects() => Get<List<ObjectRow>>("/v1/objects")!;

    /// <inheritdoc />
    public (ObjectStored? Stored, Problem? Problem) ObjectPut(byte[] bytes)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using HttpResponseMessage response = http.PostAsync(new Uri("/v1/objects", UriKind.Relative), content).GetAwaiter().GetResult();
        if (response.StatusCode == HttpStatusCode.NotFound) EnsureSuccess(response);
        return response.IsSuccessStatusCode
            ? (response.Content.ReadFromJsonAsync<ObjectStored>(ProtocolJson.Options).GetAwaiter().GetResult(), null)
            : (null, ReadProblem(response));
    }

    /// <inheritdoc />
    public byte[]? ObjectGet(string hash)
    {
        string path = "/v1/objects/" + Uri.EscapeDataString(hash);
        using HttpResponseMessage response = http.GetAsync(new Uri(path, UriKind.Relative)).GetAwaiter().GetResult();
        if (response.StatusCode == HttpStatusCode.NotFound) CheckLookupRouteAsync(path, response, CancellationToken.None).GetAwaiter().GetResult();
        return response.StatusCode == HttpStatusCode.NotFound ? null : response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public FindingsResponse ObjectsVerify() => Get<FindingsResponse>("/v1/objects/verify")!;

    /// <summary>Asks the daemon to stop.</summary>
    public void Shutdown()
    {
        using HttpResponseMessage response = http.PostAsync(new Uri("/v1/shutdown", UriKind.Relative), null).GetAwaiter().GetResult();
        EnsureSuccess(response);
    }

    /// <summary>
    /// Asks the daemon for a pairing code under an administrator's authority, from 0.6.0: on the runtime's own machine, over the local
    /// socket or loopback. The code is shown once; a problem when it cannot be issued.
    /// </summary>
    public (PairingIssued? Issued, Problem? Problem) IssuePairing(PairingIssueRequest request) => PostOrProblem<PairingIssueRequest, PairingIssued>("/v1/pairings", request);

    /// <summary>Replaces the runtime certificate now, from 0.6.0; on the runtime's own machine. A problem when the daemon serves no TLS profile.</summary>
    public (CertificateRotated? Rotated, Problem? Problem) RotateCertificate(CertificateRotateRequest request) => PostOrProblem<CertificateRotateRequest, CertificateRotated>("/v1/runtime/certificate", request);

    /// <summary>The runtime identity's proof for a nonce over this connection's certificate, from 0.6.0; null when the runtime has no identity.</summary>
    public RuntimeIdentityProof? RuntimeIdentity(string nonce)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        return Get<RuntimeIdentityProof>(RuntimeIdentityScheme.Path + "?nonce=" + Uri.EscapeDataString(nonce), allowNotFound: true);
    }

    /// <summary>The OpenAPI document the daemon serves.</summary>
    public string OpenApi()
    {
        using HttpResponseMessage response = http.GetAsync(new Uri(OpenApiDocument.Path, UriKind.Relative)).GetAwaiter().GetResult();
        EnsureSuccess(response);
        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        asyncHttp.Dispose();
        http.Dispose();
        credential?.Dispose();
    }

    private static string CommunicationQuery(string? recipient, string? assignment, CommunicationValues? view)
    {
        var query = new Dictionary<string, string?> { ["recipient"] = recipient, ["assignment"] = assignment };
        foreach ((string key, string? value) in (view ?? new CommunicationValues()).Fields)
        {
            query[key] = value;
        }

        string suffix = string.Join('&', query.Where(p => p.Value is not null).Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value!)));
        return suffix.Length == 0 ? string.Empty : "?" + suffix;
    }

    // The preview has its own route so an older runtime cannot ignore the flag and dispatch the step.
    private static string GoalStepPath(string goal, GoalStepRequest? request) => GoalPath(goal, request is { Check: true } ? "step/check" : "step");

    // A runtime that predates recovery must refuse the request instead of recording an ordinary observation.
    private static string ReleaseObservationPath(ReleaseObserveRequest? request) =>
        request is { IsRecovery: true } ? "/v1/releases/recover" : "/v1/releases/observe";

    private static string GoalPath(string goal, string action) => "/v1/goals/" + Uri.EscapeDataString(goal) + "/" + action;

    private static string Fingerprint(X509Certificate certificate) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(certificate.GetRawCertData()));

    private static Problem ReadProblem(HttpResponseMessage response)
    {
        try
        {
            return response.Content.ReadFromJsonAsync<Problem>(ProtocolJson.Options).GetAwaiter().GetResult() ?? new Problem("refused", response.ReasonPhrase ?? "refused", []);
        }
        catch (JsonException)
        {
            return new Problem("refused", response.ReasonPhrase ?? "refused", []);
        }
    }

    private T? Get<T>(string path, bool allowNotFound = false)
        where T : class
    {
        using HttpResponseMessage response = http.GetAsync(new Uri(path, UriKind.Relative)).GetAwaiter().GetResult();
        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
        {
            CheckLookupRouteAsync(path, response, CancellationToken.None).GetAwaiter().GetResult();
            return null;
        }

        EnsureSuccess(response);
        return response.Content.ReadFromJsonAsync<T>(ProtocolJson.Options).GetAwaiter().GetResult();
    }

    private TResponse? Post<TRequest, TResponse>(string path, TRequest request, bool missingRouteOnNotFound = false)
        where TResponse : class
    {
        using HttpResponseMessage response = http.PostAsJsonAsync(new Uri(path, UriKind.Relative), request, ProtocolJson.Options).GetAwaiter().GetResult();
        if (missingRouteOnNotFound && response.StatusCode == HttpStatusCode.NotFound)
            throw MissingOperationAsync(response, CancellationToken.None).GetAwaiter().GetResult();
        if (response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound or HttpStatusCode.OK or HttpStatusCode.Conflict)
        {
            try
            {
                TResponse? result = response.Content.ReadFromJsonAsync<TResponse>(ProtocolJson.Options).GetAwaiter().GetResult();
                if (result is DocumentPassAssignResponse pass) CheckPassAssignmentOutcome(pass);
                if (response.StatusCode == HttpStatusCode.NotFound && result is null or WriteOutcome { Written: null, Problem: null } or DocumentPinResponse { Written: null, Problem: null })
                    throw MissingOperationAsync(response, CancellationToken.None).GetAwaiter().GetResult();
                return result;
            }
            catch (JsonException) when (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw MissingOperationAsync(response, CancellationToken.None).GetAwaiter().GetResult();
            }
        }

        response.EnsureSuccessStatusCode();
        return response.Content.ReadFromJsonAsync<TResponse>(ProtocolJson.Options).GetAwaiter().GetResult();
    }

    private static bool InvalidDecisionOutcome(object? result) => result is DecisionNewResponse response
        && (response.Pins is null || response.Written is null && response.Problem is null
            || (response.Written is not null || response.Pins.Count > 0) && response.Problem is not null and not { Code: "reconcile-required" });

    private (TResponse? Response, Problem? Problem) PostOrProblem<TRequest, TResponse>(string path, TRequest request)
        where TResponse : class
    {
        using HttpResponseMessage response = http.PostAsJsonAsync(new Uri(path, UriKind.Relative), request, ProtocolJson.Options).GetAwaiter().GetResult();
        if (response.IsSuccessStatusCode)
        {
            return (response.Content.ReadFromJsonAsync<TResponse>(ProtocolJson.Options).GetAwaiter().GetResult(), null);
        }

        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Unauthorized)
        {
            return (null, ReadProblem(response));
        }

        EnsureSuccess(response);
        return (null, null);
    }

    /// <summary>
    /// Adds the device, time and signature headers to every request: version 1 on loopback, and version 2, bound to the estate and the
    /// pinned runtime identity, over the local network, except for the identity proof's request.
    /// </summary>
    private sealed class SigningHandler(IRequestSigner signer, HttpMessageHandler inner, RuntimeConnection? connection = null)
        : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            SignRequest(signer, connection, request, body, DateTimeOffset.UtcNow);
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void SignRequest(IRequestSigner signer, RuntimeConnection? connection, HttpRequestMessage request, byte[] body, DateTimeOffset at)
    {
        string signedAt = RequestSigning.FormatTime(at);
        string target = request.RequestUri!.PathAndQuery;

        // The identity proof's request is signed as on loopback: it asks which identity answers, before anything has proven it.
        byte[] digest = connection is null || request.RequestUri.AbsolutePath == RuntimeIdentityScheme.Path
            ? RequestSigning.Digest(request.Method.Method, target, signedAt, body)
            : RequestSigning.LocalNetworkDigest(connection.Estate, connection.Identity, request.Method.Method, target, signedAt, body);
        request.Headers.TryAddWithoutValidation(RequestSigning.DeviceHeader, signer.DeviceId);
        request.Headers.TryAddWithoutValidation(RequestSigning.SignedAtHeader, signedAt);
        request.Headers.TryAddWithoutValidation(RequestSigning.SignatureHeader, Base64Url.EncodeToString(signer.Sign(digest)));
    }

    /// <summary>Read retained release-admission evidence or its resolution problem; null means an unknown or unsupported hash. Grants no submission authority.</summary>
    public ReleaseBasisResponse? ReleaseBasis(string hash) => Get<ReleaseBasisResponse>("/v1/release-bases/" + Uri.EscapeDataString(hash), allowNotFound: true);
}
