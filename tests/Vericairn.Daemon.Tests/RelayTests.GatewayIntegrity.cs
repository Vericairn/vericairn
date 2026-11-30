// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vericairn.Protocol;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GatewayRejectsRewrittenTlsHandshake(bool fromOwner)
    {
        await using var relay = new InProcessRelay(TimeProvider.System, gatewayDomain: GatewayDomain);
        using ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string address = AddressOf(owner);
        string name = GatewayName(owner);
        using WebSocket control = await relay.RegisterAsync(address, owner, serverName: name);

        using ECDsa certificateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", certificateKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 issued = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        byte[] pfx = issued.Export(X509ContentType.Pkcs12);
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(pfx, null, RuntimeCertificate.KeyStorage);
        CryptographicOperations.ZeroMemory(pfx);
        SslStreamCertificateContext certificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(GatewayTestDeadline);
        CancellationToken stop = deadline.Token;

        using Stream transport = relay.ConnectGateway().Client;
        using var clientTls = new SslStream(transport, leaveInnerStreamOpen: true);
        Task<Exception?> clientAuthentication = Record.ExceptionAsync(() => clientTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = name,
            AllowTlsResume = false,
            RemoteCertificateValidationCallback = (_, presented, _, _) =>
                presented is not null && certificate.RawData.AsSpan().SequenceEqual(presented.GetRawCertData()),
        }, stop)).AsTask();
        RelayMessage open = await GatewayRequestAsync(control, name, stop);
        using WebSocket accepted = await GatewayAcceptAsync(relay, address, name, open.Nonce!, owner, stop);
        // The name and record framing survive. Authenticating the two different hello transcripts must fail.
        using var rewritten = new FlipOneByte(new RelayStream(accepted), 20, sent: fromOwner);
        using var ownerTls = new SslStream(rewritten, leaveInnerStreamOpen: true);
        Task<Exception?> ownerAuthentication = Record.ExceptionAsync(() => ownerTls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificateContext = certificateContext,
            AllowTlsResume = false,
        }, stop)).AsTask();
        try
        {
            Task<Exception?> first = await Task.WhenAny(clientAuthentication, ownerAuthentication).WaitAsync(stop);
            Exception? failure = await first;
            if (failure is null)
            {
                failure = await (first == clientAuthentication ? ownerAuthentication : clientAuthentication);
            }

            Assert.True(rewritten.Rewritten);
            Assert.True(failure is AuthenticationException or IOException, failure?.Message ?? "Both endpoints authenticated altered TLS bytes.");
        }
        finally
        {
            await deadline.CancelAsync();
            await Task.WhenAll(clientAuthentication, ownerAuthentication);
        }
    }
}
