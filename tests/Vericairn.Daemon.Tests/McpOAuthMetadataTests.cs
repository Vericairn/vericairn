// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Text;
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
        AdmitAdministrator(estate, service);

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

    public static TheoryData<string> NonliteralHttpCallbacks => new()
    {
        "http://user@localhost/callback",
        "http://@localhost/callback",
        "http://localhost./callback",
        "http://localhost.example.com/callback",
        "http://localho\u017ft/callback",
        "http://loopback/callback",
        "http://127.0.0.1.nip.io/callback",
        "http://127.1/callback",
        "http://127.0.0.2/callback",
        "http://[0:0:0:0:0:0:0:1]/callback",
        "http://[::01]/callback",
    };

    public static TheoryData<string> ReservedCallbackQueries => new()
    {
        "Code=first&%63ode=second",
        "STATE=old",
        "%49SS=old",
        "Error=old",
        "ERROR%5fDESCRIPTION=old",
        "error_uri=old",
    };

    [Theory]
    [MemberData(nameof(NonliteralHttpCallbacks))]
    public async Task RegistrationRefusesNonliteralHttpCallbacks(string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AssertError(await RegisterNativeAsync(CreateOAuth(host, estate), redirect), "invalid_client_metadata");
    }

    [Theory]
    [MemberData(nameof(NonliteralHttpCallbacks))]
    public Task AuthorizationRefusesNonliteralStoredHttpCallbacks(string redirect) => AssertStoredCallbackRefusedAsync(redirect);

    [Theory]
    [MemberData(nameof(ReservedCallbackQueries))]
    public async Task RegistrationRefusesReservedCallbackQueryFields(string query)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AssertError(await RegisterNativeAsync(CreateOAuth(host, estate), "https://client.example/callback?" + query), "invalid_client_metadata");
    }

    [Theory]
    [MemberData(nameof(ReservedCallbackQueries))]
    public Task AuthorizationRefusesReservedStoredCallbackQueryFields(string query) =>
        AssertStoredCallbackRefusedAsync("https://client.example/callback?" + query);

    [Fact]
    public async Task NativeRegistrationWithoutAuthenticationAuthorizesOnAnotherPortAndShowsTheRedirectOrigin()
    {
        const string CallbackOrigin = "HTTP://LocalHost:80";
        const string Redirect = CallbackOrigin + "/callback";
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);

        Reply registered = await RegisterNativeAsync(oauth, "HTTP://LocalHost:49152/callback");
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        Assert.Equal("none", registered.Value("token_endpoint_auth_method"));
        (McpApprovalIssued? issued, string? problem) = oauth.Issue(estate.BuilderId, estate.OperatorId, "contribute", 1, null);
        Assert.True(issued is not null, problem);
        Reply landing = await SendAsync(oauth, "/oauth/authorize", query: AuthorizationQuery(registered.Value("client_id"), Redirect,
            McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16)));
        Assert.Equal(StatusCodes.Status200OK, landing.Status);
        string transaction = Transaction().Match(landing.Body).Groups[1].Value;
        Assert.NotEmpty(transaction);
        string cookie = Assert.Single(landing.Headers.SetCookie)!.Split(';', 2)[0];

        Reply consent = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "prove", ["approval_code"] = issued.Code,
        });
        Assert.Equal(StatusCodes.Status200OK, consent.Status);
        Assert.Contains("<dt>Client origin</dt><dd>" + CallbackOrigin + "</dd>", consent.Body, StringComparison.Ordinal);
        Assert.Contains("Approve only if you started this client on this device.", consent.Body, StringComparison.Ordinal);

        Reply approved = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        Assert.Equal(StatusCodes.Status302Found, approved.Status);
        Assert.StartsWith(Redirect + "?", approved.Headers.Location.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthorizationRefusesIncompatibleFetchedClientAuthentication()
    {
        const string Id = "https://client.example/metadata.json";
        const string Redirect = "https://client.example/callback";
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        string[] methods = ["private_key_jwt"];
        JsonElement unsupported = JsonSerializer.SerializeToElement(new
        {
            client_id = Id, client_name = "Fixture client", redirect_uris = new[] { Redirect },
            token_endpoint_auth_methods_supported = methods,
        });
        bool fetched = false;
        McpOAuth oauth = CreateOAuth(host, estate, id =>
        {
            fetched = true;
            return McpClientMetadata.Parse(unsupported, id, dynamic: false);
        });

        Reply response = await SendAsync(oauth, "/oauth/authorize",
            query: AuthorizationQuery(Id, Redirect, McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16)));
        Assert.True(fetched);
        AssertError(response, "invalid_client");
        Assert.False(response.Headers.ContainsKey("Location"));
    }

    [Theory]
    [InlineData("client_assertion")]
    [InlineData("client_secret")]
    public async Task TokenRefusesUnexpectedClientAuthenticationInTheForm(string field)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        Dictionary<string, string> form = InvalidCodeRequest();
        form[field] = McpTokenStore.RandomValue(32);

        Reply response = await SendAsync(CreateOAuth(host, estate), "/oauth/token", form: form);
        AssertError(response, "invalid_client");
        Assert.False(response.Headers.ContainsKey("WWW-Authenticate"));
    }

    [Theory]
    [InlineData("basic", StatusCodes.Status401Unauthorized, "Basic realm=\"MCP OAuth\"")]
    [InlineData("malformed", StatusCodes.Status400BadRequest, null)]
    [InlineData("empty", StatusCodes.Status400BadRequest, null)]
    [InlineData("multiple", StatusCodes.Status400BadRequest, null)]
    public async Task TokenRefusesUnexpectedAuthorizationHeader(string kind, int status, string? challenge)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        string basic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("client:" + McpTokenStore.RandomValue(32)));
        string[] headers = kind switch
        {
            "basic" => [basic],
            "malformed" => ["???"],
            "empty" => [string.Empty],
            "multiple" => [basic, basic],
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        Reply response = await SendAsync(CreateOAuth(host, estate), "/oauth/token", form: InvalidCodeRequest(), authorization: headers);
        Assert.Equal(status, response.Status);
        Assert.Equal("invalid_client", response.Value("error"));
        Assert.Equal(challenge, response.Headers.WWWAuthenticate.SingleOrDefault());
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

    private static McpOAuth CreateOAuth(DaemonHost host, TestEstate estate, Func<string, McpClientMetadata?>? readMetadata = null) => new(host,
        new McpPublicEndpoint(Authority, string.Empty, string.Empty), Directory.CreateDirectory(OAuthState(estate)).FullName,
        new FileKeyStore(VericairnHome.Path()),
        (id, _) => Task.FromResult((readMetadata ?? PublishedMetadata)(id)));

    private static void AdmitAdministrator(TestEstate estate, EstateService service)
    {
        WriteOutcome admin = service.DeviceCreate(new(estate.OperatorId, "Test administrator", "file"));
        Assert.True(admin.Ok, admin.Problem?.Message);
        WriteOutcome admitted = service.DeviceAdmit(new(admin.Written!.Id, estate.OperatorId, "Test first authority."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
    }

    private static Task<Reply> RegisterNativeAsync(McpOAuth oauth, string redirect) => SendAsync(oauth, "/oauth/register", json: new
    {
        client_name = "Fixture client", application_type = "native", redirect_uris = new[] { redirect },
    });

    private static async Task AssertStoredCallbackRefusedAsync(string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        string directory = Directory.CreateDirectory(OAuthState(estate)).FullName;
        var registry = new McpClientRegistry(directory, host.Time);
        string id = McpTokenStore.RandomValue(24);
        // Seed an approved registration without re-running today's registration validator.
        Assert.True(registry.Add(new McpClientMetadata(id, "Stored client", [redirect], "native"), IPAddress.Loopback));
        registry.Use(id, host.Time.GetUtcNow().AddDays(1));
        var reloaded = new McpClientRegistry(directory, host.Time);
        McpClientMetadata stored = Assert.IsType<McpClientMetadata>(reloaded.Find(id));
        Assert.Equal(redirect, Assert.Single(stored.Redirects));

        Reply response = await SendAsync(CreateOAuth(host, estate), "/oauth/authorize",
            query: AuthorizationQuery(id, redirect, McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16)));
        AssertError(response, "invalid_request");
        Assert.False(response.Headers.ContainsKey("Location"));
    }

    private static Dictionary<string, string> InvalidCodeRequest() => new()
    {
        ["grant_type"] = "authorization_code", ["client_id"] = ChatGptId, ["code"] = McpTokenStore.RandomValue(32),
        ["redirect_uri"] = ChatGptRedirect, ["resource"] = Resource, ["code_verifier"] = McpTokenStore.RandomValue(32),
    };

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
        Dictionary<string, string>? form = null, string? access = null, object? json = null, string[]? authorization = null)
    {
        CancellationToken stop = TestContext.Current.CancellationToken;
        var http = new DefaultHttpContext { RequestAborted = stop };
        using var body = new MemoryStream();
        http.Response.Body = body;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString(Authority);
        http.Request.Path = path;
        using HttpContent? content = form is not null ? new FormUrlEncodedContent(form) : json is null ? null : JsonContent.Create(json);
        http.Request.Method = content is null ? HttpMethods.Get : HttpMethods.Post;
        if (query is not null) http.Request.QueryString = new QueryString(query);
        if (cookie is not null)
        {
            http.Request.Headers.Cookie = cookie;
            http.Request.Headers.Origin = Issuer;
        }
        if (access is not null) http.Request.Headers.Authorization = "Bearer " + access;
        if (authorization is not null) http.Request.Headers.Authorization = authorization;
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
