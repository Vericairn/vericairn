// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Text;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed partial class NetworkMcpTokenTests
{
    [Fact]
    public async Task GatewayConnectionsDoNotUseTheDirectPeerOverride()
    {
        await using var gateway = new RelayTests.InProcessRelay(TimeProvider.System, gatewayDomain: RelayTests.GatewayDomain);
        int peerOverrideCalls = 0;
        await using PublicHarness fixture = await PublicHarness.StartAsync(gateway, connectionPeer: _ =>
        {
            Interlocked.Increment(ref peerOverrideCalls);
            return IPAddress.Parse("192.0.2.1");
        });

        using HttpResponseMessage metadata = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        Assert.Equal(0, Volatile.Read(ref peerOverrideCalls));
    }

    [Fact]
    public async Task FullGatewayIpv6SourceLeavesAnotherSourceServed()
    {
        await using var gateway = new RelayTests.InProcessRelay(new FixedPublicClock(), gatewayDomain: RelayTests.GatewayDomain);
        var log = new ConcurrentQueue<string>();
        await using PublicHarness fixture = await PublicHarness.StartAsync(gateway, log: log.Enqueue);
        var held = new List<SslStream>();
        try
        {
            for (int index = 1; index <= 48; index++)
                held.Add(await fixture.OpenTlsAsync(Stop, IPAddress.Parse($"2001:db8::a:{index}")));

            using SslStream reserve = await fixture.OpenTlsAsync(Stop, IPAddress.Parse("2001:db8::b:1"));
            string host = new Uri(fixture.Issuer).Authority;
            await reserve.WriteAsync(Encoding.ASCII.GetBytes($"GET /mcp HTTP/1.1\r\nHost: {host}\r\n\r\n"), Stop);
            Assert.Equal(429, (await RawHttp.ReadResponseAsync(reserve, Stop)).Status);
            Assert.Contains("public MCP limit peer-connections refused: peer=ipv6-/64, peer-count=48, total-count=48", log);
            using HttpResponseMessage otherSource = await fixture.Http.GetAsync(McpOAuth.ResourceMetadata, Stop);
            Assert.Equal(HttpStatusCode.OK, otherSource.StatusCode);
        }
        finally
        {
            foreach (SslStream stream in held) stream.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicDiscoveryChargesTheConnectionPeerRegardlessOfForwardedHeaders(bool throughGateway)
    {
        var clock = new FixedPublicClock();
        await using var gateway = throughGateway ? new RelayTests.InProcessRelay(clock, gatewayDomain: RelayTests.GatewayDomain) : null;
        await using PublicHarness fixture = await PublicHarness.StartAsync(gateway, clock);
        using HttpClient? otherSource = gateway is null ? null : new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = (_, _) => ValueTask.FromResult(gateway.ConnectGateway(IPAddress.Parse("192.0.2.1")).Client),
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, leaf, _, errors) =>
                    leaf is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None,
            },
        }) { BaseAddress = new Uri(fixture.Issuer) };

        for (int request = 1; request <= 25; request++)
        {
            using var metadata = new HttpRequestMessage(HttpMethod.Get, McpOAuth.ResourceMetadata);
            metadata.Headers.Add("X-Forwarded-For", $"192.0.2.{request}");
            metadata.Headers.Add("Forwarded", $"for=192.0.2.{request}");
            using HttpResponseMessage response = await fixture.Http.SendAsync(metadata, Stop);
            Assert.Equal(request <= 24 ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests, response.StatusCode);
        }

        if (otherSource is not null)
        {
            using HttpResponseMessage response = await otherSource.GetAsync(McpOAuth.ResourceMetadata, Stop);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
