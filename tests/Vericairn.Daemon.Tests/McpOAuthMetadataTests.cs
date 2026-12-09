// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

public sealed partial class McpOAuthMetadataTests
{
    private const string Authority = "runtime.example:8443";
    private const string Issuer = "https://" + Authority;
    private const string Resource = Issuer + "/mcp";
    internal const string ChatGptId = "https://chatgpt.com/oauth/client.json";
    internal const string ChatGptRedirect = "https://chatgpt.com/connector_platform_oauth_redirect";
    internal const string ClaudeId = "https://claude.ai/oauth/claude-code-client-metadata";
    private const string ClaudeRedirect = "http://localhost:53641/callback";

    [Theory]
    [InlineData(ChatGptId, ChatGptRedirect, "ChatGPT", "https://chatgpt.com")]
    [InlineData(ClaudeId, ClaudeRedirect, "Claude Code", "https://claude.ai")]
    public async Task PublishedClientAuthorizesExchangesRefreshesAndLosesAccessOnRevocation(
        string id, string redirect, string name, string origin)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        EstateService service = host.Service;
        WriteOutcome admin = service.DeviceCreate(new(estate.OperatorId, "Test administrator", "file"));
        Assert.True(admin.Ok, admin.Problem?.Message);
        WriteOutcome admitted = service.DeviceAdmit(new(admin.Written!.Id, estate.OperatorId, "Test first authority."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);

        McpOAuth oauth = CreateOAuth(host, estate);
        (McpApprovalIssued? issued, string? problem) = oauth.Issue(estate.BuilderId, estate.OperatorId, "contribute", 1, null);
        Assert.True(issued is not null, problem);
        string verifier = McpTokenStore.RandomValue(32);
        string state = McpTokenStore.RandomValue(16);
        string query = AuthorizationQuery(id, redirect, verifier, state);
        if (id == ClaudeId) query += "&ui_locales=en";
        Reply landing = await SendAsync(oauth, "/oauth/authorize", query: query);
        Assert.Equal(StatusCodes.Status200OK, landing.Status);
        Assert.Contains("Approval code", landing.Body, StringComparison.Ordinal);
        string transaction = Transaction().Match(landing.Body).Groups[1].Value;
        Assert.NotEmpty(transaction);
        string cookie = landing.Headers.SetCookie.Single()!.Split(';', 2)[0];

        Reply consent = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "prove", ["approval_code"] = issued.Code,
        });
        Assert.Equal(StatusCodes.Status200OK, consent.Status);
        Assert.Contains("<bdi>" + name + "</bdi>", consent.Body, StringComparison.Ordinal);
        Assert.Contains("<dt>Client origin</dt><dd>" + origin + "</dd>", consent.Body, StringComparison.Ordinal);
        Assert.Contains("<dt>Scope</dt><dd>contribute</dd>", consent.Body, StringComparison.Ordinal);
        if (id == ClaudeId)
        {
            Assert.Contains("<dt>Local callback</dt><dd>http://localhost:53641</dd>", consent.Body, StringComparison.Ordinal);
            Assert.Contains("Approve only if you started this client on this device.", consent.Body, StringComparison.Ordinal);
        }

        Reply approved = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        Assert.Equal(StatusCodes.Status302Found, approved.Status);
        string location = approved.Headers.Location.ToString();
        Assert.StartsWith(redirect + "?", location, StringComparison.Ordinal);
        var callback = QueryHelpers.ParseQuery(new Uri(location).Query);
        Assert.Equal(Issuer, callback["iss"].ToString());
        Assert.Equal(state, callback["state"].ToString());
        string code = Assert.Single(callback["code"])!;
        Assert.NotEmpty(code);

        var exchange = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = id, ["code"] = code,
            ["redirect_uri"] = redirect, ["resource"] = Resource,
        };
        AssertError(await SendAsync(oauth, "/oauth/token", form: exchange), "invalid_grant");
        exchange["code_verifier"] = verifier;
        if (id == ClaudeId)
        {
            exchange["redirect_uri"] = "http://localhost:53642/callback";
            AssertError(await SendAsync(oauth, "/oauth/token", form: exchange), "invalid_grant");
            exchange["redirect_uri"] = redirect;
        }
        else
        {
            exchange["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
            exchange["client_assertion"] = McpTokenStore.RandomValue(32);
            AssertError(await SendAsync(oauth, "/oauth/token", form: exchange), "invalid_client");
            exchange.Remove("client_assertion");
            AssertError(await SendAsync(oauth, "/oauth/token", form: exchange), "invalid_client");
            exchange.Remove("client_assertion_type");
        }

        Reply exchanged = await SendAsync(oauth, "/oauth/token", form: exchange);
        Assert.Equal(StatusCodes.Status200OK, exchanged.Status);
        Assert.Equal("contribute", exchanged.Value("scope"));
        var refresh = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = id,
            ["refresh_token"] = exchanged.Value("refresh_token"), ["resource"] = Resource,
        };
        Reply refreshed = await SendAsync(oauth, "/oauth/token", form: refresh);
        Assert.Equal(StatusCodes.Status200OK, refreshed.Status);
        Assert.NotEqual(refresh["refresh_token"], refreshed.Value("refresh_token"));
        string access = refreshed.Value("access_token");
        Assert.Equal(StatusCodes.Status204NoContent, (await SendAsync(oauth, "/mcp", access: access)).Status);

        var device = Assert.Single(service.Devices(), row => row.Profiles?.Contains(McpOAuth.Profile, StringComparer.Ordinal) == true);
        Assert.Equal(estate.BuilderId, device.Principal);
        WriteOutcome revoked = service.DeviceRevoke(new(device.Id, estate.OperatorId, "End the test authorization."));
        Assert.True(revoked.Ok, revoked.Problem?.Message);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await SendAsync(oauth, "/mcp", access: access)).Status);
        refresh["refresh_token"] = refreshed.Value("refresh_token");
        AssertError(await SendAsync(oauth, "/oauth/token", form: refresh), "invalid_grant");
    }

    [Theory]
    [InlineData(ClaudeId, "http://localhost:53641/other")]
    [InlineData(ClaudeId, "http://[::1]:53641/callback")]
    [InlineData(ChatGptId, "https://chatgpt.com:53641/connector_platform_oauth_redirect")]
    public async Task AuthorizationRefusesUnregisteredCallbacks(string id, string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        Reply response = await SendAsync(CreateOAuth(host, estate), "/oauth/authorize",
            query: AuthorizationQuery(id, redirect, McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16)));
        AssertError(response, "invalid_request");
        Assert.False(response.Headers.ContainsKey("Location"));
    }

    [Theory]
    [InlineData("http://localhost/callback", "http://localhost:49152/callback", true)]
    [InlineData("http://127.0.0.1:127/callback", "http://127.0.0.1:65535/callback", true)]
    [InlineData("http://[::1]/callback?name=value", "http://[::1]:49152/callback?name=value", true)]
    [InlineData("http://localhost/callback?x=1", "http://localhost:49152/callback?x=2", false)]
    [InlineData("http://localhost/callback", "http://LOCALHOST:49152/callback", false)]
    [InlineData("http://localhost/callback", "http://localhost:49152/a/../callback", false)]
    [InlineData("http://localhost/callback", "http://localhost:49152/%63allback", false)]
    [InlineData("http://localhost/callback", "https://localhost:49152/callback", false)]
    [InlineData("https://localhost/callback", "https://localhost:49152/callback", false)]
    [InlineData("http://localhost/callback", "http://localhost:65536/callback", false)]
    public void RedirectPortExceptionPreservesTheRestOfTheOriginalUri(string registered, string requested, bool matches)
    {
        var client = new McpClientMetadata(ClaudeId, "Fixture client", [registered], "native");
        Assert.Equal(matches, client.MatchesRedirect(requested));
    }

    private static DaemonHost CreateHost(TestEstate estate) =>
        new(EstateService.Open(estate.Root), Path.Combine(OAuthState(estate), "endpoint.json"), OAuthState(estate),
            new DaemonOptions { Mcp = true }, certificates: null, identity: null);

    private static string OAuthState(TestEstate estate) => Path.Combine(estate.Root, "oauth-state");

    private static McpOAuth CreateOAuth(DaemonHost host, TestEstate estate) => new(host,
        new McpPublicEndpoint(Authority, string.Empty, string.Empty), Directory.CreateDirectory(OAuthState(estate)).FullName,
        new FileKeyStore(VericairnHome.Path()),
        (id, _) => Task.FromResult(PublishedMetadata(id)));

    internal static McpClientMetadata? PublishedMetadata(string id)
    {
        string? filename = id switch
        {
            ChatGptId => "chatgpt-client.json",
            ClaudeId => "claude-code-client.json",
            _ => null,
        };
        if (filename is null) return null;
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", filename)));
        return McpClientMetadata.Parse(document.RootElement, id, dynamic: false);
    }

    private static string AuthorizationQuery(string id, string redirect, string verifier, string state) =>
        QueryHelpers.AddQueryString(string.Empty, new Dictionary<string, string?>
        {
            ["client_id"] = id, ["redirect_uri"] = redirect, ["response_type"] = "code", ["resource"] = Resource,
            ["scope"] = "read contribute", ["code_challenge"] = McpTokenStore.Hash(verifier),
            ["code_challenge_method"] = "S256", ["state"] = state, ["ui_locales"] = "en-US",
        });

    private static async Task<Reply> SendAsync(McpOAuth oauth, string path, string? query = null, string? cookie = null,
        Dictionary<string, string>? form = null, string? access = null)
    {
        CancellationToken stop = TestContext.Current.CancellationToken;
        var http = new DefaultHttpContext { RequestAborted = stop };
        using var body = new MemoryStream();
        http.Response.Body = body;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString(Authority);
        http.Request.Path = path;
        http.Request.Method = form is null ? HttpMethods.Get : HttpMethods.Post;
        if (query is not null) http.Request.QueryString = new QueryString(query);
        if (cookie is not null)
        {
            http.Request.Headers.Cookie = cookie;
            http.Request.Headers.Origin = Issuer;
        }
        if (access is not null) http.Request.Headers.Authorization = "Bearer " + access;
        using var content = form is null ? null : new FormUrlEncodedContent(form);
        if (content is not null)
        {
            http.Request.ContentType = content.Headers.ContentType!.ToString();
            http.Request.Body = await content.ReadAsStreamAsync(stop);
        }

        await oauth.InvokeAsync(http, request =>
        {
            Assert.IsType<AuthenticatedDevice>(request.Items[RequestAuthenticator.DeviceItem]);
            request.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        body.Position = 0;
        using var reader = new StreamReader(body);
        return new Reply(http.Response.StatusCode, http.Response.Headers, await reader.ReadToEndAsync(stop));
    }

    private static void AssertError(Reply response, string error)
    {
        Assert.Equal(StatusCodes.Status400BadRequest, response.Status);
        Assert.Equal(error, response.Value("error"));
    }

    [GeneratedRegex("name=\"transaction\" value=\"([A-Za-z0-9_-]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Transaction();

    private sealed record Reply(int Status, IHeaderDictionary Headers, string Body)
    {
        internal string Value(string name) => JsonSerializer.Deserialize<JsonElement>(Body).GetProperty(name).GetString()!;
    }
}
