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
    private readonly Dictionary<string, McpDenialReturn> denials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpCodeExchange> exchanges = new(StringComparer.Ordinal);

    internal string? Begin(HttpContext http, McpAuthorizationRequest request) => Begin(http, request, out _);

    internal string? Begin(HttpContext http, McpAuthorizationRequest request, out string? limit)
    {
        lock (gate)
        {
            Prune();
            IPAddress peer = McpPublicPeer.Of(http.Connection.RemoteIpAddress);
            limit = flows.Count >= Limit ? "pending-authorizations-total"
                : flows.Values.Count(f => f.Peer.Equals(peer)) >= PendingPeerLimit ? "pending-authorizations-peer"
                : null;
            if (limit is not null) return null;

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
        string? cookieHash = BrowserCookieHash(context, id);
        if (cookieHash is null) return null;
        lock (gate)
        {
            Prune();
            return flows.TryGetValue(id, out McpBrowserFlow? flow) && flow.Cookie == cookieHash ? flow : null;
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

    internal bool Decline(string id, McpBrowserFlow flow)
    {
        lock (gate)
        {
            Prune();
            if (flows.GetValueOrDefault(id) != flow) return false;

            denials.Add(id, new McpDenialReturn(flow.Request.Redirect, flow.Request.State, flow.Cookie, flow.Until));
            flows.Remove(id);
            return true;
        }
    }

    internal (string? Location, McpTokenGrant? Grant, string? Error, bool AtCapacity) Commit(string id, McpBrowserFlow flow,
        Func<McpTokenGrant?> persist, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            Prune();
            if (flows.GetValueOrDefault(id) != flow) return (null, null, "invalid_request", false);
            if (exchanges.Count >= Limit) return (null, null, "temporarily_unavailable", true);

            cancellationToken.ThrowIfCancellationRequested();
            string secret = McpTokenStore.RandomValue(32);
            string location = RedirectLocation(flow.Request.Redirect, flow.Request.State, secret, null);
            string hash = McpTokenStore.Hash(secret);
            if (exchanges.ContainsKey(hash)) return (null, null, "temporarily_unavailable", false);
            exchanges.EnsureCapacity(exchanges.Count + 1);
            flows.Remove(id);

            // Admission, registration and code storage finish under this gate before any response can expose the code.
            McpTokenGrant? grant = persist();
            if (grant is null) return (null, null, "access_denied", false);

            DateTimeOffset until = clock.GetUtcNow().AddMinutes(5);
            exchanges.Add(hash, new McpCodeExchange(flow.Request, grant, until < grant.ExpiresAt ? until : grant.ExpiresAt));
            return (location, grant, null, false);
        }
    }

    internal (McpTokenResponse? Response, string? Device, bool AtCapacity) Exchange(
        string secret, string client, string redirect, string resource, string verifier,
        Func<McpTokenGrant, (McpTokenResponse? Response, bool AtCapacity)> issue)
    {
        if (secret.Length != 43 || verifier.Length is < 43 or > 128 || verifier.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '~')))
        {
            return default;
        }

        string hash = McpTokenStore.Hash(secret);
        lock (gate)
        {
            Prune();
            if (!exchanges.TryGetValue(hash, out McpCodeExchange? exchange) || exchange.Request.Client.Id != client
                || exchange.Request.Redirect != redirect || exchange.Request.Challenge != McpTokenStore.Hash(verifier)
                || exchange.Grant.Resource != resource)
            {
                return default;
            }

            bool atCapacity = false;
            try
            {
                // Keep concurrent exchanges of this code serialized through token-family creation.
                (McpTokenResponse? response, atCapacity) = issue(exchange.Grant);
                return (response, response is not null ? exchange.Grant.Device : null, atCapacity);
            }
            finally
            {
                // A capacity refusal guarantees that no family was created and the code can be retried.
                if (!atCapacity) exchanges.Remove(hash);
            }
        }
    }

    internal bool TryReturnDenied(HttpContext http, string id)
    {
        string? cookieHash = BrowserCookieHash(http, id);
        if (cookieHash is null) return false;

        McpDenialReturn? denial;
        lock (gate)
        {
            Prune();
            if (!denials.TryGetValue(id, out denial) || denial.Cookie != cookieHash) return false;
            denials.Remove(id);
        }

        http.RequestAborted.ThrowIfCancellationRequested();
        http.Response.Redirect(RedirectLocation(denial.Redirect, denial.State, null, "access_denied"));
        return true;
    }

    private string RedirectLocation(string redirect, string? state, string? code, string? error)
    {
        var values = new Dictionary<string, string?> { ["iss"] = issuer };
        if (state is not null) values["state"] = state;
        if (code is not null) values["code"] = code;
        if (error is not null) values["error"] = error;
        return QueryHelpers.AddQueryString(redirect, values);
    }

    internal static Task ErrorPageAsync(HttpContext http, int status, string error, bool retryLater = false)
    {
        http.Response.Headers.Remove("Location");
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/html; charset=utf-8";
        string nextStep = retryLater
            ? "The runtime is busy. Wait before returning to the client to start authorization again."
            : "Return to the client and start authorization again.";
        return http.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>MCP authorization failed</title>"
            + "<h1>MCP authorization failed</h1><p>" + WebUtility.HtmlEncode(error)
            + "</p><p>" + nextStep + "</p></html>", http.RequestAborted);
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
        return FormPageAsync(http, id, "Authorize MCP client", message, prompt);
    }

    internal static Task DeclinedPageAsync(HttpContext http, string id, McpAuthorizationRequest request)
    {
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        string message = "<p>Access was declined for <bdi>" + WebUtility.HtmlEncode(request.Client.Name)
            + "</bdi>.</p><p>Callback origin: <bdi>" + WebUtility.HtmlEncode(McpClientMetadata.RedirectOrigin(request.Redirect)) + "</bdi>.</p>";
        return FormPageAsync(http, id, "MCP access declined", message,
            "<button name=\"action\" value=\"return\">Return to client</button>");
    }

    private static Task FormPageAsync(HttpContext http, string id, string title, string message, string prompt)
    {
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        // A same-origin form POST must carry the issuer Origin. Never send the page URL to the client callback.
        http.Response.Headers["Referrer-Policy"] = "same-origin";
        http.Response.ContentType = "text/html; charset=utf-8";
        return http.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>" + title + "</title>"
            + "<h1>" + title + "</h1>" + message + "<form method=\"post\" action=\"/oauth/authorize\"><input type=\"hidden\" name=\"transaction\" value=\""
            + id + "\">" + prompt + "</form></html>", http.RequestAborted);
    }

    private void Prune()
    {
        DateTimeOffset now = clock.GetUtcNow();
        foreach ((string id, McpBrowserFlow flow) in flows)
        {
            if (flow.Until <= now) flows.Remove(id);
        }

        foreach ((string id, McpDenialReturn denial) in denials)
        {
            if (denial.Until <= now) denials.Remove(id);
        }

        foreach ((string id, McpCodeExchange exchange) in exchanges)
        {
            if (exchange.Until <= now) exchanges.Remove(id);
        }
    }

    private static string? BrowserCookieHash(HttpContext http, string id) =>
        id.Length == 24 && McpTokenStore.IsUrlValue(id) && http.Request.Cookies.TryGetValue(Cookie(id), out string? cookie)
            ? McpTokenStore.Hash(cookie) : null;

    private static string Cookie(string id) => "__Host-vc-mcp-" + id;

    private sealed record McpDenialReturn(string Redirect, string? State, string Cookie, DateTimeOffset Until);
}

internal sealed record McpBrowserFlow(McpAuthorizationRequest Request, string Cookie, DateTimeOffset Until, IPAddress Peer,
    McpApproval? Approval = null);
internal sealed record McpCodeExchange(McpAuthorizationRequest Request, McpTokenGrant Grant, DateTimeOffset Until);
internal sealed record McpAuthorizationRequest(
    McpClientMetadata Client, string Redirect, string Challenge, string? Scope, string? State, bool IncludesRead = false);
