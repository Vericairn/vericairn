// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon;

/// <summary>
/// Network MCP over Streamable HTTP at /mcp, in signed mode (MCP-03): served on the daemon's loopback and local-network listeners
/// once the operator turned it on, never on the local socket, where the operating-system user acts for any principal. A request's
/// Host must name the listener it reached, and an Origin it names must be one the operator allowed, before anything is
/// authenticated. Each request is then authenticated as one device signing it, as the API's requests are, and that device must be
/// admitted, permitted the profile it arrived on, and an agent's or a service's. A legacy session binds to that device; each tool call
/// runs as its API operation for that device, judged by the operation's own request scope; and the device signs every record
/// itself, in two calls. Requests are answered with one JSON body; a GET opens the session's server stream, which carries the
/// session's own messages to its device alone: from 0.9.2 (MCP-05) the notifications of its resource subscriptions and of writes,
/// derived from the event journal read for that device with the audience check of GET /v1/events.
/// </summary>
internal sealed class McpEndpoint
{
    /// <summary>The MCP endpoint's path.</summary>
    internal const string Path = "/mcp";

    /// <summary>The session header of the Streamable HTTP transport.</summary>
    internal const string SessionHeader = "Mcp-Session-Id";

    /// <summary>The protocol-version header carried by stateless and legacy post-initialization requests.</summary>
    internal const string VersionHeader = Mcp20260728.ProtocolVersionHeader;

    /// <summary>
    /// The most a message to /mcp may hold: one JSON-RPC message, whose largest arguments are a result's or a review's body. Smaller
    /// than the API's signed-body limit, it is applied before authentication.
    /// </summary>
    internal const long BodyLimit = 1024 * 1024;

    /// <summary>The legacy revisions served over Streamable HTTP, beginning with 2025-03-26.</summary>
    internal static readonly IReadOnlyList<string> Versions = [.. McpServer.SupportedProtocolVersions.Where(v => v != Mcp20260728.Version && string.CompareOrdinal(v, "2025-03-26") >= 0)];

    /// <summary>The revisions advertised by discovery and unsupported-version errors.</summary>
    internal static readonly IReadOnlyList<string> DiscoveryVersions = [Mcp20260728.Version, .. Versions.OrderDescending(StringComparer.Ordinal)];

    /// <summary>How long a server stream lasts before the client opens another with a fresh signature, as the event stream does.</summary>
    internal static readonly TimeSpan StreamLimit = EventRoutes.SignedStreamLimit;

    private readonly DaemonHost host;
    private readonly HashSet<string> origins;
    private McpOperations? operations;

    internal McpEndpoint(DaemonHost host, bool enabled, IEnumerable<string> allowedOrigins)
    {
        this.host = host;
        Enabled = enabled;
        Sessions = new McpSessions(host.Time, host.Service);
        origins = new HashSet<string>(allowedOrigins.Select(o => RuntimeSettings.TryNormalizeOrigin(o, out string? origin, out _) ? origin! : o), StringComparer.Ordinal);
    }

    /// <summary>Whether /mcp is served.</summary>
    internal bool Enabled { get; }

    /// <summary>The sessions open now.</summary>
    internal McpSessions Sessions { get; }

    /// <summary>A test's hook told when a session's server stream has opened.</summary>
    internal Action<McpSession>? StreamOpened { get; set; }

    /// <summary>Whether a request is for /mcp, on a listener that serves it.</summary>
    internal bool Serves(HttpContext context) =>
        Enabled && context.Request.Path.Equals(Path, StringComparison.OrdinalIgnoreCase) && (DaemonHost.OnSignedProfile(context) || DaemonHost.OnPublicMcp(context));

    /// <summary>The routes the tools reach, read from the daemon's mapped routes when first needed.</summary>
    private McpOperations Operations => operations ??= new McpOperations(host.RouteEndpoints());

    /// <summary>
    /// Before authentication: why a request to /mcp may not proceed, or null. Its Host must name this listener's own address and port
    /// (or localhost on loopback), so a name an attacker's DNS rebinds to this machine reaches nothing; and an Origin it names must be
    /// one the operator allowed, none by default.
    /// </summary>
    internal (int Status, Problem Problem)? Screen(HttpContext context)
    {
        if (!Serves(context) || DaemonHost.OnPublicMcp(context))
        {
            return null;
        }

        if (!HostMatches(context))
        {
            return (StatusCodes.Status403Forbidden, new Problem("denied", "The request's Host does not name this runtime's listener: address the runtime by the IP address and port it listens on.", []));
        }

        if (context.Request.Headers.TryGetValue(HeaderNames.Origin, out StringValues origin) && !OriginAllowed(origin))
        {
            return (StatusCodes.Status403Forbidden, new Problem("denied", "The request's Origin is not one the operator allowed for /mcp; the allowed origins are set with 'vericairn runtime configure --mcp-origin'.", []));
        }

        return null;
    }

    internal bool OriginAllowed(StringValues origin) => origin.Count == 1
        && RuntimeSettings.TryNormalizeOrigin(origin[0], out string? normalized, out _) && origins.Contains(normalized!);

    /// <summary>Serves /mcp after the request was authenticated; any other request goes on.</summary>
    internal async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!Serves(context))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!context.Items.TryGetValue(RequestAuthenticator.DeviceItem, out object? item) || item is not AuthenticatedDevice device)
        {
            await Problem(context, StatusCodes.Status401Unauthorized, new Problem("denied", "Network MCP requests are signed by an admitted device.", [])).ConfigureAwait(false);
            return;
        }

        // One reading of the records judges this request's device and, when a sweep is due, every device holding a session.
        IReadOnlyCollection<string> due = Sessions.DueDevices();
        DeviceStandingsRead read = host.Service.ReadStandings(due.Append(device.Identity).Distinct(StringComparer.Ordinal), [device.Principal]);
        if (due.Count > 0)
        {
            Sessions.Sweep(read);
        }

        string profile = device.Token is not null ? McpOAuth.Profile : device.NetworkProfile ?? RequestScope.LoopbackProfile;
        if (Refusal(device, profile, read) is (int status, Problem refused))
        {
            if (device.Token is not null && status == StatusCodes.Status401Unauthorized) host.OAuth?.Challenge(context, "invalid_token");
            await Problem(context, status, refused).ConfigureAwait(false);
            return;
        }

        string method = context.Request.Method;
        if (HttpMethods.IsPost(method))
        {
            await PostAsync(context, device, profile).ConfigureAwait(false);
        }
        else if (context.Request.Headers[VersionHeader].ToString() == Mcp20260728.Version
            || ((HttpMethods.IsGet(method) || HttpMethods.IsDelete(method))
                && !context.Request.Headers.ContainsKey(VersionHeader) && !context.Request.Headers.ContainsKey(SessionHeader)))
        {
            context.Response.Headers.Allow = "POST";
            await Problem(context, StatusCodes.Status405MethodNotAllowed, new Problem("refused", $"MCP {Mcp20260728.Version} answers POST at /mcp.", [])).ConfigureAwait(false);
        }
        else if (HttpMethods.IsGet(method))
        {
            await GetAsync(context, device, profile).ConfigureAwait(false);
        }
        else if (HttpMethods.IsDelete(method))
        {
            await DeleteAsync(context, device, profile).ConfigureAwait(false);
        }
        else
        {
            context.Response.Headers.Allow = "GET, POST, DELETE";
            await Problem(context, StatusCodes.Status405MethodNotAllowed, new Problem("refused", "/mcp answers POST, GET and DELETE.", [])).ConfigureAwait(false);
        }
    }

    /// <summary>Ends every session as the daemon stops.</summary>
    internal void Stop() => Sessions.EndAll();

    /// <summary>Why an authenticated device may not use network MCP on this profile, or null.</summary>
    private static (int Status, Problem Problem)? Refusal(AuthenticatedDevice device, string profile, DeviceStandingsRead read)
    {
        DeviceStanding? standing = read.Devices.GetValueOrDefault(device.Identity);
        if (standing is null || standing.Admission != "admitted" || standing.PublicKey != device.PublicKey)
        {
            return (StatusCodes.Status401Unauthorized, new Problem("denied", $"Device {device.Identity} is not admitted now.", []));
        }

        if (!standing.Profiles.Contains(profile, StringComparer.Ordinal))
        {
            return (StatusCodes.Status401Unauthorized, new Problem("denied", $"Device {device.Identity} is not permitted the {profile} profile, so it cannot use network MCP here.", []));
        }

        string? kind = read.PrincipalKinds.GetValueOrDefault(device.Principal);
        return kind is "agent" or "service"
            ? null
            : (StatusCodes.Status403Forbidden, new Problem("denied", $"Network MCP serves agents and services: device {device.Identity} acts for {device.Principal}, a {kind ?? "principal unknown here"}. A person connects an MCP client as an agent principal of their own.", []));
    }

    private async Task PostAsync(HttpContext context, AuthenticatedDevice device, string profile)
    {
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out MediaTypeHeaderValue? type)
            || !string.Equals(type.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            await Problem(context, StatusCodes.Status415UnsupportedMediaType, new Problem("refused", "A message to /mcp is one JSON-RPC message as application/json.", [])).ConfigureAwait(false);
            return;
        }

        JsonNode? parsed;
        try
        {
            if (context.Request.Body.CanSeek)
            {
                context.Request.Body.Position = 0;
            }

            parsed = await JsonNode.ParseAsync(context.Request.Body, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            await Rpc(context, StatusCodes.Status400BadRequest, Error(null, -32700, "Parse error: " + exception.Message)).ConfigureAwait(false);
            return;
        }

        if (TokenRefusal(device) is not null)
        {
            host.OAuth?.Challenge(context, "invalid_token");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (parsed is JsonArray)
        {
            await Rpc(context, StatusCodes.Status400BadRequest, Error(null, -32600, "Invalid request: batches are not served; send one message per request.")).ConfigureAwait(false);
            return;
        }

        if (parsed is not JsonObject message)
        {
            await Rpc(context, StatusCodes.Status400BadRequest, Error(null, -32600, "Invalid request: not an object.")).ConfigureAwait(false);
            return;
        }

        JsonNode? id = message["id"];
        string? method = message["method"] is JsonValue m && m.TryGetValue(out string? name) ? name : null;
        JsonNode? parameters = message["params"];
        if (McpStatelessHttp.Selected(context.Request, method, parameters))
        {
            await PostStatelessAsync(context, device, profile, message, id, method, parameters).ConfigureAwait(false);
            return;
        }

        if (!Accepts(context.Request, "application/json"))
        {
            await Problem(context, StatusCodes.Status406NotAcceptable, new Problem("refused", "/mcp answers a request with application/json; the Accept header must admit it.", [])).ConfigureAwait(false);
            return;
        }

        bool request = method is not null && id is not null;
        if (method == "initialize" && request)
        {
            await InitializeAsync(context, device, profile, id!, message["params"]).ConfigureAwait(false);
            return;
        }

        if (await SessionAsync(context, device, profile).ConfigureAwait(false) is not McpSession session)
        {
            return;
        }

        if (!request)
        {
            if (method is null && id is null || method is null && message["result"] is null && message["error"] is null)
            {
                await Rpc(context, StatusCodes.Status400BadRequest, Error(null, -32600, "Invalid request: no method.")).ConfigureAwait(false);
                return;
            }

            // A notification or a response is accepted; a cancellation stops observing the named request, and undoes no effect.
            if (method == "notifications/cancelled" && message["params"] is JsonObject cancellation && cancellation["requestId"] is JsonNode cancelled
                && session.Active.TryGetValue(cancelled.ToJsonString(), out CancellationTokenSource? stop))
            {
                try
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // It finished first.
                }
            }

            context.Response.StatusCode = StatusCodes.Status202Accepted;
            context.Response.ContentLength = 0;
            return;
        }

        // A request takes one of its device's call slots while it runs. Parsing is bounded by the message's 1 MiB, and notifications
        // (a cancellation above all) and initialize take none, so a client can always cancel and open a session when its slots are full.
        using IDisposable? slot = Sessions.TryCall(device.Identity);
        if (slot is null)
        {
            await CapacityProblem(context, "mcp-calls", $"A device runs at most {McpSessions.CallsPerDevice} MCP requests at once and all devices {McpSessions.CallsPerRuntime}; retry when one finishes.").ConfigureAwait(false);
            return;
        }

        string key = id!.ToJsonString();
        // A dropped connection cancels nothing (a write whose answer is lost is reconciled by reading): a call stops being observed
        // only when its client cancels it, its session ends or the daemon stops.
        using var observing = CancellationTokenSource.CreateLinkedTokenSource(session.Ended, host.Stopping);
        if (!session.Active.TryAdd(key, observing))
        {
            await Rpc(context, StatusCodes.Status200OK, Error(id.DeepClone(), -32600, "A request with this id is already active.")).ConfigureAwait(false);
            return;
        }

        try
        {
            JsonObject answer = await RespondAsync(context, device, session, id.DeepClone(), method!, message["params"], observing.Token).ConfigureAwait(false);
            await Rpc(context, StatusCodes.Status200OK, answer).ConfigureAwait(false);
        }
        finally
        {
            session.Active.TryRemove(key, out _);
        }
    }

    private async Task InitializeAsync(HttpContext context, AuthenticatedDevice device, string profile, JsonNode id, JsonNode? parameters)
    {
        if (context.Request.Headers.ContainsKey(SessionHeader))
        {
            await Rpc(context, StatusCodes.Status400BadRequest, Error(id.DeepClone(), -32600, "initialize opens a session: send it without Mcp-Session-Id.")).ConfigureAwait(false);
            return;
        }

        string requested = parameters is JsonObject options && options["protocolVersion"] is JsonValue v && v.TryGetValue(out string? text) ? text : Versions[0];
        if (requested == Mcp20260728.Version)
        {
            await Rpc(context, StatusCodes.Status400BadRequest, Error(id.DeepClone(), -32602, $"MCP {Mcp20260728.Version} uses per-request metadata; use server/discover.")).ConfigureAwait(false);
            return;
        }

        string negotiated = Versions.Contains(requested, StringComparer.Ordinal) ? requested : Versions[0];
        McpSession? session = Sessions.Open(device, profile, negotiated);
        if (session is null)
        {
            await CapacityProblem(context, "mcp-sessions", $"The runtime holds {McpSessions.PerRuntime} MCP sessions, as many as it keeps; retry when one ends.").ConfigureAwait(false);
            return;
        }

        JsonObject answer = await RespondAsync(context, device, session, id.DeepClone(), "initialize", parameters, host.Stopping).ConfigureAwait(false);
        context.Response.Headers[SessionHeader] = session.Id;
        await Rpc(context, StatusCodes.Status200OK, answer).ConfigureAwait(false);
    }

    /// <summary>
    /// Answers one request with a server for this request's device: a registry over the API's routes run as that device, and the
    /// session's subscriptions, which a subscription's resource read checks through those same routes.
    /// </summary>
    private async Task<JsonObject> RespondAsync(HttpContext context, AuthenticatedDevice device, McpSession mcp, JsonNode id, string method, JsonNode? parameters, CancellationToken observing)
    {
        var session = new NetworkSession(device);
        using VericairnClient client = OpenClient(context, device, session, presence: false, observing);
        return await Server(client, session, mcp.Watch).RespondAsync(id, method, parameters, observing).ConfigureAwait(false);
    }

    private VericairnClient OpenClient(HttpContext context, AuthenticatedDevice device, NetworkSession session, bool presence, CancellationToken observing) =>
        new(new HttpClient(presence ? Operations.PresenceHandler(host, context, device)
            : Operations.Handler(host, context, device, session.Current, observing), disposeHandler: true)
            { BaseAddress = new Uri("http://vericairn-mcp/") });

    private static McpServer Server(VericairnClient client, NetworkSession session, McpResourceWatch? watch = null, Func<McpResourceWatch>? listen = null) =>
        new(ToolRegistry.ForNetwork(client, session), EstateService.Version)
        {
            ProtocolVersions = Versions,
            Instructions = session.RuntimeSigns
                ? McpServer.Description + " This connection acts for the approved token device's principal. The runtime signs each permitted record with that device's key."
                : McpServer.NetworkDescription,
            Subscriptions = watch,
            ListenSubscriptions = listen,
        };

    private async Task PostStatelessAsync(HttpContext context, AuthenticatedDevice device, string profile, JsonObject message, JsonNode? id, string? method, JsonNode? parameters)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (McpStatelessHttp.Validate(context.Request, message, id, method, parameters) is JsonObject invalid)
        {
            await Rpc(context, StatusCodes.Status400BadRequest, invalid).ConfigureAwait(false);
            return;
        }

        if (!Accepts(context.Request, "application/json", wildcard: false, positiveQuality: true)
            || !Accepts(context.Request, EventVocabulary.StreamMediaType, wildcard: false, positiveQuality: true))
        {
            await Problem(context, StatusCodes.Status406NotAcceptable, new Problem("refused", "The Accept header must list application/json and text/event-stream.", [])).ConfigureAwait(false);
            return;
        }

        if (id is null)
        {
            context.Response.StatusCode = StatusCodes.Status202Accepted;
            context.Response.ContentLength = 0;
            return;
        }

        if (method == Mcp20260728.ListenMethod)
        {
            await ListenAsync(context, device, profile, id.DeepClone(), parameters).ConfigureAwait(false);
            return;
        }

        using IDisposable? slot = Sessions.TryCall(device.Identity);
        if (slot is null)
        {
            await CapacityProblem(context, "mcp-calls", $"A device runs at most {McpSessions.CallsPerDevice} MCP requests at once and all devices {McpSessions.CallsPerRuntime}; retry when one finishes.").ConfigureAwait(false);
            return;
        }

        using var end = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, host.Stopping);
        var session = new NetworkSession(device);
        using VericairnClient client = OpenClient(context, device, session, presence: false, end.Token);
        JsonObject result = await Server(client, session, listen: () =>
                new McpResourceWatch(new McpSessionEvents(host.Service, device.Identity, device.PublicKey, profile, device.Principal)))
            .RespondStatelessAsync(id.DeepClone(), method!, parameters, end.Token).ConfigureAwait(false);
        if (!end.IsCancellationRequested)
        {
            int status = result["error"]?["code"]?.GetValue<int>() == -32601 ? StatusCodes.Status404NotFound : StatusCodes.Status200OK;
            await Rpc(context, status, result).ConfigureAwait(false);
        }
    }

    private async Task ListenAsync(HttpContext context, AuthenticatedDevice device, string profile, JsonNode id, JsonNode? parameters)
    {
        using var limit = new CancellationTokenSource(StreamDuration(device), host.Time);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, host.Stopping, limit.Token);
        var identity = new NetworkSession(device);
        var events = new McpSessionEvents(host.Service, device.Identity, device.PublicKey, profile, device.Principal);
        using VericairnClient client = OpenClient(context, device, identity, presence: false, end.Token);
        McpServer server = Server(client, identity, listen: () => new McpResourceWatch(events));
        if (server.ValidateListen(id, parameters) is JsonObject invalid)
        {
            await Rpc(context, StatusCodes.Status400BadRequest, invalid).ConfigureAwait(false);
            return;
        }

        using IDisposable? slot = host.EventStreams.TryAcquire(device.Identity, device.Principal);
        if (slot is null)
        {
            await CapacityProblem(context, "mcp-streams", $"A device holds at most {EventRoutes.StreamsPerDevice} streams at once, event streams and MCP streams together, one principal's devices {EventRoutes.StreamsPerPrincipal} and all devices {EventRoutes.StreamsPerRuntime}; close one first.").ConfigureAwait(false);
            return;
        }

        (EventSubscription? subscription, Problem? problem) = events.Open();
        if (subscription is null)
        {
            Problem refusal = problem ?? new Problem("unavailable", "The subscription stream is unavailable.", []);
            await Problem(context, refusal.Code == "unavailable" ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status401Unauthorized, refusal).ConfigureAwait(false);
            return;
        }

        HttpResponse response = context.Response;
        using IDisposable listening = subscription.Listen();
        // The listener may keep a presence lease for its signed principal. The lease client reaches only the three presence routes,
        // and stays available during disconnect cleanup so it can release its own lease.
        using VericairnClient presenceClient = OpenClient(context, device, identity, presence: true, CancellationToken.None);
        await using var presence = new PresenceKeeper(presenceClient, new PresenceRegisterRequest(device.Principal, "MCP subscription"),
            time: host.Time, log: host.Log);
        presence.Answered += answer =>
        {
            if (answer.Problem is { } refusal)
            {
                host.Log($"network MCP: presence refused for device {device.Identity}: {refusal.Code}: {refusal.Message}");
            }
        };
        try
        {
            try
            {
                await presence.StartAsync(end.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException or InvalidOperationException or IClientOperationFailure)
            {
                host.Log($"network MCP: presence could not be registered for device {device.Identity}: {exception.Message}");
            }

            using var writes = new SemaphoreSlim(1);
            using var keepAliveStop = CancellationTokenSource.CreateLinkedTokenSource(end.Token);
            Task keepAlive = Task.CompletedTask;

            async Task SendFrame(string frame, CancellationToken stopping)
            {
                await writes.WaitAsync(stopping).ConfigureAwait(false);
                try
                {
                    // A throttled notification may have waited since the last journal read. Recheck standing at delivery.
                    if (Denied() is string refusal)
                    {
                        host.Log($"closed an MCP subscription stream of device {device.Identity}: {refusal}");
                        await end.CancelAsync().ConfigureAwait(false);
                        end.Token.ThrowIfCancellationRequested();
                    }

                    if (!response.HasStarted)
                    {
                        response.StatusCode = StatusCodes.Status200OK;
                        response.ContentType = EventVocabulary.StreamMediaType + "; charset=utf-8";
                        response.Headers.CacheControl = "no-cache, no-store";
                        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                        // Arm the timer with the first frame. The write lock keeps the acknowledgment ahead of every comment.
                        keepAlive = KeepAliveAsync();
                    }

                    await WriteAsync(response, frame, stopping).ConfigureAwait(false);
                }
                finally
                {
                    writes.Release();
                }
            }

            async Task KeepAliveAsync()
            {
                using var timer = new PeriodicTimer(EventRoutes.KeepAlive, host.Time);
                try
                {
                    while (await timer.WaitForNextTickAsync(keepAliveStop.Token).ConfigureAwait(false))
                    {
                        await SendFrame(": keep-alive\n\n", keepAliveStop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (keepAliveStop.IsCancellationRequested)
                {
                    // The listener ended.
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                {
                    await end.CancelAsync().ConfigureAwait(false);
                }
            }

            string? Denied() => TokenRefusal(device) ?? subscription.Refusal() ?? StandingRefusal(device.Identity, device.PublicKey, device.Principal, profile);

            JsonObject answer;
            try
            {
                answer = await server.ListenAsync(id, parameters,
                    notification => SendFrame("event: message\ndata: " + notification.ToJsonString() + "\n\n", end.Token),
                    followEmpty: true, stopping: end.Token).ConfigureAwait(false);
            }
            finally
            {
                await keepAliveStop.CancelAsync().ConfigureAwait(false);
                await keepAlive.ConfigureAwait(false);
            }
            if (!context.RequestAborted.IsCancellationRequested && Denied() is null)
            {
                if (response.HasStarted)
                {
                    await WriteAsync(response, "event: message\ndata: " + answer.ToJsonString() + "\n\n", context.RequestAborted).ConfigureAwait(false);
                }
                else
                {
                    await Rpc(context, StatusCodes.Status400BadRequest, answer).ConfigureAwait(false);
                }
            }
            else if (!context.RequestAborted.IsCancellationRequested && !response.HasStarted)
            {
                await Problem(context, StatusCodes.Status401Unauthorized, new Problem("denied", "The device may no longer open this MCP subscription.", [])).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // There is no subscription state to keep after the response stream closes.
        }
        finally
        {
            events.Close(subscription);
        }
    }

    private async Task GetAsync(HttpContext context, AuthenticatedDevice device, string profile)
    {
        if (!Accepts(context.Request, EventVocabulary.StreamMediaType, wildcard: false))
        {
            await Problem(context, StatusCodes.Status406NotAcceptable, new Problem("refused", "A GET of /mcp opens the session's server stream: the Accept header names text/event-stream.", [])).ConfigureAwait(false);
            return;
        }

        if (await SessionAsync(context, device, profile).ConfigureAwait(false) is not McpSession session)
        {
            return;
        }

        if (!session.TryOpenStream())
        {
            await Problem(context, StatusCodes.Status409Conflict, new Problem("refused", "This session's server stream is open already; a session has one.", [])).ConfigureAwait(false);
            return;
        }

        try
        {
            using IDisposable? slot = host.EventStreams.TryAcquire(device.Identity, device.Principal);
            if (slot is null)
            {
                await CapacityProblem(context, "mcp-streams", $"A device holds at most {EventRoutes.StreamsPerDevice} streams at once, event streams and MCP server streams together, one principal's devices {EventRoutes.StreamsPerPrincipal} and all devices {EventRoutes.StreamsPerRuntime}; close one first.").ConfigureAwait(false);
                return;
            }

            // The stream is bound to the session's device as the event stream is: it ends before the next message once the device is
            // no longer admitted with its key and profile, and its wake-ups come from the journal, which a revocation enters. It reads
            // from where the session stands, so a stream opened again misses nothing of what its subscriptions follow.
            (EventSubscription? subscription, Problem? problem) = session.Events is { } events ? events.Open()
                : host.Service.OpenEvents(null, new EventFilter(Kinds: ["record"]), device.Principal, device.Identity, device.PublicKey, profile);
            if (subscription is null)
            {
                Problem refusal = problem ?? new Problem("unavailable", "The server stream is unavailable.", []);
                await Problem(context, refusal.Code == "unavailable" ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status401Unauthorized, refusal).ConfigureAwait(false);
                return;
            }

            try
            {
                using IDisposable listening = subscription.Listen();
                await StreamAsync(context, session, device, subscription).ConfigureAwait(false);
            }
            finally
            {
                session.Events?.Close(subscription);
            }
        }
        finally
        {
            session.CloseStream();
        }
    }

    private async Task StreamAsync(HttpContext context, McpSession session, AuthenticatedDevice device, EventSubscription subscription)
    {
        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = EventVocabulary.StreamMediaType + "; charset=utf-8";
        response.Headers.CacheControl = "no-cache, no-store";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        using var limit = new CancellationTokenSource(StreamDuration(device), host.Time);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, host.Stopping, session.Ended, limit.Token);
        try
        {
            await WriteAsync(response, ": vericairn mcp server stream\n\n", end.Token).ConfigureAwait(false);
            StreamOpened?.Invoke(session);
            McpResourceWatch? watch = session.Watch;
            if (subscription.Reset && watch is not null)
            {
                // The position the session stood at could not be honored: each subscribed resource and the listing may have changed.
                Queue(session, watch.Apply(new McpEventRound([], Reset: true)));
            }

            DateTimeOffset nextKeepAlive = DateTimeOffset.UtcNow + EventRoutes.KeepAlive;
            while (!end.IsCancellationRequested)
            {
                (EventBatch batch, McpEventRound round) = session.Events is { } events ? events.Read(subscription) : (subscription.Read(), McpEventRound.Empty);
                if (batch.Closed)
                {
                    return;
                }

                if ((TokenRefusal(device) ?? batch.Refusal) is string inactive)
                {
                    host.Log($"closed an MCP server stream of device {session.Device}: {inactive}");
                    Sessions.End(session);
                    return;
                }

                // Only events the audience check admitted reach the watch: a withheld one changes neither what is sent nor when.
                if (watch is not null)
                {
                    Queue(session, watch.Apply(round));
                    Queue(session, watch.Due());
                }

                // The session's own messages, for its device alone, sent only while the device still stands: a revocation, a rotated
                // key or a withdrawn profile ends the stream before any of them, including a notification that waited for its interval.
                // Its standing is read afresh from the records as the runtime holds them now, not from what the last derivation pass
                // published, so a revocation written since that pass already counts.
                if (session.Outbox.Reader.Count > 0 && (TokenRefusal(device) ?? subscription.Refusal() ?? StandingRefusal(session.Device, session.PublicKey, session.Principal, session.Profile)) is string withdrawn)
                {
                    host.Log($"closed an MCP server stream of device {session.Device}: {withdrawn}");
                    Sessions.End(session);
                    return;
                }

                var text = new StringBuilder();
                while (session.Outbox.Reader.TryRead(out JsonObject? message))
                {
                    text.Append("event: message\ndata: ").Append(message.ToJsonString()).Append("\n\n");
                }

                if (text.Length > 0)
                {
                    await WriteAsync(response, text.ToString(), end.Token).ConfigureAwait(false);
                }

                TimeSpan untilKeepAlive = nextKeepAlive - DateTimeOffset.UtcNow;
                if (untilKeepAlive > TimeSpan.Zero)
                {
                    using var pause = CancellationTokenSource.CreateLinkedTokenSource(end.Token);
                    Task arrived = subscription.WaitAsync(pause.Token);
                    Task queued = session.Outbox.Reader.WaitToReadAsync(pause.Token).AsTask();
                    Task alive = Task.Delay(untilKeepAlive, pause.Token);
                    Task due = watch?.NextDue() is TimeSpan wait && wait < untilKeepAlive ? Task.Delay(wait, pause.Token) : alive;
                    Task first = await Task.WhenAny(arrived, queued, due, alive).ConfigureAwait(false);
                    await pause.CancelAsync().ConfigureAwait(false);
                    if (first != alive && first.IsCompletedSuccessfully)
                    {
                        continue;
                    }
                }

                if (end.IsCancellationRequested)
                {
                    break;
                }

                if ((TokenRefusal(device) ?? subscription.Refusal()) is string refusal)
                {
                    host.Log($"closed an MCP server stream of device {session.Device}: {refusal}");
                    Sessions.End(session);
                    return;
                }

                await WriteAsync(response, ": keep-alive\n\n", end.Token).ConfigureAwait(false);
                nextKeepAlive = DateTimeOffset.UtcNow + EventRoutes.KeepAlive;
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The client left, the session ended, the hour passed or the daemon is stopping: the stream ends.
        }
    }

    /// <summary>
    /// Why a stream's device no longer stands, read afresh from the runtime's current records: not admitted with the key that opened
    /// the stream, no longer permitted its profile, or acting for another principal; null while it stands. A reading that fails is a
    /// refusal too, so nothing is sent on a standing the runtime cannot confirm.
    /// </summary>
    private string? StandingRefusal(string device, string publicKey, string principal, string profile)
    {
        DeviceStanding? standing;
        try
        {
            standing = host.Service.ReadStandings([device]).Devices.GetValueOrDefault(device);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
        {
            return $"the standing of device {device} cannot be read now: {exception.Message}";
        }

        return standing is null || standing.Admission != "admitted" ? $"Device {device} is not admitted now."
            : !string.Equals(standing.PublicKey, publicKey, StringComparison.Ordinal) ? $"Device {device} no longer holds the key that opened its stream."
            : !string.Equals(standing.Principal, principal, StringComparison.Ordinal) ? $"Device {device} no longer acts for {principal}."
            : !standing.Profiles.Contains(profile, StringComparer.Ordinal) ? $"Device {device} is no longer permitted the {profile} profile."
            : null;
    }

    private static string? TokenRefusal(AuthenticatedDevice device) =>
        device.Token is { } token && !token.Current() ? "The MCP access token is no longer valid." : null;

    private TimeSpan StreamDuration(AuthenticatedDevice device)
    {
        if (device.Token is not { } token) return StreamLimit;
        TimeSpan remaining = token.ExpiresAt - host.Time.GetUtcNow();
        return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining < StreamLimit ? remaining : StreamLimit;
    }

    /// <summary>Queues notifications for the session's stream, which sends them once it has checked the device still stands.</summary>
    private static void Queue(McpSession session, IReadOnlyList<JsonObject> notifications)
    {
        foreach (JsonObject notification in notifications)
        {
            session.Outbox.Writer.TryWrite(notification);
        }
    }

    private async Task DeleteAsync(HttpContext context, AuthenticatedDevice device, string profile)
    {
        if (await SessionAsync(context, device, profile).ConfigureAwait(false) is not McpSession session)
        {
            return;
        }

        Sessions.End(session);
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>
    /// The session a request names, checked against its protocol-version header; null after answering 400 when it names none or an
    /// unsupported version, or 404 when it names one this device does not hold.
    /// </summary>
    private async Task<McpSession?> SessionAsync(HttpContext context, AuthenticatedDevice device, string profile)
    {
        if (!context.Request.Headers.TryGetValue(SessionHeader, out StringValues named) || named.Count != 1 || string.IsNullOrWhiteSpace(named.ToString()))
        {
            await Problem(context, StatusCodes.Status400BadRequest, new Problem("invalid", "Name the session initialize opened in Mcp-Session-Id.", [])).ConfigureAwait(false);
            return null;
        }

        McpSession? session = Sessions.Find(named.ToString(), device, profile);
        if (session is null)
        {
            await Problem(context, StatusCodes.Status404NotFound, new Problem("not-found", "No such session: it ended or was never this device's. Open another with initialize.", [])).ConfigureAwait(false);
            return null;
        }

        if (context.Request.Headers.TryGetValue(VersionHeader, out StringValues version) && (version.Count != 1 || version.ToString() != session.ProtocolVersion))
        {
            await Problem(context, StatusCodes.Status400BadRequest, new Problem("invalid", $"This session speaks MCP {session.ProtocolVersion}; MCP-Protocol-Version names another.", [])).ConfigureAwait(false);
            return null;
        }

        return session;
    }

    /// <summary>
    /// Whether a request's Host names the listener the connection reached: its address and port, or on loopback localhost and its
    /// port. Any other name, including one an attacker's DNS points at this address, is refused.
    /// </summary>
    private static bool HostMatches(HttpContext context)
    {
        if (DaemonHost.OnRelay(context))
        {
            // A relay connection has no listening IP. Its authenticated inner request uses the paired address as Host.
            return context.Request.Host.HasValue;
        }

        HostString named = context.Request.Host;
        IPAddress? local = context.Connection.LocalIpAddress;
        if (!named.HasValue || named.Port is not int port || local is null || port != context.Connection.LocalPort)
        {
            return false;
        }

        string host = named.Host.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return IPAddress.IsLoopback(local);
        }

        return IPAddress.TryParse(host, out IPAddress? address) && Unscoped(address).Equals(Unscoped(local));
    }

    /// <summary>An address as compared for Host: IPv4 for an IPv4-mapped one, and an IPv6 address without its scope id.</summary>
    internal static IPAddress Unscoped(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? new IPAddress(address.GetAddressBytes()) : address;
    }

    /// <summary>Whether a request's Accept header admits a media type; an absent header admits anything, as HTTP has it.</summary>
    private static bool Accepts(HttpRequest request, string media, bool wildcard = true, bool positiveQuality = false)
    {
        if (!request.Headers.TryGetValue(HeaderNames.Accept, out StringValues accept) || StringValues.IsNullOrEmpty(accept))
        {
            return wildcard;
        }

        if (!MediaTypeHeaderValue.TryParseList(accept, out IList<MediaTypeHeaderValue>? accepted))
        {
            return false;
        }

        string family = media[..media.IndexOf('/', StringComparison.Ordinal)] + "/*";
        return accepted.Any(a => (!positiveQuality || a.Quality != 0) && (string.Equals(a.MediaType.Value, media, StringComparison.OrdinalIgnoreCase)
            || wildcard && (a.MediaType.Value == "*/*" || string.Equals(a.MediaType.Value, family, StringComparison.OrdinalIgnoreCase))));
    }

    private static JsonObject Error(JsonNode? id, int code, string message) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    private static async Task Rpc(HttpContext context, int status, JsonObject message)
    {
        byte[] payload = Encoding.UTF8.GetBytes(message.ToJsonString());
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength = payload.Length;
        await context.Response.Body.WriteAsync(payload).ConfigureAwait(false);
    }

    private static Task Problem(HttpContext context, int status, Problem problem) => DaemonHost.WriteProblemAsync(context, status, problem);

    private Task CapacityProblem(HttpContext context, string limit, string message)
    {
        if (DaemonHost.OnPublicMcp(context))
        {
            host.PublicLimits.Write(limit, McpPublicPeer.Of(context.Connection.RemoteIpAddress));
            context.Response.Headers.RetryAfter = McpPublicConnections.RetryAfter;
        }
        return Problem(context, StatusCodes.Status429TooManyRequests, new Problem("refused", message, []));
    }

    private static async Task WriteAsync(HttpResponse response, string text, CancellationToken cancellationToken)
    {
        await response.Body.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The network session one request's tools run in: the device's principal, and the signing rule of the call in flight, which the
    /// in-process routes give each operation they run.
    /// </summary>
    private sealed class NetworkSession(AuthenticatedDevice device) : IMcpNetworkSession
    {
        private readonly AsyncLocal<DeviceSigning?> current = new();

        public string Principal => device.Principal;
        public bool RuntimeSigns => device.Token is not null;
        public bool Contribute => device.Token is null || device.Token.Scope == "contribute";

        /// <summary>The rule of the call in flight; a read when none was set, so no operation ever signs on this machine.</summary>
        internal DeviceSigning Current() => current.Value ?? DeviceSigning.Read();

        public async Task<(T Result, RecordPrepared? Prepared)> RunAsync<T>(McpSigning signing, string? plan, string? signature, Func<Task<T>> operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            if (signing == McpSigning.Managed)
            {
                if (device.Token is not { Scope: "contribute" } token)
                    throw new InvalidOperationException("This request cannot sign an MCP token device's record.");

                DeviceSigning prepare = DeviceSigning.Prepare();
                current.Value = prepare;
                T prepared = await operation().ConfigureAwait(false);
                if (prepare.Prepared is not { } record || !token.Current()) return (prepared, null);

                current.Value = DeviceSigning.Sign(record.Plan, token.Sign(record.Hash));
                return (await operation().ConfigureAwait(false), null);
            }

            DeviceSigning rule = signing switch
            {
                McpSigning.Prepare => DeviceSigning.Prepare(),
                McpSigning.Sign => DeviceSigning.Sign(plan!, signature!),
                _ => DeviceSigning.Read(),
            };
            current.Value = rule;
            T result = await operation().ConfigureAwait(false);
            return (result, rule.Prepared);
        }
    }
}
