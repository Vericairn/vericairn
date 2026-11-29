// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task ARelayedFreshnessRefusalKeepsTheStreamOpenOnlyWithARefusalProof()
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness runtime = await StartRelayRuntimeAsync(relay, systemClock: false);
        RuntimeConnection phone = runtime.Pair(runtime.Estate.BuilderId);
        RelayRoute route = Assert.IsType<RelayRoute>(phone.Relay);
        DeviceRequestSigner signer = runtime.Signer(phone);
        using var credential = new LocalNetworkCredential(signer, Base64Url.DecodeFromChars(phone.DevicePublicKey));
        using WebSocket socket = relay.Connect();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        deadline.CancelAfter(TestTiming.HangTimeout);
        await RelayProtocol.SendAsync(socket, new("join", Ticket: route.Ticket), deadline.Token);
        Assert.Equal("joined", (await RelayProtocol.ReceiveAsync(socket, deadline.Token))?.Kind);
        using var tls = new SslStream(new RelayStream(socket));
        await tls.AuthenticateAsClientAsync(LocalNetworkTls.ClientOptions(LocalNetworkTls.Current, (_, c, _, _) => c is not null,
            credential.Current()), deadline.Token);

        string certificate = RuntimeIdentityScheme.CertificateFingerprint(tls.RemoteCertificate!.GetRawCertData());
        string client = RuntimeIdentityScheme.CertificateFingerprint(credential.Current().RawData);
        DateTimeOffset now = runtime.Time.GetUtcNow();
        DateTimeOffset stale = now - RequestSigning.MaxSkew - TimeSpan.FromSeconds(1);
        // A device gets eight refusal signatures in this window. The harness clock holds the window fixed.
        for (int i = 0; i < 8; i++)
        {
            var refusal = await RequestProofAsync(stale);
            Assert.Equal((int)HttpStatusCode.Unauthorized, refusal.Status);
            string signature = Assert.IsType<string>(refusal.RefusalProof);
            var proof = new RuntimeIdentityProof(phone.Estate, phone.Identity, certificate, client, refusal.Nonce, signature);
            Assert.True(RuntimeIdentityScheme.Verify(proof, phone.Identity, phone.Estate, certificate, client, refusal.Nonce));
            Assert.False(refusal.Closed);
        }

        Assert.Equal((int)HttpStatusCode.OK, (await RequestProofAsync(now)).Status);

        var exhausted = await RequestProofAsync(stale);
        Assert.Equal((int)HttpStatusCode.Unauthorized, exhausted.Status);
        Assert.Null(exhausted.RefusalProof);
        Assert.True(exhausted.Closed);

        async Task<(int Status, string? RefusalProof, bool Closed, string Nonce)> RequestProofAsync(DateTimeOffset at)
        {
            string nonce = PairingProtocol.NewNonce();
            string target = RuntimeIdentityScheme.Path + "?nonce=" + nonce + "&clock=1";
            string signedAt = RequestSigning.FormatTime(at);
            string signature = Base64Url.EncodeToString(signer.Sign(RequestSigning.Digest("GET", target, signedAt, [])));
            string request = $"GET {target} HTTP/1.1\r\nHost: {phone.Address}\r\n{RequestSigning.DeviceHeader}: {phone.Device}\r\n{RequestSigning.SignedAtHeader}: {signedAt}\r\n{RequestSigning.SignatureHeader}: {signature}\r\n\r\n";
            await tls.WriteAsync(Encoding.ASCII.GetBytes(request), deadline.Token);
            var (status, _, proof, _, closed) = await RawHttp.ReadDatedResponseAsync(tls, deadline.Token);
            return (status, proof, closed, nonce);
        }
    }
}
