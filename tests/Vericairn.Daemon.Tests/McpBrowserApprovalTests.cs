// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

public sealed class McpBrowserApprovalTests
{
    private static readonly string[] SupportedMethods = ["private_key_jwt", "none"];

    [Fact]
    public async Task ApprovalFormCarriesItsOriginAndKeepsThePageUrlFromTheClient()
    {
        var http = new DefaultHttpContext();

        await McpBrowserAuthorization.PageAsync(http, McpTokenStore.RandomValue(18));

        // A no-referrer policy makes Chromium send Origin: null on this same-origin form POST.
        Assert.Equal("same-origin", http.Response.Headers["Referrer-Policy"].ToString());
    }

    [Theory]
    [InlineData("https://bücher.example:8443/client.json", "https://client.example/callback", "https://xn--bcher-kva.example:8443")]
    [InlineData("dynamic-id", "https://xn--bcher-kva.example/callback", "https://xn--bcher-kva.example")]
    [InlineData("dynamic-id", "https://client.example:443/callback", "https://client.example:443")]
    public async Task ConsentShowsTheClientOriginWithAnAsciiHost(string clientId, string redirect, string expectedOrigin)
    {
        var client = new McpClientMetadata(clientId, "A <client>", [redirect], null);
        string consent = await ConsentAsync(client, redirect);

        Assert.Contains("<dt>Client origin</dt><dd>" + expectedOrigin + "</dd>", consent, StringComparison.Ordinal);
        Assert.Contains("<bdi>A &lt;client&gt;</bdi>", consent, StringComparison.Ordinal);
        Assert.DoesNotContain("bücher", consent, StringComparison.Ordinal);
        Assert.DoesNotContain("Approve only if you started this client on this device.", consent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HTTPS://LocalHost:443", true)]
    [InlineData("https://localhost.", true)]
    [InlineData("https://localhost.:9443", true)]
    [InlineData("https://client.localhost:9443", true)]
    [InlineData("https://client.LocalHost.:9443", true)]
    [InlineData("https://localhost.example:9443", false)]
    [InlineData("https://loopback", false)]
    [InlineData("https://loopback:9443", false)]
    [InlineData("https://127.0.0.1:9443", true)]
    [InlineData("https://127.0.0.1.:9443", true)]
    [InlineData("https://127.15.0.1:9443", true)]
    [InlineData("https://[::1]", true)]
    [InlineData("https://[::1]:9443", true)]
    [InlineData("https://[::01]:9443", true)]
    [InlineData("https://[0:0:0:0:0:0:0:1]:9443", true)]
    [InlineData("https://[::ffff:127.0.0.1]:9443", true)]
    [InlineData("https://XN--BCHER-KVA.Example:443", false)]
    public async Task ConsentShowsTheExactHttpsCallbackOriginBesideItsPublisher(string callbackOrigin, bool loopback)
    {
        const string Publisher = "https://publisher.example";
        const string Id = Publisher + "/metadata.json";
        string redirect = callbackOrigin + "/callback?test=value";
        using JsonDocument document = JsonSerializer.SerializeToDocument(new
        {
            client_id = Id,
            client_name = "Test client",
            redirect_uris = new[] { redirect },
            token_endpoint_auth_method = "private_key_jwt",
            token_endpoint_auth_methods_supported = SupportedMethods,
        });
        McpClientMetadata client = Assert.IsType<McpClientMetadata>(McpClientMetadata.Parse(document.RootElement, Id, dynamic: false));
        Assert.True(client.MatchesRedirect(redirect));

        string consent = await ConsentAsync(client, redirect);

        Assert.Contains("<dt>Client origin</dt><dd>" + Publisher + "</dd>", consent, StringComparison.Ordinal);
        string callbackLabel = loopback ? "Local callback" : "Callback origin";
        Assert.Contains("<dt>" + callbackLabel + "</dt><dd>" + callbackOrigin + "</dd>", consent, StringComparison.Ordinal);
        Assert.Equal(loopback, consent.Contains("Approve only if you started this client on this device.", StringComparison.Ordinal));
    }

    private static async Task<string> ConsentAsync(McpClientMetadata client, string redirect)
    {
        var http = new DefaultHttpContext();
        using var body = new MemoryStream();
        http.Response.Body = body;
        var estate = new PairingPlan("record", "at", 3, "estate", "Test estate", "principal", "Test principal", "agent");
        var issuer = new PairingAuthority("administrator", "device", "key", "admission");
        var approval = new McpApproval(estate.Principal, issuer, "read", DateTimeOffset.UnixEpoch, null);

        await McpBrowserAuthorization.PageAsync(http, McpTokenStore.RandomValue(18), estate, approval, client, redirect);

        body.Position = 0;
        using var reader = new StreamReader(body);
        return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
    }
}
