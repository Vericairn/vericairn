// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class McpPublicCertificateTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnavailableCertificateLeavesTheLocalRuntimeRunning(bool expired)
    {
        TestPrerequisites.RequireLocalIpc();
        using var estate = new TestEstate(3);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        McpPublicEndpoint endpoint = Endpoint(estate, 8443);
        if (expired) WriteCertificate(endpoint, now.AddDays(-2), now.AddDays(-1));
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false,
            options: new DaemonOptions { Mcp = true, PublicMcp = endpoint }, cancellationToken: Stop);
        using var local = new VericairnClient(host.Endpoint);

        Assert.Null(host.Endpoint.PublicMcp);
        Assert.NotNull(await local.HealthAsync(Stop));
        Assert.Equal("unavailable", Assert.Single(local.AttentionGet(estate.OperatorId).Items,
            item => item.SubjectId == "public-mcp-certificate").State);
    }

    [Theory]
    [InlineData("wrong-name")]
    [InlineData("direct-bind")]
    [InlineData("no-endpoint")]
    [InlineData("acme")]
    public async Task GatewayConfigurationLeavesTheLocalRuntimeAndRelayAvailable(string configuration)
    {
        TestPrerequisites.RequireLocalIpc();
        if (configuration != "no-endpoint") TestPrerequisites.RequireTlsCertificates();
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(3);
        await using var relay = new RelayTests.InProcessRelay(TimeProvider.System, gatewayDomain: RelayTests.GatewayDomain);
        var relayUrl = new Uri("https://relay.invalid");
        var options = new DaemonOptions
        {
            Mcp = true,
            McpGatewayDomain = RelayTests.GatewayDomain,
            RelayUrl = relayUrl,
            ConnectRelay = (_, _) => Task.FromResult(relay.Connect()),
            IdentityStore = new FileKeyStore(VericairnHome.Path()),
            McpTokenStore = new FileKeyStore(VericairnHome.Path()),
        };

        string assigned;
        await using (DaemonHost registration = await DaemonTestHome.StartAsync(estate.Root, loopback: false, options: options, cancellationToken: Stop))
        {
            assigned = Assert.IsType<string>(registration.Endpoint.McpGateway);
        }

        McpPublicEndpoint? endpoint = null;
        if (configuration != "no-endpoint")
        {
            string publishedName = configuration == "wrong-name" ? "old." + RelayTests.GatewayDomain : assigned;
            string? bind = configuration == "direct-bind" ? "127.0.0.1:443" : null;
            endpoint = new McpPublicEndpoint(publishedName + ":443", Path.Combine(estate.Root, "public.pem"), Path.Combine(estate.Root, "key.pem"), bind);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            WriteCertificate(endpoint, now.AddDays(-1), now.AddDays(30));
        }

        new RuntimeSettings
        {
            Mcp = true,
            Relay = relayUrl.AbsoluteUri,
            McpGatewayDomain = RelayTests.GatewayDomain,
            PublicEndpoint = endpoint,
            McpGatewayAcmePort = configuration == "acme" ? 8443 : null,
        }.Save(Path.GetDirectoryName(DaemonHost.EndpointFilePath(estate.Root))!);
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false, options: options with
        {
            Log = message => { if (message == "relay registration current") registered.TrySetResult(); },
        }, cancellationToken: Stop);

        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
        using var local = new VericairnClient(host.Endpoint);
        Assert.NotNull(await local.HealthAsync(Stop));
        Assert.Equal(assigned, host.Endpoint.McpGateway);
        Assert.Null(host.Endpoint.PublicMcp);
        Assert.Null(host.Relay!.GatewayListener);
        Assert.Null(host.OAuth);
        var attention = local.AttentionGet(estate.OperatorId).Items.Where(item => item.SubjectId == "public-mcp-gateway");
        if (configuration is "no-endpoint" or "acme")
        {
            Assert.Empty(attention);
        }
        else
        {
            var refusal = Assert.Single(attention);
            Assert.Equal("unavailable", refusal.State);
            Assert.Contains(assigned, refusal.Why, StringComparison.Ordinal);
            Assert.Contains("no direct public bind address", refusal.Why, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task APrivilegedPublicPortLeavesLocalAndSignedMcpRunning()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            Assert.Skip("This test needs a non-root Unix user subject to privileged port restrictions.");
            return;
        }

        TestPrerequisites.RequireLoopback();
        const int port = 1023;
        using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            try
            {
                probe.Bind(new IPEndPoint(IPAddress.Loopback, port));
                Assert.Skip("This platform permits the test user to bind the privileged port.");
            }
            catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AccessDenied)
            {
                // The platform enforces the restriction that this test exercises.
            }
        }

        using var estate = new TestEstate(3);
        McpPublicEndpoint endpoint = Endpoint(estate, port);
        WriteCurrentCertificate(endpoint);
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, options: PublicOptions(endpoint), cancellationToken: Stop);
        await AssertUnavailableAsync(host, estate, "public-mcp-listener", "permission to bind", "port the runtime user can bind");
    }

    [Fact]
    public async Task AnUnassignedPublicAddressLeavesLocalAndSignedMcpRunning()
    {
        TestPrerequisites.RequireLoopback();
        using var estate = new TestEstate(3);
        // TEST-NET-1 is reserved for documentation and should not be assigned to a local interface.
        McpPublicEndpoint endpoint = Endpoint(estate, 8443) with { Bind = "192.0.2.1:8443" };
        using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            SocketException refusal = Assert.Throws<SocketException>(() => probe.Bind(endpoint.BindAddress()));
            Assert.Equal(SocketError.AddressNotAvailable, refusal.SocketErrorCode);
        }

        WriteCurrentCertificate(endpoint);
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, options: PublicOptions(endpoint), cancellationToken: Stop);
        await AssertUnavailableAsync(host, estate, "public-mcp-listener", "not assigned to this machine", "Bring up the interface");
    }

    [Fact]
    public async Task AnOccupiedPublicPortLeavesLocalAndSignedMcpRunningAndWorksAfterRestart()
    {
        TestPrerequisites.RequireLoopback();
        using var estate = new TestEstate(3);
        using var reservation = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        McpPublicEndpoint endpoint = Endpoint(estate, port);
        string fingerprint = WriteCurrentCertificate(endpoint);
        DaemonOptions options = PublicOptions(endpoint);

        await using (DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, options: options, cancellationToken: Stop))
        {
            await AssertUnavailableAsync(host, estate, "public-mcp-listener", "already in use", "Free the address and port");
            reservation.Stop();
            using var local = new VericairnClient(host.Endpoint);
            await local.ShutdownAsync(Stop);
            await host.StopAsync();
        }

        await using DaemonHost restarted = await DaemonTestHome.StartAsync(estate.Root, options: options, cancellationToken: Stop);
        Assert.Equal(endpoint.Issuer + "/mcp", DaemonHost.Discover(estate.Root)?.PublicMcp?.Url);
        using var socket = new VericairnClient(restarted.Endpoint);
        Assert.DoesNotContain(socket.AttentionGet(estate.OperatorId).Items, item => item.SubjectId == "public-mcp-listener");
        using var http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null && RuntimeCertificate.Fingerprint(certificate) == fingerprint,
        }) { BaseAddress = new Uri(endpoint.Issuer) };
        using HttpResponseMessage answer = await http.GetAsync("/.well-known/oauth-authorization-server", Stop);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    [Fact]
    public async Task ACertificateForAnotherNameLeavesLocalAndSignedMcpRunning()
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        using var estate = new TestEstate(3);
        McpPublicEndpoint endpoint = Endpoint(estate, 8443);
        WriteCurrentCertificate(endpoint);
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root,
            options: PublicOptions(endpoint with { Authority = "other.example:8443" }), cancellationToken: Stop);
        await AssertUnavailableAsync(host, estate, "public-mcp-certificate", "does not name the published host 'other.example'",
            "certificate and key for the published host");
    }

    [Fact]
    public void InvalidPublicBindPortDoesNotPreventTheRuntimeSettingsFromLoading()
    {
        using var estate = new TestEstate(3);
        McpPublicEndpoint endpoint = Endpoint(estate, 8443) with { Bind = "127.0.0.1:8444" };
        var settings = new RuntimeSettings("127.0.0.1:0") { Mcp = true, PublicEndpoint = endpoint };
        settings.Save(estate.Root);

        RuntimeSettings loaded = RuntimeSettings.Load(estate.Root);
        Assert.True(loaded.Mcp);
        Assert.Equal(settings.LocalNetwork, loaded.LocalNetwork);
        Assert.Equal(endpoint, loaded.PublicEndpoint);
    }

    [Fact]
    public async Task AnInvalidPersistedPublicBindLeavesLocalAndSignedMcpRunning()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(3);
        McpPublicEndpoint endpoint = Endpoint(estate, 8443) with { Bind = "127.0.0.1:8444" };
        new RuntimeSettings { Mcp = true, PublicEndpoint = endpoint }
            .Save(Path.GetDirectoryName(DaemonHost.EndpointFilePath(estate.Root))!);

        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, cancellationToken: Stop);
        await AssertUnavailableAsync(host, estate, "public-mcp-listener", "The public bind port must match the published port",
            "set the published host and port and a matching public bind port");
    }

    [Fact]
    public async Task McpApprovalConflictIncludesThePublicListenerFailureAndRemedy()
    {
        using var estate = new TestEstate(3);
        McpPublicEndpoint endpoint = Endpoint(estate, 8443) with { Bind = "127.0.0.1:8444" };
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false,
            options: PublicOptions(endpoint), cancellationToken: Stop);
        PublicMcpFailure failure = Assert.IsType<PublicMcpFailure>(host.Endpoint.PublicMcpFailure);

        using var local = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                if (host.Endpoint.Kind == "pipe")
                {
                    var pipe = new NamedPipeClientStream(".", host.Endpoint.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
                    try
                    {
                        await pipe.ConnectAsync(token);
                        return pipe;
                    }
                    catch { pipe.Dispose(); throw; }
                }

                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(host.Endpoint.Address), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            },
        }) { BaseAddress = new Uri("http://vericairn/") };
        using HttpResponseMessage response = await local.PostAsJsonAsync(
            "/v1/runtime/mcp/authorize", new McpAuthorizeRequest(estate.BuilderId, estate.OperatorId, "read"), ProtocolJson.Options, Stop);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Problem? problem = await response.Content.ReadFromJsonAsync<Problem>(ProtocolJson.Options, Stop);
        Assert.NotNull(problem);
        Assert.Equal("refused", problem.Code);
        Assert.Equal(failure.Reason + " " + failure.Remedy, problem.Message);
    }

    [Fact]
    public async Task AClientAuthenticationCertificateCannotStopLocalAndSignedMcp()
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        using var estate = new TestEstate(3);
        McpPublicEndpoint endpoint = Endpoint(estate, 8443);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clientAuthentication = new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false);
        WriteCertificate(endpoint, now.AddDays(-1), now.AddDays(30), clientAuthentication);

        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, options: PublicOptions(endpoint), cancellationToken: Stop);
        await AssertUnavailableAsync(host, estate, "public-mcp-certificate", "could not start TLS",
            "certificate and key for the published host");
    }

    [Fact]
    public async Task ARunningCertificateRaisesAttentionThenOnlyItsListenerExpires()
    {
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        using var estate = new TestEstate(3);
        int port;
        using (var reserve = new TcpListener(IPAddress.Loopback, 0))
        {
            reserve.Start();
            port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new MovableClock(now);
        McpPublicEndpoint endpoint = Endpoint(estate, port);
        string fingerprint = WriteCertificate(endpoint, now.AddDays(-1), now.AddDays(15));
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false,
            options: new DaemonOptions { Mcp = true, PublicMcp = endpoint, Time = clock }, cancellationToken: Stop);
        using var local = new VericairnClient(host.Endpoint);
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null && RuntimeCertificate.Fingerprint(certificate) == fingerprint,
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri(endpoint.Issuer) };

        Assert.DoesNotContain(local.AttentionGet(estate.OperatorId).Items, item => item.SubjectId == "public-mcp-certificate");
        clock.Now = now.AddDays(2);
        Assert.Equal("expiring", Assert.Single(local.AttentionGet(estate.OperatorId).Items,
            item => item.SubjectId == "public-mcp-certificate").State);
        using (HttpResponseMessage answer = await http.GetAsync("/.well-known/oauth-authorization-server", Stop))
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        clock.Now = now.AddDays(16);
        using (HttpResponseMessage answer = await http.GetAsync("/.well-known/oauth-authorization-server", Stop))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        using var anotherConnection = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null && RuntimeCertificate.Fingerprint(certificate) == fingerprint,
        }) { BaseAddress = new Uri(endpoint.Issuer) };
        await Assert.ThrowsAsync<HttpRequestException>(() => anotherConnection.GetAsync("/.well-known/oauth-authorization-server", Stop));

        Assert.NotNull(await local.HealthAsync(Stop));
        Assert.Equal("expired", Assert.Single(local.AttentionGet(estate.OperatorId).Items,
            item => item.SubjectId == "public-mcp-certificate").State);
    }

    [Fact]
    public void AttentionFollowsTheCertificateExpiry()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.Null(McpPublicEndpoint.ExpiryAttention(now.AddDays(15), now));
        Assert.Equal("expiring", McpPublicEndpoint.ExpiryAttention(now.AddDays(14), now)!.Value.State);
        Assert.Equal("expired", McpPublicEndpoint.ExpiryAttention(now, now)!.Value.State);
    }

    [Fact]
    public void ThePublicPrivateKeyMustBeOwnerOnlyOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var estate = new TestEstate(3);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        McpPublicEndpoint endpoint = Endpoint(estate, 8443);
        // Reject permissions before any private-key import, including on machines without native TLS custody.
        File.WriteAllText(endpoint.CertificatePath, "Fixture certificate bytes.");
        File.WriteAllText(endpoint.KeyPath, "Fixture private-key bytes.");
        File.SetUnixFileMode(endpoint.KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => endpoint.LoadCertificate(now));
        Assert.Contains("readable only by its owner", refusal.Message, StringComparison.Ordinal);
    }

    private static McpPublicEndpoint Endpoint(TestEstate estate, int port) =>
        new("localhost:" + port, Path.Combine(estate.Root, "public.pem"), Path.Combine(estate.Root, "key.pem"), "127.0.0.1:" + port);

    private static DaemonOptions PublicOptions(McpPublicEndpoint endpoint)
    {
        DaemonTestHome.Ensure();
        return new DaemonOptions { Mcp = true, PublicMcp = endpoint, McpTokenStore = new FileKeyStore(VericairnHome.Path()) };
    }

    private static async Task AssertUnavailableAsync(DaemonHost host, TestEstate estate, string subject, string reason, string remedy)
    {
        DaemonEndpoint? published = DaemonHost.Discover(estate.Root);
        Assert.NotNull(published);
        Assert.Null(published.PublicMcp);
        Assert.Equal("/mcp", published.Mcp);
        Assert.Null(host.OAuth);

        using var local = new VericairnClient(published);
        Assert.Equal(estate.Estate.Id, (await local.HealthAsync(Stop)).Estate);
        AttentionNotice notice = Assert.Single(local.AttentionGet(estate.OperatorId).Items, item => item.SubjectId == subject);
        Assert.Equal("unavailable", notice.State);
        Assert.Contains(reason, notice.Why, StringComparison.Ordinal);
        Assert.Contains(remedy, notice.NextAction, StringComparison.Ordinal);
        Assert.Contains("runtime stop", notice.NextAction, StringComparison.Ordinal);
        Assert.Contains("runtime start", notice.NextAction, StringComparison.Ordinal);

        WriteOutcome authority = local.DeviceCreate(new DeviceCreateRequest(estate.OperatorId, "Fixture operator's device", "file"));
        Assert.True(authority.Ok, authority.Problem?.Message);
        WriteOutcome admitted = local.DeviceAdmit(new AdmitRequest(authority.Written!.Id, estate.OperatorId, "The first authority."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        WriteOutcome agent = local.DeviceCreate(new DeviceCreateRequest(estate.BuilderId, "Fixture signed MCP device", "file", ["embedded", "loopback"]));
        Assert.True(agent.Ok, agent.Problem?.Message);
        admitted = local.DeviceAdmit(new AdmitRequest(agent.Written!.Id, estate.OperatorId, "The agent's device here."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        using var signed = new McpWire(VericairnClient.SignedHttp(published, DeviceRequestSigner.Find(agent.Written.Id)!));
        await signed.InitializeAsync();
        Assert.False((await signed.CallAsync("estate_status"))["isError"]!.GetValue<bool>());
    }

    private static string WriteCurrentCertificate(McpPublicEndpoint endpoint)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return WriteCertificate(endpoint, now.AddDays(-1), now.AddDays(30));
    }

    private static string WriteCertificate(McpPublicEndpoint endpoint, DateTimeOffset start, DateTimeOffset end,
        X509Extension? usage = null)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string name = new Uri(endpoint.Issuer).IdnHost;
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        if (usage is not null) request.CertificateExtensions.Add(usage);
        using X509Certificate2 certificate = request.CreateSelfSigned(start, end);
        File.WriteAllText(endpoint.CertificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(endpoint.KeyPath, key.ExportPkcs8PrivateKeyPem());
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(endpoint.KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return RuntimeCertificate.Fingerprint(certificate);
    }
}
