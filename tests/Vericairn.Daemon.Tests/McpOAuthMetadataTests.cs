// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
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
    private const string CodexId = "https://chatgpt.com/oauth/codex/client.json";
    private const string CodexRedirect = "http://127.0.0.1:53641/callback";

    [Theory]
    [InlineData(ChatGptId, ChatGptRedirect, "ChatGPT", "https://chatgpt.com")]
    [InlineData(ClaudeId, ClaudeRedirect, "Claude Code", "https://claude.ai")]
    [InlineData(CodexId, CodexRedirect, "Codex", "https://chatgpt.com")]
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
        if (id is ClaudeId or CodexId)
        {
            Assert.Contains("<dt>Local callback</dt><dd>" + new Uri(redirect).GetLeftPart(UriPartial.Authority) + "</dd>",
                consent.Body, StringComparison.Ordinal);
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
        if (id is ClaudeId or CodexId)
        {
            exchange["redirect_uri"] = new UriBuilder(redirect) { Port = 53642 }.Uri.AbsoluteUri;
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
        Assert.Equal("Bearer", exchanged.Value("token_type"));
        Assert.Equal("contribute", exchanged.Value("scope"));
        var refresh = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = id,
            ["refresh_token"] = exchanged.Value("refresh_token"), ["resource"] = Resource,
        };
        Reply refreshed = await SendAsync(oauth, "/oauth/token", form: refresh);
        Assert.Equal(StatusCodes.Status200OK, refreshed.Status);
        Assert.Equal("Bearer", refreshed.Value("token_type"));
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
        AssertAuthorizationError(response, StatusCodes.Status400BadRequest, "invalid_request");
    }

    [Fact]
    public async Task FetchedMetadataAuthorizationErrorsStayOnTheRuntimePage()
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        McpOAuth oauth = CreateOAuth(host, estate);
        string query = AuthorizationQuery(ChatGptId, ChatGptRedirect, McpTokenStore.RandomValue(32), "test-state", "invalid");
        Reply response = await SendAsync(oauth, "/oauth/authorize", query: query);
        AssertAuthorizationError(response, StatusCodes.Status400BadRequest, "invalid_scope");
        Assert.False(response.Headers.ContainsKey("Set-Cookie"));
    }

    [Theory]
    [InlineData("https://client.example/callback", "https://client.example/callback")]
    [InlineData("http://localhost:49152/callback?from=client%2Fapp", "http://localhost:49153/callback?from=client%2Fapp")]
    public async Task DynamicErrorsRequireThisBrowsersProofAndUseItsExactCallback(string registeredRedirect, string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        Reply registered = await RegisterNativeAsync(oauth, registeredRedirect);
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        string client = registered.Value("client_id");
        string verifier = McpTokenStore.RandomValue(32);
        const string State = "test state&choice=+";
        string InvalidQuery(string callback) => AuthorizationQuery(client, callback, verifier, State, "invalid");

        Reply pending = await SendAsync(oauth, "/oauth/authorize", query: InvalidQuery(redirect));
        AssertAuthorizationError(pending, StatusCodes.Status400BadRequest, "invalid_scope");
        Assert.False(pending.Headers.ContainsKey("Set-Cookie"));
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, client, registeredRedirect, verifier, State);
        Reply completed = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        Assert.Equal(StatusCodes.Status302Found, completed.Status);

        McpOAuth restarted = CreateOAuth(host, estate);
        Reply earlyError = await SendAsync(restarted, "/oauth/authorize", query: InvalidQuery(redirect));
        AssertAuthorizationError(earlyError, StatusCodes.Status400BadRequest, "invalid_scope");
        Assert.False(earlyError.Headers.ContainsKey("Set-Cookie"));

        (transaction, cookie) = await BeginApprovalAsync(restarted, client, redirect, verifier, State);
        var denial = new Dictionary<string, string> { ["transaction"] = transaction, ["action"] = "deny" };
        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: denial),
            StatusCodes.Status403Forbidden, "access_denied");

        (transaction, cookie) = await ProveApprovalAsync(restarted, estate, client, redirect, verifier, State);
        denial["transaction"] = transaction;
        var returnToClient = new Dictionary<string, string> { ["transaction"] = transaction, ["action"] = "return" };
        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: returnToClient),
            StatusCodes.Status400BadRequest, "invalid_request");
        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie + "x", form: denial),
            StatusCodes.Status400BadRequest, "invalid_request");

        Reply denied = await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: denial);
        Assert.False(denied.Headers.ContainsKey("Location"));
        Assert.False(denied.Headers.ContainsKey("Refresh"));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.Status);
        Assert.Equal("text/html; charset=utf-8", denied.Headers.ContentType.ToString());
        Assert.Contains("Access was declined for <bdi>Fixture client</bdi>", denied.Body, StringComparison.Ordinal);
        Assert.Contains("Callback origin: <bdi>" + new Uri(redirect).GetLeftPart(UriPartial.Authority) + "</bdi>", denied.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<meta http-equiv", denied.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<form method=\"post\" action=\"/oauth/authorize\">", denied.Body, StringComparison.Ordinal);
        Assert.Equal("<button name=\"action\" value=\"return\">Return to client</button>",
            Assert.Single(Regex.Matches(denied.Body, "<button[^>]*>[^<]*</button>")).Value);
        returnToClient["transaction"] = Transaction().Match(denied.Body).Groups[1].Value;

        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: denial),
            StatusCodes.Status400BadRequest, "invalid_request");
        denial["action"] = "approve";
        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: denial),
            StatusCodes.Status400BadRequest, "invalid_request");
        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie + "x", form: returnToClient),
            StatusCodes.Status400BadRequest, "invalid_request");

        Reply returned = await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: returnToClient);
        Assert.Equal(StatusCodes.Status302Found, returned.Status);
        string separator = redirect.Contains('?') ? "&" : "?";
        Assert.Equal(redirect + separator + "iss=" + Uri.EscapeDataString(Issuer)
            + "&state=" + Uri.EscapeDataString(State) + "&error=access_denied", returned.Headers.Location.ToString());
        AssertAuthorizationError(await SendAsync(restarted, "/oauth/authorize", cookie: cookie, form: returnToClient),
            StatusCodes.Status400BadRequest, "invalid_request");
    }

    [Fact]
    public async Task EightDenialsReleasePendingSlotsAndKeepTheOriginalReturn()
    {
        using var estate = new TestEstate(3);
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        await using DaemonHost host = CreateHost(estate, clock);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        const string Redirect = "http://localhost:49153/callback?from=client%2Fapp";
        Reply registered = await RegisterNativeAsync(oauth, "http://localhost:49152/callback?from=client%2Fapp");
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        string client = registered.Value("client_id");
        string verifier = McpTokenStore.RandomValue(32);

        // The OAuth request budget resets independently of the ten-minute browser lifetime.
        clock.Now += TimeSpan.FromMinutes(1);
        var declined = new (string Transaction, string Cookie)[8];
        for (int i = 0; i < declined.Length; i++)
        {
            (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, client, Redirect, verifier, "choice +" + i);
            Reply denial = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
            {
                ["transaction"] = transaction, ["action"] = "deny",
            });
            Assert.Equal(StatusCodes.Status403Forbidden, denial.Status);
            Assert.False(denial.Headers.ContainsKey("Location"));
            Assert.Contains("value=\"return\">Return to client", denial.Body, StringComparison.Ordinal);
            declined[i] = (Transaction().Match(denial.Body).Groups[1].Value, cookie);
        }

        clock.Now += TimeSpan.FromMinutes(1);
        await BeginApprovalAsync(oauth, client, Redirect, verifier, "next-state");

        Reply returned = await SendAsync(oauth, "/oauth/authorize", cookie: declined[0].Cookie, form: new()
        {
            ["transaction"] = declined[0].Transaction, ["action"] = "return",
        });
        Assert.Equal(StatusCodes.Status302Found, returned.Status);
        Assert.Equal(Redirect + "&iss=" + Uri.EscapeDataString(Issuer) + "&state=choice%20%2B0&error=access_denied",
            returned.Headers.Location.ToString());

        clock.Now += TimeSpan.FromMinutes(9);
        Reply expired = await SendAsync(oauth, "/oauth/authorize", cookie: declined[^1].Cookie, form: new()
        {
            ["transaction"] = declined[^1].Transaction, ["action"] = "return",
        });
        AssertAuthorizationError(expired, StatusCodes.Status400BadRequest, "invalid_request");
    }

    public static TheoryData<string> NonliteralHttpCallbacks => new()
    {
        "http://user@localhost/callback",
        "http://@localhost/callback",
        "http://localhost./callback",
        "http://127.0.0.1.:49152/callback",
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

    public static TheoryData<string> RawNonAsciiCallbacks => new()
    {
        "https://bücher.example/callback",
        "https://client.example/café",
        "https://client.example/callback?name=café",
    };

    [Theory]
    [MemberData(nameof(RawNonAsciiCallbacks))]
    public async Task RegistrationRefusesRawNonAsciiCallbacks(string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AssertError(await RegisterNativeAsync(CreateOAuth(host, estate), redirect), "invalid_client_metadata");
    }

    [Theory]
    [MemberData(nameof(RawNonAsciiCallbacks))]
    public Task AuthorizationRefusesRawNonAsciiStoredCallbacks(string redirect) => AssertStoredCallbackRefusedAsync(redirect);

    [Theory]
    [InlineData("https://xn--bcher-kva.example/callback")]
    [InlineData("https://client.example/caf%C3%A9")]
    public async Task AsciiCallbacksKeepTheirRegisteredSpellingThroughApproval(string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        Reply registered = await RegisterNativeAsync(oauth, redirect);
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        string client = registered.Value("client_id");
        string state = "arrivée";
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, client, redirect, McpTokenStore.RandomValue(32), state);

        Reply approved = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        Assert.Equal(StatusCodes.Status302Found, approved.Status);
        Assert.StartsWith(redirect + "?", approved.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.True(Ascii.IsValid(approved.Headers.Location.ToString()));
        Assert.Equal(state, CallbackValues(approved.Headers.Location.ToString())["state"].ToString());
    }

    [Fact]
    public async Task RefusedAdmissionDoesNotPersistTheRegistrationOrExtendItsCapacityUse()
    {
        using var estate = new TestEstate(3);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using DaemonHost host = CreateHost(estate, time);
        string administrator = AdmitAdministrator(estate, host.Service);
        const string Redirect = "https://client.example/callback";
        string directory = Directory.CreateDirectory(OAuthState(estate)).FullName;
        string path = Path.Combine(directory, "mcp-registrations.json");
        // Leave one slot for the pending registration in the registry shared by pending and approved clients.
        var existing = Enumerable.Range(0, 255).Select(index => new McpClientMetadata($"existing-{index}", "Fixture client", [Redirect], "native"))
            .ToDictionary(client => client.Id, StringComparer.Ordinal);
        byte[] registrations = JsonSerializer.SerializeToUtf8Bytes(existing, ProtocolJson.Options);
        File.WriteAllBytes(path, registrations);
        File.SetLastWriteTimeUtc(path, time.GetUtcNow().UtcDateTime);
        McpOAuth oauth = CreateOAuth(host, estate);

        Reply registered = await RegisterNativeAsync(oauth, Redirect);
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await RegisterNativeAsync(oauth, Redirect)).Status);
        string client = registered.Value("client_id");
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, client, Redirect,
            McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16), days: 2);

        new FileKeyStore(VericairnHome.Path()).Remove(administrator);
        Reply refused = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        AssertAuthorizationError(refused, StatusCodes.Status403Forbidden, "access_denied");
        Assert.DoesNotContain(host.Service.Devices(), device => device.Profiles?.Contains(McpOAuth.Profile) == true);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await RegisterNativeAsync(oauth, Redirect)).Status);
        time.Advance(TimeSpan.FromDays(1));
        Reply replacement = await RegisterNativeAsync(oauth, Redirect);
        Assert.Multiple(
            () => Assert.Equal(StatusCodes.Status201Created, replacement.Status),
            () => Assert.Null(new McpClientRegistry(directory, time).Find(client)),
            () => Assert.Equal(registrations, File.ReadAllBytes(path)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRegistrationCommitRevokesNewAdmissionBeforeAnyRedirect(bool expired)
    {
        using var estate = new TestEstate(3);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using DaemonHost host = CreateHost(estate, time);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        const string Redirect = "https://client.example/callback";
        Reply registered = await RegisterNativeAsync(oauth, Redirect);
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        string client = registered.Value("client_id");
        if (expired) time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromMinutes(1));
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, client, Redirect,
            McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16));
        if (expired)
            time.Advance(TimeSpan.FromMinutes(1));
        else
            Directory.CreateDirectory(Path.Combine(OAuthState(estate), "mcp-registrations.json"));

        var headers = new RefusedLocationHeaders();
        Reply refused = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, responseHeaders: headers, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });

        AssertAuthorizationError(refused, StatusCodes.Status503ServiceUnavailable, "temporarily_unavailable");
        Assert.Null(headers.AttemptedLocation);
        var device = Assert.Single(host.Service.Devices(), d => d.Profiles?.Contains(McpOAuth.Profile) == true);
        Assert.Equal("revoked", device.Admission);
        Assert.Null(new McpClientRegistry(OAuthState(estate), time).Find(client));
        Assert.Empty(new McpTokenStore(OAuthState(estate), time).ClientGrants());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRedirectLeavesCommittedRegistrationAndAdmission(bool failOnCompletion)
    {
        using var estate = new TestEstate(3);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using DaemonHost host = CreateHost(estate, time);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        const string Redirect = "https://client.example/callback";
        Reply registered = await RegisterNativeAsync(oauth, Redirect);
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        string client = registered.Value("client_id");
        string verifier = McpTokenStore.RandomValue(32);
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, client, Redirect, verifier, McpTokenStore.RandomValue(16));
        var approval = new Dictionary<string, string> { ["transaction"] = transaction, ["action"] = "approve" };

        var headers = new RefusedLocationHeaders();
        RefusedRedirectBody? responseBody = null;
        Reply refused = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: approval,
            responseHeaders: failOnCompletion ? null : headers,
            prepareResponse: failOnCompletion ? http => http.Features.Set<IHttpResponseBodyFeature>(responseBody = new(http)) : null);
        AssertAuthorizationError(refused, StatusCodes.Status503ServiceUnavailable, "temporarily_unavailable");
        var device = Assert.Single(host.Service.Devices(), d => d.Profiles?.Contains(McpOAuth.Profile) == true);
        Assert.NotNull(host.Service.CurrentMcpTokenDevice(device.Id));
        Assert.NotNull(new McpClientRegistry(OAuthState(estate), time).Find(client));
        Assert.Empty(new McpTokenStore(OAuthState(estate), time).ClientGrants());
        AssertAuthorizationError(await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: approval),
            StatusCodes.Status400BadRequest, "invalid_request");

        string attemptedLocation = Assert.IsType<string>(failOnCompletion ? responseBody!.AttemptedLocation : headers.AttemptedLocation);
        var exchange = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = client, ["redirect_uri"] = Redirect,
            ["resource"] = Resource, ["code_verifier"] = verifier, ["code"] = CallbackValues(attemptedLocation)["code"].ToString(),
        };
        Assert.NotEmpty(exchange["code"]);
        if (failOnCompletion)
        {
            // The test can observe the attempted callback even though delivery failed.
            Reply exchanged = await SendAsync(oauth, "/oauth/token", form: exchange);
            Assert.Equal(StatusCodes.Status200OK, exchanged.Status);
            Assert.Equal("Bearer", exchanged.Value("token_type"));
        }
        else
        {
            time.Advance(TimeSpan.FromMinutes(5));
            Assert.Empty(new McpTokenStore(OAuthState(estate), time).ClientGrants());
        }

        AssertError(await SendAsync(oauth, "/oauth/token", form: exchange), "invalid_grant");
        WriteOutcome revoked = host.Service.DeviceRevoke(new(device.Id, estate.OperatorId, "Revoke the test client."));
        Assert.True(revoked.Ok, revoked.Problem?.Message);
        Assert.Null(host.Service.CurrentMcpTokenDevice(device.Id));
    }

    [Fact]
    public async Task ScopeDenialStaysOnTheRuntimePageAndSpendsTheProvenApprovalCode()
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        (McpApprovalIssued? issued, string? problem) = oauth.Issue(estate.BuilderId, estate.OperatorId, "read", 1, null);
        Assert.True(issued is not null, problem);
        string verifier = McpTokenStore.RandomValue(32);
        string state = McpTokenStore.RandomValue(16);
        (string transaction, string cookie) = await BeginApprovalAsync(oauth, ChatGptId, ChatGptRedirect, verifier, state, "contribute");
        var proof = new Dictionary<string, string>
        {
            ["transaction"] = transaction, ["action"] = "prove", ["approval_code"] = issued.Code,
        };

        var headers = new RefusedLocationHeaders();
        Reply refused = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: proof, responseHeaders: headers);
        Assert.Null(headers.AttemptedLocation);
        AssertAuthorizationError(refused, StatusCodes.Status403Forbidden, "access_denied");
        AssertAuthorizationError(await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "deny",
        }), StatusCodes.Status400BadRequest, "invalid_request");

        (transaction, cookie) = await BeginApprovalAsync(oauth, ChatGptId, ChatGptRedirect, verifier, state, "read");
        proof["transaction"] = transaction;
        Reply consent = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: proof);
        Assert.Equal(StatusCodes.Status200OK, consent.Status);
        Assert.Contains("The approval code could not be used.", consent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"approve\"", consent.Body, StringComparison.Ordinal);
    }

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
        AssertAuthorizationError(response, StatusCodes.Status400BadRequest, "invalid_client");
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
    [InlineData("bEaReR", StatusCodes.Status401Unauthorized, "Bearer realm=\"MCP OAuth\"")]
    [InlineData("Concealed", StatusCodes.Status401Unauthorized, "Concealed")]
    [InlineData("dIgEsT", StatusCodes.Status401Unauthorized, "Digest realm=\"MCP OAuth\"")]
    [InlineData("DPoP", StatusCodes.Status401Unauthorized, "DPoP")]
    [InlineData("GNAP", StatusCodes.Status401Unauthorized, "GNAP")]
    [InlineData("HOBA", StatusCodes.Status401Unauthorized, "HOBA")]
    [InlineData("Mutual", StatusCodes.Status401Unauthorized, "Mutual")]
    [InlineData("nEgOtIaTe", StatusCodes.Status401Unauthorized, "Negotiate")]
    [InlineData("OAuth", StatusCodes.Status401Unauthorized, "OAuth")]
    [InlineData("PrivateToken", StatusCodes.Status401Unauthorized, "PrivateToken")]
    [InlineData("SCRAM-SHA-1", StatusCodes.Status401Unauthorized, "SCRAM-SHA-1")]
    [InlineData("SCRAM-SHA-256", StatusCodes.Status401Unauthorized, "SCRAM-SHA-256")]
    [InlineData("vapid", StatusCodes.Status401Unauthorized, "vapid")]
    [InlineData("UnknownScheme", StatusCodes.Status401Unauthorized, "Basic realm=\"MCP OAuth\"")]
    [InlineData("bare", StatusCodes.Status401Unauthorized, "Basic realm=\"MCP OAuth\"")]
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
            "dIgEsT" => [kind + " username=\"client\", response=\"" + McpTokenStore.RandomValue(32) + "\""],
            "bare" => [McpTokenStore.RandomValue(32)],
            "malformed" => ["???"],
            "empty" => [string.Empty],
            "multiple" => [basic, basic],
            _ => [kind + " " + McpTokenStore.RandomValue(32)],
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

    private static DaemonHost CreateHost(TestEstate estate, TimeProvider? time = null, Action<string>? log = null) =>
        new(EstateService.Open(estate.Root), Path.Combine(OAuthState(estate), "endpoint.json"), OAuthState(estate),
            new DaemonOptions { Mcp = true, Time = time, Log = log }, certificates: null, identity: null);

    private static string OAuthState(TestEstate estate) => Path.Combine(estate.Root, "oauth-state");

    private static McpOAuth CreateOAuth(DaemonHost host, TestEstate estate, Func<string, McpClientMetadata?>? readMetadata = null) => new(host,
        new McpPublicEndpoint(Authority, string.Empty, string.Empty), Directory.CreateDirectory(OAuthState(estate)).FullName,
        new FileKeyStore(VericairnHome.Path()),
        (id, _) => Task.FromResult((readMetadata ?? PublishedMetadata)(id)));

    private static string AdmitAdministrator(TestEstate estate, EstateService service)
    {
        WriteOutcome admin = service.DeviceCreate(new(estate.OperatorId, "Test administrator", "file"));
        Assert.True(admin.Ok, admin.Problem?.Message);
        WriteOutcome admitted = service.DeviceAdmit(new(admin.Written!.Id, estate.OperatorId, "Test first authority."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        return admin.Written.Id;
    }

    private static Task<Reply> RegisterNativeAsync(McpOAuth oauth, string redirect, IPAddress? peer = null) => SendAsync(oauth, "/oauth/register", json: new
    {
        client_name = "Fixture client", application_type = "native", redirect_uris = new[] { redirect },
    }, peer: peer);

    private static async Task AssertStoredCallbackRefusedAsync(string redirect)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        string directory = Directory.CreateDirectory(OAuthState(estate)).FullName;
        string id = McpTokenStore.RandomValue(24);
        // Seed an approved registration without re-running today's registration validator.
        var legacy = new Dictionary<string, McpClientMetadata> { [id] = new(id, "Stored client", [redirect], "native") };
        File.WriteAllBytes(Path.Combine(directory, "mcp-registrations.json"), JsonSerializer.SerializeToUtf8Bytes(legacy, ProtocolJson.Options));
        var reloaded = new McpClientRegistry(directory, host.Time);
        McpClientMetadata stored = Assert.IsType<McpClientMetadata>(reloaded.Find(id));
        Assert.Equal(redirect, Assert.Single(stored.Redirects));

        Reply response = await SendAsync(CreateOAuth(host, estate), "/oauth/authorize",
            query: AuthorizationQuery(id, redirect, McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16)));
        AssertAuthorizationError(response, StatusCodes.Status400BadRequest, "invalid_request");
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
            CodexId => "codex-client.json",
            _ => null,
        };
        if (filename is null) return null;
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", filename)));
        return McpClientMetadata.Parse(document.RootElement, id, dynamic: false);
    }

    private static string AuthorizationQuery(string id, string redirect, string verifier, string state, string scope = "read contribute") =>
        QueryHelpers.AddQueryString(string.Empty, new Dictionary<string, string?>
        {
            ["client_id"] = id, ["redirect_uri"] = redirect, ["response_type"] = "code", ["resource"] = Resource,
            ["scope"] = scope, ["code_challenge"] = McpTokenStore.Hash(verifier),
            ["code_challenge_method"] = "S256", ["state"] = state, ["ui_locales"] = "en-US",
        });

    private static async Task<(string Transaction, string Cookie)> ProveApprovalAsync(McpOAuth oauth, TestEstate estate,
        string client, string redirect, string verifier, string state, int days = 1, string? renew = null, IPAddress? peer = null)
    {
        (McpApprovalIssued? issued, string? problem) = oauth.Issue(estate.BuilderId, estate.OperatorId, "contribute", days, renew);
        Assert.True(issued is not null, problem);
        (string transaction, string cookie) = await BeginApprovalAsync(oauth, client, redirect, verifier, state, peer: peer);
        Reply consent = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "prove", ["approval_code"] = issued.Code,
        }, peer: peer);
        Assert.Equal(StatusCodes.Status200OK, consent.Status);
        Assert.Contains("value=\"approve\"", consent.Body, StringComparison.Ordinal);
        return (transaction, cookie);
    }

    private static async Task<(string Transaction, string Cookie)> BeginApprovalAsync(McpOAuth oauth,
        string client, string redirect, string verifier, string state, string scope = "read contribute", IPAddress? peer = null)
    {
        Reply landing = await SendAsync(oauth, "/oauth/authorize", query: AuthorizationQuery(client, redirect, verifier, state, scope), peer: peer);
        Assert.Equal(StatusCodes.Status200OK, landing.Status);
        string transaction = Transaction().Match(landing.Body).Groups[1].Value;
        Assert.NotEmpty(transaction);
        return (transaction, Assert.Single(landing.Headers.SetCookie)!.Split(';', 2)[0]);
    }

    private static Dictionary<string, StringValues> CallbackValues(string location) => QueryHelpers.ParseQuery(new Uri(location).Query);

    private static async Task<Reply> SendAsync(McpOAuth oauth, string path, string? query = null, string? cookie = null,
        Dictionary<string, string>? form = null, string? access = null, object? json = null, string[]? authorization = null,
        IHeaderDictionary? responseHeaders = null, Action<HttpContext>? prepareResponse = null, IPAddress? peer = null)
    {
        CancellationToken stop = TestContext.Current.CancellationToken;
        var http = new DefaultHttpContext { RequestAborted = stop };
        http.Connection.RemoteIpAddress = peer;
        if (responseHeaders is not null) http.Features.GetRequiredFeature<IHttpResponseFeature>().Headers = responseHeaders;
        using var body = new MemoryStream();
        http.Response.Body = body;
        prepareResponse?.Invoke(http);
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

    private static void AssertAuthorizationError(Reply response, int status, string error)
    {
        Assert.Equal(status, response.Status);
        Assert.Equal("text/html; charset=utf-8", response.Headers.ContentType.ToString());
        Assert.Contains("<p>" + error + "</p>", response.Body, StringComparison.Ordinal);
        Assert.False(response.Headers.ContainsKey("Location"));
    }

    [GeneratedRegex("name=\"transaction\" value=\"([A-Za-z0-9_-]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Transaction();

    private sealed class RefusedLocationHeaders : HeaderDictionary, IHeaderDictionary
    {
        internal string? AttemptedLocation { get; private set; }

        StringValues IHeaderDictionary.Location
        {
            get => this["Location"];
            set
            {
                AttemptedLocation = value.ToString();
                throw new InvalidOperationException("The listener could not write Location.");
            }
        }
    }

    private sealed class RefusedRedirectBody(HttpContext http) : StreamResponseBodyFeature(http.Response.Body)
    {
        internal string? AttemptedLocation { get; private set; }

        public override Task CompleteAsync()
        {
            AttemptedLocation = http.Response.Headers.Location.ToString();
            return Task.FromException(new IOException("The listener could not send the redirect."));
        }
    }

    private sealed record Reply(int Status, IHeaderDictionary Headers, string Body)
    {
        internal string Value(string name) => JsonSerializer.Deserialize<JsonElement>(Body).GetProperty(name).GetString()!;
    }
}
