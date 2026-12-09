// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon;

/// <summary>Single-use browser and code-exchange state. A browser must retain its secure transaction cookie across the two forms.</summary>
internal sealed class McpBrowserAuthorization(TimeProvider clock, string issuer)
{
    private const int Limit = 256;
    private const int PendingPeerLimit = 8;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly object gate = new();
    private readonly Dictionary<string, McpBrowserFlow> flows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpCodeExchange> exchanges = new(StringComparer.Ordinal);

    internal string? Begin(HttpContext http, McpAuthorizationRequest request)
    {
        lock (gate)
        {
            Prune();
            IPAddress peer = McpPublicPeer.Of(http.Connection.RemoteIpAddress);
            if (flows.Count >= Limit || flows.Values.Count(f => f.Peer.Equals(peer)) >= PendingPeerLimit) return null;

            string id = McpTokenStore.RandomValue(18);
            string cookie = McpTokenStore.RandomValue(24);
            flows.Add(id, new McpBrowserFlow(request, McpTokenStore.Hash(cookie), clock.GetUtcNow() + Lifetime, peer));
            http.Response.Cookies.Append(Cookie(id), cookie, new CookieOptions
            {
                Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = Lifetime, Path = "/",
            });
            return id;
        }
    }

    internal McpBrowserFlow? Flow(HttpContext context, string id)
    {
        if (id.Length != 24 || !McpTokenStore.IsUrlValue(id)) return null;
        lock (gate)
        {
            Prune();
            if (!flows.TryGetValue(id, out McpBrowserFlow? flow)
                || !context.Request.Cookies.TryGetValue(Cookie(id), out string? cookie)
                || flow.Cookie != McpTokenStore.Hash(cookie))
            {
                return null;
            }

            return flow;
        }
    }

    internal bool Confirm(string id, McpBrowserFlow flow, McpApproval approval)
    {
        lock (gate)
        {
            Prune();
            if (!flows.TryGetValue(id, out McpBrowserFlow? current) || current != flow || current.Approval is not null) return false;
            flows[id] = current with { Approval = approval };
            return true;
        }
    }

    internal bool Consume(string id, McpBrowserFlow flow)
    {
        lock (gate)
        {
            Prune();
            if (flows.GetValueOrDefault(id) != flow) return false;
            flows.Remove(id);
            return true;
        }
    }

    internal async Task<string?> CompleteAsync(HttpContext http, string id, McpBrowserFlow flow,
        Func<McpTokenGrant?> admit, Action<McpTokenGrant> complete, Action<McpTokenGrant> rollback)
    {
        var ready = new TaskCompletionSource<McpTokenGrant?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string hash;
        string location;
        lock (gate)
        {
            Prune();
            if (flows.GetValueOrDefault(id) != flow) return "invalid_request";
            if (exchanges.Count >= Limit) return "temporarily_unavailable";

            http.RequestAborted.ThrowIfCancellationRequested();
            string secret = McpTokenStore.RandomValue(32);
            location = RedirectLocation(flow.Request, secret, null);
            hash = McpTokenStore.Hash(secret);
            // A pending exchange reserves its slot before admission. It expires only after delivery.
            exchanges.Add(hash, new McpCodeExchange(flow.Request, ready.Task));
            flows.Remove(id);
        }

        McpTokenGrant? grant = null;
        try
        {
            grant = admit();
            if (grant is null) return "access_denied";

            http.RequestAborted.ThrowIfCancellationRequested();
            http.Response.Redirect(location);
            await http.Response.CompleteAsync().ConfigureAwait(false);
            complete(grant);
            lock (gate)
            {
                exchanges[hash] = exchanges[hash] with { Until = clock.GetUtcNow() + TimeSpan.FromMinutes(5) };
                ready.SetResult(grant);
            }

            return null;
        }
        finally
        {
            if (!ready.Task.IsCompleted)
            {
                lock (gate) exchanges.Remove(hash);
                try
                {
                    if (grant is not null) rollback(grant);
                }
                finally
                {
                    ready.SetResult(null);
                }
            }
        }
    }

    internal async Task<McpTokenGrant?> ExchangeAsync(string secret, string client, string redirect, string resource, string verifier,
        CancellationToken cancellationToken)
    {
        if (secret.Length != 43 || verifier.Length is < 43 or > 128 || verifier.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '~')))
        {
            return null;
        }

        string hash = McpTokenStore.Hash(secret);
        McpCodeExchange found;
        lock (gate)
        {
            Prune();
            if (!exchanges.TryGetValue(hash, out McpCodeExchange? exchange) || exchange.Request.Client.Id != client
                || exchange.Request.Redirect != redirect || exchange.Request.Challenge != McpTokenStore.Hash(verifier))
            {
                return null;
            }

            found = exchange;
        }

        // The browser can receive the callback before the listener reports delivery.
        McpTokenGrant? grant = await found.Grant.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (grant is null || grant.Resource != resource) return null;

        lock (gate)
        {
            Prune();
            return exchanges.Remove(hash) ? grant : null;
        }
    }

    internal void Redirect(HttpContext http, McpAuthorizationRequest request, string? code, string? error)
    {
        http.RequestAborted.ThrowIfCancellationRequested();
        http.Response.Redirect(RedirectLocation(request, code, error));
    }

    private string RedirectLocation(McpAuthorizationRequest request, string? code, string? error)
    {
        var values = new Dictionary<string, string?> { ["iss"] = issuer };
        if (request.State is not null) values["state"] = request.State;
        if (code is not null) values["code"] = code;
        if (error is not null) values["error"] = error;
        return QueryHelpers.AddQueryString(request.Redirect, values);
    }

    internal static Task ErrorPageAsync(HttpContext http, int status, string error)
    {
        http.Response.Headers.Remove("Location");
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/html; charset=utf-8";
        return http.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>MCP authorization failed</title>"
            + "<h1>MCP authorization failed</h1><p>" + WebUtility.HtmlEncode(error)
            + "</p><p>Return to the client and start authorization again.</p></html>", http.RequestAborted);
    }

    internal static Task PageAsync(HttpContext http, string id, PairingPlan? estate = null, McpApproval? approval = null, McpClientMetadata? client = null, string? redirect = null, bool denied = false)
    {
        static string Escape(string value) => WebUtility.HtmlEncode(value);
        static string Origin(Uri uri) => new UriBuilder(uri) { Host = uri.IdnHost }.Uri.GetLeftPart(UriPartial.Authority);

        string? callbackOrigin = redirect is null ? null : McpClientMetadata.RedirectOrigin(redirect);
        bool loopback = redirect is not null && McpClientMetadata.IsLocalConsentRedirect(redirect);
        string origin = client is not null && Uri.TryCreate(client.Id, UriKind.Absolute, out Uri? identifier)
            ? Origin(identifier)
            : callbackOrigin ?? string.Empty;
        string callback = callbackOrigin is null || callbackOrigin == origin
            ? string.Empty : "<dt>" + (loopback ? "Local callback" : "Callback origin") + "</dt><dd>" + Escape(callbackOrigin) + "</dd>";
        string localWarning = loopback ? "<p>Approve only if you started this client on this device.</p>" : string.Empty;
        string message = denied ? "<p>The approval code could not be used.</p>" : string.Empty;
        string prompt = estate is null || approval is null || client is null
            ? "<label>Approval code <input name=\"approval_code\" required autocomplete=\"off\"></label> <button name=\"action\" value=\"prove\">Continue</button>"
            : "<dl><dt>Estate</dt><dd>" + Escape(estate.EstateName ?? estate.Estate) + "</dd><dt>Principal</dt><dd>"
                + Escape(estate.PrincipalName ?? estate.Principal) + "</dd><dt>Client</dt><dd><bdi>" + Escape(client.Name)
                + "</bdi></dd><dt>Client origin</dt><dd>" + Escape(origin) + "</dd>" + callback
                + "<dt>Scope</dt><dd>" + Escape(approval.Scope) + "</dd><dt>Expires</dt><dd>" + Escape(RecordParser.FormatTimestamp(approval.ExpiresAt))
                + "</dd></dl>" + localWarning + "<p>Tool results go to this client and any model it uses.</p>"
                + "<button name=\"action\" value=\"approve\">Approve</button> <button name=\"action\" value=\"deny\">Deny</button>";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        // A same-origin form POST must carry the issuer Origin. Never send the page URL to the client callback.
        http.Response.Headers["Referrer-Policy"] = "same-origin";
        http.Response.ContentType = "text/html; charset=utf-8";
        return http.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Authorize MCP client</title>"
            + "<h1>Authorize MCP client</h1>" + message + "<form method=\"post\" action=\"/oauth/authorize\"><input type=\"hidden\" name=\"transaction\" value=\""
            + id + "\">" + prompt + "</form></html>", http.RequestAborted);
    }

    private void Prune()
    {
        DateTimeOffset now = clock.GetUtcNow();
        foreach ((string id, McpBrowserFlow flow) in flows)
        {
            if (flow.Until <= now) flows.Remove(id);
        }

        foreach ((string id, McpCodeExchange exchange) in exchanges)
        {
            if (exchange.Until <= now) exchanges.Remove(id);
        }
    }

    private static string Cookie(string id) => "__Host-vc-mcp-" + id;
}

internal sealed record McpBrowserFlow(McpAuthorizationRequest Request, string Cookie, DateTimeOffset Until, IPAddress Peer,
    McpApproval? Approval = null);
internal sealed record McpCodeExchange(McpAuthorizationRequest Request, Task<McpTokenGrant?> Grant, DateTimeOffset? Until = null);
internal sealed record McpAuthorizationRequest(
    McpClientMetadata Client, string Redirect, string Challenge, string? Scope, string? State, bool IncludesRead = false);
