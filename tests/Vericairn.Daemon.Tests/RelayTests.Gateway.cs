// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    internal const string GatewayDomain = "gateway.invalid";
    private static readonly TimeSpan GatewayTestDeadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task GatewayNamesAreStableAndOtherKeysCannotRegisterThem()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using ECDsa first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string firstName = GatewayName(first);
        string secondName = GatewayName(second);
        Assert.Matches("^[a-z0-9-]+\\.gateway\\.invalid$", firstName);
        Assert.Equal(firstName, GatewayName(first));
        Assert.NotEqual(firstName, secondName);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        using WebSocket falseOwner = relay.Connect();
        string address = AddressOf(second);
        await RelayProtocol.SendAsync(falseOwner, new("register", address, PublicKey(second), ServerName: firstName), deadline.Token);
        await Assert.ThrowsAnyAsync<WebSocketException>(() => RelayProtocol.ReceiveAsync(falseOwner, deadline.Token));

        using WebSocket owner = await relay.RegisterAsync(AddressOf(first), first, serverName: firstName);
        using WebSocket other = await relay.RegisterAsync(AddressOf(second), second, serverName: secondName);
    }

    [Fact]
    public async Task GatewaySplicesOwnersTls()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);

        using ECDsa certificateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var requested = new CertificateRequest($"CN={name}", certificateKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        requested.CertificateExtensions.Add(names.Build());
        using X509Certificate2 issued = requested.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        byte[] pfx = issued.Export(X509ContentType.Pkcs12);
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(pfx, null, RuntimeCertificate.KeyStorage);
        CryptographicOperations.ZeroMemory(pfx);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        (Stream transport, Task forwarding) = relay.ConnectGateway();
        using (transport)
        using (var clientTls = new SslStream(transport, leaveInnerStreamOpen: true))
        {
            Task authenticating = clientTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = name,
                RemoteCertificateValidationCallback = (_, presented, _, _) =>
                    presented is not null && certificate.RawData.AsSpan().SequenceEqual(presented.GetRawCertData()),
            }, stop);
            RelayMessage open = await GatewayRequestAsync(control, name, stop);
            using WebSocket accepted = await GatewayAcceptAsync(relay, address, name, open.Nonce!, owner, stop);
            using var upstream = new RelayStream(accepted);
            using var ownerTls = new SslStream(upstream, leaveInnerStreamOpen: true);
            await Task.WhenAll(authenticating, ownerTls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true),
            }, stop));
            Assert.True(clientTls.IsEncrypted);
            Assert.True(ownerTls.IsEncrypted);

            string authorization = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            byte[] request = Encoding.ASCII.GetBytes($"POST /mcp HTTP/1.1\r\nHost: {name}\r\nAuthorization: Bearer {authorization}\r\n\r\n");
            await clientTls.WriteAsync(request, stop);
            byte[] received = new byte[request.Length];
            await ownerTls.ReadExactlyAsync(received, stop);
            Assert.Equal(request, received);

            byte[] response = "HTTP/1.1 202 Accepted\r\nContent-Length: 0\r\n\r\n"u8.ToArray();
            await ownerTls.WriteAsync(response, stop);
            byte[] returned = new byte[response.Length];
            await clientTls.ReadExactlyAsync(returned, stop);
            Assert.Equal(response, returned);
        }
        await forwarding.WaitAsync(stop);
    }

    [Fact]
    public async Task GatewayForwardsFragmentedAcmeBytesOnlyToTheProvenOwner()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using WebSocket otherControl = await relay.RegisterAsync(AddressOf(other), other, serverName: GatewayName(other));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        byte[] hello = GatewayClientHello(name, "acme-tls/1");
        byte[] records = [.. TlsRecord(22, hello[..17]), .. TlsRecord(22, hello[17..])];

        (Stream transport, Task forwarding) = relay.ConnectGateway();
        using (transport)
        {
            await transport.WriteAsync(records, stop);
            RelayMessage open = await GatewayRequestAsync(control, name, stop);
            using WebSocket wrong = await GatewayAcceptAsync(relay, address, name, open.Nonce!, other, stop);
            await Assert.ThrowsAnyAsync<WebSocketException>(() => RelayProtocol.ReceiveAsync(wrong, stop));

            using WebSocket accepted = await GatewayAcceptAsync(relay, address, name, open.Nonce!, owner, stop);
            using var upstream = new RelayStream(accepted);
            byte[] sent = new byte[records.Length];
            await upstream.ReadExactlyAsync(sent, stop);
            Assert.Equal(records, sent);

            byte[] reply = TlsRecord(22, RandomNumberGenerator.GetBytes(40));
            await upstream.WriteAsync(reply, stop);
            byte[] returned = new byte[reply.Length];
            await transport.ReadExactlyAsync(returned, stop);
            Assert.Equal(reply, returned);
        }
        await forwarding.WaitAsync(stop);
    }

    [Fact]
    public async Task GatewayPassesAcmeTrafficToTheRuntimeOwnersLoopbackResponder()
    {
        TestPrerequisites.RequireLoopback();
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using var responder = new TcpListener(IPAddress.Loopback, 0);
        responder.Start();
        int port = ((IPEndPoint)responder.LocalEndpoint).Port;
        string path = Path.Combine(estate.Root, "local", "relay");
        Directory.CreateDirectory(path);
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runtime = new RuntimeRelay(path, new Uri("https://relay.invalid"), service, TimeProvider.System,
            message => { if (message == "relay registration current") registered.TrySetResult(); }, (_, _) => Task.FromResult(relay.Connect()),
            GatewayDomain, port);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        Task running = runtime.RunAsync(stop);
        try
        {
            await registered.Task.WaitAsync(stop);
            string name = Assert.IsType<string>(runtime.GatewayName);
            (Stream client, Task forwarding) = relay.ConnectGateway();
            using (client)
            {
                byte[] hello = TlsRecord(22, GatewayClientHello(name, "acme-tls/1"));
                await client.WriteAsync(hello, stop);
                using TcpClient accepted = await responder.AcceptTcpClientAsync(stop);
                using NetworkStream upstream = accepted.GetStream();
                byte[] received = new byte[hello.Length];
                await upstream.ReadExactlyAsync(received, stop);
                Assert.Equal(hello, received);

                byte[] reply = TlsRecord(22, RandomNumberGenerator.GetBytes(40));
                await upstream.WriteAsync(reply, stop);
                byte[] returned = new byte[reply.Length];
                await client.ReadExactlyAsync(returned, stop);
                Assert.Equal(reply, returned);
            }
            await forwarding.WaitAsync(stop);
        }
        finally
        {
            await deadline.CancelAsync();
            await running;
        }
    }

    [Fact]
    public async Task GatewayRefusesMissingAndUnregisteredServerNames()
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa unknown = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string name = GatewayName(owner);
        string address = AddressOf(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(null)), stop);
        await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(GatewayName(unknown))), stop);
        await OpenGatewayAsync(relay, control, owner, address, name, stop);
    }

    [Fact]
    public async Task GatewayRateLimitLeavesOtherOwnersReachableAndResets()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(clock, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string firstAddress = AddressOf(first);
        string secondAddress = AddressOf(second);
        string firstName = GatewayName(first);
        string secondName = GatewayName(second);
        using WebSocket firstControl = await relay.RegisterAsync(firstAddress, first, serverName: firstName);
        using WebSocket secondControl = await relay.RegisterAsync(secondAddress, second, serverName: secondName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        for (int call = 0; call < 272; call++)
        {
            await OpenGatewayAsync(relay, firstControl, first, firstAddress, firstName, stop, GatewaySource(call / 100));
        }
        await RefuseGatewayAsync(relay, TlsRecord(22, GatewayClientHello(firstName)), stop, GatewaySource(3));
        Assert.Equal("Public MCP gateway limit gateway-name-starts-total refused: peer=ipv6-/64, count=272, capacity=272",
            Assert.Single(log.Warnings));
        await OpenGatewayAsync(relay, secondControl, second, secondAddress, secondName, stop, GatewaySource(3));
        clock.Advance(TimeSpan.FromSeconds(10));
        await OpenGatewayAsync(relay, firstControl, first, firstAddress, firstName, stop, GatewaySource(0));
    }

    [Fact]
    public async Task GatewayBoundsConcurrentClientHellosBeforeReadingTheServerName()
    {
        var log = new GatewayRefusalLogger();
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain, gatewayLogger: log);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;
        var pending = new List<(Stream Client, Task Forwarding)>();
        try
        {
            for (int connection = 0; connection < 256; connection++)
            {
                pending.Add(relay.ConnectGateway(GatewaySource(connection / 8, connection % 8 + 1)));
            }
            (Stream extra, Task refused) = relay.ConnectGateway();
            using (extra)
            {
                await refused.WaitAsync(TimeSpan.FromSeconds(2), stop);
                Assert.Equal(0, await extra.ReadAsync(new byte[1], stop));
            }
            Assert.Equal("Public MCP gateway limit gateway-streams-total refused: peer=ipv4, count=256, capacity=256",
                Assert.Single(log.Warnings));

            (Stream first, Task closed) = pending[0];
            first.Dispose();
            pending.RemoveAt(0);
            await closed.WaitAsync(stop);
            await OpenGatewayAsync(relay, control, owner, address, name, stop);
        }
        finally
        {
            foreach ((Stream client, _) in pending)
            {
                client.Dispose();
            }
        }
    }

    private static async Task OpenGatewayAsync(InProcessRelay relay, WebSocket control, ECDsa owner, string address, string name,
        CancellationToken stop, IPAddress? sourceAddress = null)
    {
        (Stream client, Task forwarding) = relay.ConnectGateway(sourceAddress);
        using (client)
        {
            byte[] hello = TlsRecord(22, GatewayClientHello(name));
            await client.WriteAsync(hello, stop);
            RelayMessage open = await GatewayRequestAsync(control, name, stop);
            using WebSocket accepted = await GatewayAcceptAsync(relay, address, name, open.Nonce!, owner, stop);
            using var upstream = new RelayStream(accepted);
            byte[] received = new byte[hello.Length];
            await upstream.ReadExactlyAsync(received, stop);
            Assert.Equal(hello, received);
        }
        await forwarding.WaitAsync(stop);
    }

    private static async Task RefuseGatewayAsync(InProcessRelay relay, byte[] hello, CancellationToken stop, IPAddress? sourceAddress = null)
    {
        (Stream client, Task forwarding) = relay.ConnectGateway(sourceAddress);
        using (client)
        {
            await client.WriteAsync(hello, stop);
            await forwarding.WaitAsync(TimeSpan.FromSeconds(2), stop);
            Assert.Equal(0, await client.ReadAsync(new byte[1], stop));
        }
    }

    private static async Task<RelayMessage> GatewayRequestAsync(WebSocket control, string name, CancellationToken stop)
    {
        RelayMessage open = Assert.IsType<RelayMessage>(await RelayProtocol.ReceiveAsync(control, stop));
        Assert.Equal("gateway-stream", open.Kind);
        Assert.Equal(name, open.ServerName);
        Assert.True(RelayProtocol.IsId(open.Nonce));
        return open;
    }

    private static async Task<WebSocket> GatewayAcceptAsync(InProcessRelay relay, string address, string name, string nonce, ECDsa key, CancellationToken stop)
    {
        WebSocket accepted = relay.Connect();
        try
        {
            await RelayProtocol.SendAsync(accepted, new("gateway-accept", Address: address, Nonce: nonce,
                Signature: RelayProtocol.ProveGatewayStream(key, name, nonce)), stop);
            return accepted;
        }
        catch
        {
            accepted.Dispose();
            throw;
        }
    }

    private static string GatewayName(ECDsa key) => RelayProtocol.GatewayName(PublicKey(key), GatewayDomain);

    private static string PublicKey(ECDsa key) => Base64Url.EncodeToString(key.ExportSubjectPublicKeyInfo());

    private static byte[] GatewayClientHello(string? name, string? applicationProtocol = null)
    {
        byte[] serverName = name is null
            ? []
            : [0, 0, .. TlsVector(TlsVector([0, .. TlsVector(Encoding.ASCII.GetBytes(name))]))];
        byte[] alpn = applicationProtocol is null
            ? []
            : [0, 16, .. TlsVector(TlsVector([(byte)applicationProtocol.Length, .. Encoding.ASCII.GetBytes(applicationProtocol)]))];
        byte[] body =
        [
            3, 3, .. RandomNumberGenerator.GetBytes(32), // legacy version and random
            0, // empty legacy session id
            0, 2, 0xc0, 0x2f, // one offered cipher suite
            1, 0, // null compression
            .. TlsVector([.. serverName, .. alpn]),
        ];
        return [1, 0, (byte)(body.Length >> 8), (byte)body.Length, .. body];
    }

    private static byte[] TlsRecord(byte type, byte[] content) => [type, 3, 1, .. TlsVector(content)];

    private static byte[] TlsVector(byte[] content) => [(byte)(content.Length >> 8), (byte)content.Length, .. content];
}
