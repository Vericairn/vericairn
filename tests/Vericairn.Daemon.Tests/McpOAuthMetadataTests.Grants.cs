// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vericairn.Protocol;
using Vericairn.Records.Tests;

namespace Vericairn.Daemon.Tests;

public sealed partial class McpOAuthMetadataTests
{
    private const string GrantClientId = "https://client.example/client.json";
    private const string GrantRedirect = "https://client.example/callback";

    [Fact]
    public async Task ADocumentWithoutTheAuthorizationCodeGrantCannotBeginApproval()
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        McpOAuth oauth = CreateOAuth(host, estate, id => ParseGrantDocument(id, ["refresh_token"]));

        Reply response = await SendAsync(oauth, "/oauth/authorize",
            query: AuthorizationQuery(GrantClientId, GrantRedirect, McpTokenStore.RandomValue(32), McpTokenStore.RandomValue(16)));
        Assert.Equal(StatusCodes.Status400BadRequest, response.Status);
        Assert.Contains("invalid_client", response.Body, StringComparison.Ordinal);
        Assert.False(response.Headers.ContainsKey("Set-Cookie"));
        Assert.False(response.Headers.ContainsKey("Location"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADocumentWithoutTheRefreshGrantGetsOnlyAnAccessToken(bool declaresGrantTypes)
    {
        using var estate = new TestEstate(3);
        await using DaemonHost host = CreateHost(estate);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate, id => ParseGrantDocument(id, declaresGrantTypes ? ["authorization_code"] : null));
        string verifier = McpTokenStore.RandomValue(32);
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, GrantClientId, GrantRedirect, verifier,
            McpTokenStore.RandomValue(16));
        Reply approved = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        Assert.Equal(StatusCodes.Status302Found, approved.Status);
        string code = Assert.Single(CallbackValues(approved.Headers.Location.ToString())["code"])!;

        Reply exchanged = await SendAsync(oauth, "/oauth/token", form: new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = GrantClientId, ["code"] = code,
            ["redirect_uri"] = GrantRedirect, ["resource"] = Resource, ["code_verifier"] = verifier,
        });
        Assert.Equal(StatusCodes.Status200OK, exchanged.Status);
        Assert.Equal("Bearer", exchanged.Value("token_type"));
        using JsonDocument response = JsonDocument.Parse(exchanged.Body);
        Assert.False(response.RootElement.TryGetProperty("refresh_token", out _));

        string statePath = Path.Combine(OAuthState(estate), McpTokenStore.FileName);
        McpTokenState state = Assert.IsType<McpTokenState>(
            JsonSerializer.Deserialize<McpTokenState>(File.ReadAllBytes(statePath), ProtocolJson.Options));
        Assert.Null(Assert.Single(state.Families.Values).Refresh);

        McpOAuth restarted = CreateOAuth(host, estate);
        Assert.Equal(StatusCodes.Status204NoContent,
            (await SendAsync(restarted, "/mcp", access: exchanged.Value("access_token"))).Status);
    }

    private static McpClientMetadata? ParseGrantDocument(string id, string[]? grantTypes)
    {
        var document = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["client_id"] = id,
            ["client_name"] = "Fixture client",
            ["redirect_uris"] = new[] { GrantRedirect },
            ["token_endpoint_auth_method"] = "none",
            ["response_types"] = new[] { "code" },
        };
        if (grantTypes is not null) document["grant_types"] = grantTypes;
        return McpClientMetadata.Parse(JsonSerializer.SerializeToElement(document), id, dynamic: false);
    }
}
