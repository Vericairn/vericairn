// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vericairn.Protocol;
using Vericairn.Records.Tests;

namespace Vericairn.Daemon.Tests;

public sealed partial class McpOAuthMetadataTests
{
    [Theory]
    [InlineData(8, false, "pending-authorizations-peer")]
    [InlineData(256, true, "pending-authorizations-total")]
    public async Task PendingAuthorizationCapacityOffersTheBrowserAReadableRetry(int count, bool distinctPeers, string limit)
    {
        using var estate = new TestEstate(3);
        var messages = new List<string>();
        await using DaemonHost host = CreateHost(estate, log: messages.Add);
        McpOAuth oauth = CreateOAuth(host, estate);
        string query = AuthorizationQuery(ChatGptId, ChatGptRedirect, McpTokenStore.RandomValue(32), "pending");

        for (int index = 0; index < count; ++index)
        {
            Reply landing = await SendAsync(oauth, "/oauth/authorize", query: query, peer: CapacityPeer(distinctPeers ? index : 0));
            Assert.Equal(StatusCodes.Status200OK, landing.Status);
        }

        Reply refused = await SendAsync(oauth, "/oauth/authorize", query: query, peer: CapacityPeer(0));
        AssertBrowserCapacity(refused);
        AssertCapacityLog(messages, limit);
    }

    [Theory]
    [InlineData(8, 0, false, "pending-registrations-peer")]
    [InlineData(128, 0, true, "pending-registrations-total")]
    [InlineData(0, 256, true, "registrations-total")]
    public async Task DynamicRegistrationReportsTheAllowanceActuallyExhausted(int pending, int approved, bool distinctPeers, string limit)
    {
        const string Redirect = "https://client.example/callback";
        using var estate = new TestEstate(3);
        var messages = new List<string>();
        await using DaemonHost host = CreateHost(estate, log: messages.Add);
        if (approved != 0)
        {
            string directory = Directory.CreateDirectory(OAuthState(estate)).FullName;
            var registrations = Enumerable.Range(0, approved).Select(index => new McpClientMetadata($"fixture-{index}", "Fixture client", [Redirect], "native"))
                .ToDictionary(client => client.Id, client => new { client, until = host.Time.GetUtcNow().AddDays(1) }, StringComparer.Ordinal);
            File.WriteAllBytes(Path.Combine(directory, "mcp-registrations.json"),
                JsonSerializer.SerializeToUtf8Bytes(new { registrations }, ProtocolJson.Options));
        }
        McpOAuth oauth = CreateOAuth(host, estate);

        for (int index = 0; index < pending; ++index)
        {
            Reply registered = await RegisterNativeAsync(oauth, Redirect, CapacityPeer(distinctPeers ? index : 0));
            Assert.Equal(StatusCodes.Status201Created, registered.Status);
        }

        Reply refused = await RegisterNativeAsync(oauth, Redirect, CapacityPeer(0));
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.Status);
        Assert.Equal("temporarily_unavailable", refused.Value("error"));
        Assert.Equal("60", refused.Headers.RetryAfter.ToString());
        AssertCapacityLog(messages, limit);
    }

    [Fact]
    public async Task OutstandingCodeExchangeCapacityShowsTheBrowserAReadableRetry()
    {
        const string Redirect = "https://client.example/callback";
        using var estate = new TestEstate(3);
        var messages = new List<string>();
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using DaemonHost host = CreateHost(estate, time, messages.Add);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        Reply registered = await RegisterNativeAsync(oauth, Redirect, CapacityPeer(0));
        Assert.Equal(StatusCodes.Status201Created, registered.Status);
        string client = registered.Value("client_id");
        string verifier = McpTokenStore.RandomValue(32);
        string? device = null;

        async Task<Reply> ApproveAsync(string id, string redirect, IPAddress peer)
        {
            (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, id, redirect, verifier, "capacity",
                renew: device, peer: peer);
            return await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
            {
                ["transaction"] = transaction, ["action"] = "approve",
            }, peer: peer);
        }

        for (int index = 0; index < 256; ++index)
        {
            // Allow the request budget to refill while previously delivered codes are still outstanding.
            if (index == 128) time.Advance(TimeSpan.FromMinutes(1));
            Reply approved = await ApproveAsync(client, Redirect, CapacityPeer(index));
            Assert.Equal(StatusCodes.Status302Found, approved.Status);
            Assert.True(CallbackValues(approved.Headers.Location.ToString()).ContainsKey("code"));
            device ??= Assert.Single(host.Service.Devices(), row => row.Profiles?.Contains(McpOAuth.Profile) == true).Id;
        }

        AssertBrowserCapacity(await ApproveAsync(ChatGptId, ChatGptRedirect, CapacityPeer(0)));
        AssertBrowserCapacity(await ApproveAsync(client, Redirect, CapacityPeer(0)));
        AssertCapacityLog(messages, "outstanding-code-exchanges");
    }

    [Fact]
    public async Task TokenFamilyCapacityReportsOverloadForAValidCode()
    {
        using var estate = new TestEstate(3);
        var messages = new List<string>();
        await using DaemonHost host = CreateHost(estate, log: messages.Add);
        AdmitAdministrator(estate, host.Service);
        McpOAuth oauth = CreateOAuth(host, estate);
        DateTimeOffset now = host.Time.GetUtcNow();
        var families = new Dictionary<string, McpTokenFamily>(StringComparer.Ordinal);
        for (int index = 0; index < 256; ++index)
        {
            var grant = new McpTokenGrant($"fixture-{index}", estate.BuilderId, "key", "admission", estate.OperatorId,
                ChatGptId, Resource, "read", now.AddDays(1));
            families.Add($"family-{index}", new(grant, null, [], [new("digest", now.AddMinutes(15), "read")]));
        }
        byte[] stored = JsonSerializer.SerializeToUtf8Bytes(new McpTokenState("vericairn.mcp-token-families/1", families), ProtocolJson.Options);
        string path = Path.Combine(OAuthState(estate), McpTokenStore.FileName);
        File.WriteAllBytes(path, stored);

        string verifier = McpTokenStore.RandomValue(32);
        (string transaction, string cookie) = await ProveApprovalAsync(oauth, estate, ChatGptId, ChatGptRedirect, verifier, "capacity");
        Reply approved = await SendAsync(oauth, "/oauth/authorize", cookie: cookie, form: new()
        {
            ["transaction"] = transaction, ["action"] = "approve",
        });
        Assert.Equal(StatusCodes.Status302Found, approved.Status);
        var exchange = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = ChatGptId, ["resource"] = Resource,
            ["code"] = CallbackValues(approved.Headers.Location.ToString())["code"].ToString(),
            ["redirect_uri"] = ChatGptRedirect, ["code_verifier"] = McpTokenStore.RandomValue(32),
        };
        Reply invalid = await SendAsync(oauth, "/oauth/token", form: exchange, peer: CapacityPeer(0));
        AssertError(invalid, "invalid_grant");
        Assert.False(invalid.Headers.ContainsKey("Retry-After"));
        Assert.DoesNotContain(messages, line => line.StartsWith("public MCP limit", StringComparison.Ordinal));

        exchange["code_verifier"] = verifier;
        Reply refused = await SendAsync(oauth, "/oauth/token", form: exchange, peer: CapacityPeer(0));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, refused.Status);
        Assert.Equal("temporarily_unavailable", refused.Value("error"));
        Assert.Equal("60", refused.Headers.RetryAfter.ToString());
        AssertCapacityLog(messages, "token-families");
        Assert.Equal(stored, File.ReadAllBytes(path));
    }

    private static IPAddress CapacityPeer(int index) => new([192, 0, 2, (byte)index]);

    private static void AssertBrowserCapacity(Reply refused)
    {
        AssertAuthorizationError(refused, StatusCodes.Status503ServiceUnavailable, "temporarily_unavailable");
        Assert.Equal("60", refused.Headers.RetryAfter.ToString());
        Assert.Contains("The runtime is busy. Wait", refused.Body, StringComparison.Ordinal);
    }

    private static void AssertCapacityLog(List<string> messages, string limit)
    {
        string line = Assert.Single(messages, line => line.StartsWith("public MCP limit", StringComparison.Ordinal));
        Assert.Equal($"public MCP limit {limit} refused: peer=ipv4", line);
    }
}
