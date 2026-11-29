// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed class RemoteClockProofTests
{
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, "valid")]
    [InlineData(false, "valid")]
    [InlineData(false, "wrong-nonce")]
    [InlineData(false, "wrong-runtime-certificate")]
    [InlineData(false, "wrong-client-certificate")]
    [InlineData(false, "missing")]
    public async Task AClockRefusalRetriesOnlyIdentityProofAndTrustsTimeOnlyAfterVerification(bool validProof, string? relayRefusalProof)
    {
        DateTimeOffset runtime = new(2026, 11, 28, 21, 10, 46, TimeSpan.Zero);
        var phone = new ManualTime(runtime.AddMinutes(11));
        var clock = new PairedRuntimeClock(phone);
        using var identityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identity = Base64Url.EncodeToString(identityKey.ExportSubjectPublicKeyInfo());
        string certificate = RuntimeIdentityScheme.CertificateFingerprint("runtime certificate"u8);
        string client = RuntimeIdentityScheme.CertificateFingerprint("phone certificate"u8);
        var connection = new RuntimeConnection("phone-connection", "127.0.0.1:7443", "test-estate", "Test Estate", identity, "phone-device",
            Base64Url.EncodeToString(deviceKey.ExportSubjectPublicKeyInfo()), "operator", "Operator", ["local-network"], RequestSigning.FormatTime(runtime));
        var signer = new PhoneSigner(connection.Device, deviceKey);
        string? firstNonce = null;
        int requests = 0;
        using var stream = new ProofStream(Reply);
        CancellationToken token = TestContext.Current.CancellationToken;

        Task Prove() => LocalNetworkTransport.ProveAsync(stream, connection, signer, certificate, client, clock, token,
            relayed: relayRefusalProof is not null);
        bool retries = relayRefusalProof is null or "valid";
        if (validProof)
        {
            await Prove();
            Assert.True(clock.Current);
            Assert.Equal(runtime.AddSeconds(1), clock.Now);
            phone.Advance(TimeSpan.FromSeconds(7));
            Assert.Equal(runtime.AddSeconds(8), clock.Now);
        }
        else
        {
            var refusal = await Assert.ThrowsAsync<RuntimeConnectionException>(Prove);
            Assert.Equal(ConnectionStates.Unavailable, refusal.State);
            Assert.Contains(retries ? "did not prove the runtime identity" : "without proving its identity", refusal.Message, StringComparison.Ordinal);
            Assert.False(clock.Current);
            Assert.Equal(phone.GetUtcNow(), clock.Now);
        }
        Assert.Equal(retries ? 2 : 1, requests);

        byte[] Reply(string request)
        {
            string[] lines = request.Split("\r\n");
            string[] start = lines[0].Split(' ');
            Assert.Equal(3, start.Length);
            Assert.Equal("GET", start[0]);
            string target = start[1];
            const string Prefix = RuntimeIdentityScheme.Path + "?nonce=";
            const string Suffix = "&clock=1";
            Assert.StartsWith(Prefix, target, StringComparison.Ordinal);
            Assert.EndsWith(Suffix, target, StringComparison.Ordinal);
            string nonce = target[Prefix.Length..^Suffix.Length];
            Assert.True(PairingProtocol.IsNonce(nonce));
            Assert.Equal(connection.Device, Header(RequestSigning.DeviceHeader));
            string signedAt = Header(RequestSigning.SignedAtHeader);
            Assert.True(deviceKey.VerifyHash(RequestSigning.Digest("GET", target, signedAt, []),
                Base64Url.DecodeFromChars(Header(RequestSigning.SignatureHeader)), DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            string Header(string name) => Assert.Single(lines, line => line.StartsWith(name + ": ", StringComparison.Ordinal))[(name.Length + 2)..];

            Assert.False(clock.Current);
            if (++requests == 1)
            {
                firstNonce = nonce;
                Assert.Equal(RequestSigning.FormatTime(phone.GetUtcNow()), signedAt);
                return HttpResponse("401 Unauthorized", runtime, [], refusalProof: SignRefusal(nonce));
            }

            Assert.Equal(2, requests);
            Assert.NotEqual(firstNonce, nonce);
            Assert.Equal(RequestSigning.FormatTime(runtime), signedAt);
            string proofClient = validProof ? client : RuntimeIdentityScheme.CertificateFingerprint("another phone certificate"u8);
            byte[] digest = RuntimeIdentityScheme.Digest(connection.Estate, certificate, proofClient, nonce);
            string signature = Base64Url.EncodeToString(identityKey.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            var proof = new RuntimeIdentityProof(connection.Estate, identity, certificate, proofClient, nonce, signature);
            return HttpResponse("200 OK", runtime.AddSeconds(1), JsonSerializer.SerializeToUtf8Bytes(proof, ProtocolJson.Options));
        }

        string? SignRefusal(string nonce)
        {
            if (relayRefusalProof is null or "missing") return null;
            string proofNonce = relayRefusalProof == "wrong-nonce" ? PairingProtocol.NewNonce() : nonce;
            string proofCertificate = relayRefusalProof == "wrong-runtime-certificate"
                ? RuntimeIdentityScheme.CertificateFingerprint("another runtime certificate"u8) : certificate;
            string proofClient = relayRefusalProof == "wrong-client-certificate"
                ? RuntimeIdentityScheme.CertificateFingerprint("another phone certificate"u8) : client;
            byte[] digest = RuntimeIdentityScheme.Digest(connection.Estate, proofCertificate, proofClient, proofNonce);
            return Base64Url.EncodeToString(identityKey.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
    }

    [Theory]
    [InlineData(960, true, -2, false, "16 minutes ahead of")]
    [InlineData(-86400, true, -2, false, "24 hours behind")]
    [InlineData(660, true, -2, false, null)]
    [InlineData(960, false, -2, false, null)]
    [InlineData(0, false, 720, false, "2 minutes before its TLS credential becomes valid")]
    [InlineData(960, true, -2, true, null)]
    public async Task OnlyADirectUnprovenRefusalWithACredentialTimeMismatchCanExplainSkew(int seconds, bool sendDate, int issuedSeconds,
        bool relayed, string? estimate)
    {
        DateTimeOffset runtime = new(2026, 11, 28, 21, 10, 46, TimeSpan.Zero);
        var phone = new ManualTime(runtime.AddSeconds(seconds));
        var clock = new PairedRuntimeClock(phone);
        using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKey = Base64Url.EncodeToString(deviceKey.ExportSubjectPublicKeyInfo());
        var connection = new RuntimeConnection("phone-connection", "127.0.0.1:7443", "test-estate", "Test Estate", publicKey, "phone-device",
            publicKey, "operator", "Operator", ["local-network"], RequestSigning.FormatTime(runtime));
        var signer = new PhoneSigner(connection.Device, deviceKey);
        // Two seconds since issuance puts a one-day skew past expiry. A future issuance models a rewind on the phone.
        DateTimeOffset issued = phone.GetUtcNow().AddSeconds(issuedSeconds);
        var name = new X500DistinguishedName("CN=phone fixture");
        using X509Certificate2 credential = new CertificateRequest(name, deviceKey, HashAlgorithmName.SHA256)
            .Create(name, X509SignatureGenerator.CreateForECDsa(deviceKey), issued.AddMinutes(-10), issued.AddDays(1), [1]);
        string certificate = RuntimeIdentityScheme.CertificateFingerprint("runtime certificate"u8);
        string client = RuntimeIdentityScheme.CertificateFingerprint(credential.RawData);
        // Leave the relayed refusal open and give it a signature for a different nonce.
        string? wrongProof = relayed ? Base64Url.EncodeToString(deviceKey.SignHash(
            RuntimeIdentityScheme.Digest(connection.Estate, certificate, client, PairingProtocol.NewNonce()),
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) : null;
        byte[] problem = JsonSerializer.SerializeToUtf8Bytes(new Problem("denied", "A new device pairs first.", []), ProtocolJson.Options);
        int requests = 0;
        using var stream = new ProofStream(_ =>
        {
            ++requests;
            return HttpResponse("401 Unauthorized", sendDate ? runtime : null, problem, close: !relayed, refusalProof: wrongProof);
        });

        RuntimeConnectionException refusal = await Assert.ThrowsAsync<RuntimeConnectionException>(() => LocalNetworkTransport.ProveAsync(
            stream, connection, signer, certificate, client, clock, TestContext.Current.CancellationToken, credential, relayed: relayed));
        Assert.Equal(ConnectionStates.Unavailable, refusal.State);
        Assert.Equal(estimate is not null, refusal.ClockDiagnostic);
        if (estimate is not null)
        {
            Assert.Contains("The phone's clock may be wrong", refusal.Message, StringComparison.Ordinal);
            Assert.Contains(estimate, refusal.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("without proving its identity", refusal.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("A new device pairs first.", refusal.Message, StringComparison.Ordinal);
        }
        Assert.Equal(1, requests);
        Assert.False(clock.Current);
        Assert.Equal(phone.GetUtcNow(), clock.Now);
    }

    private static byte[] HttpResponse(string status, DateTimeOffset? date, byte[] body, bool close = false, string? refusalProof = null)
    {
        string clock = date is { } at ? $"Date: {at.ToString("R", CultureInfo.InvariantCulture)}\r\n" : "";
        string connection = close ? "Connection: close\r\n" : "";
        string proof = refusalProof is null ? "" : $"{RuntimeIdentityScheme.RefusalProofHeader}: {refusalProof}\r\n";
        string head = FormattableString.Invariant($"HTTP/1.1 {status}\r\n{clock}{connection}{proof}Content-Length: {body.Length}\r\n\r\n");
        return [.. Encoding.ASCII.GetBytes(head), .. body];
    }

    private sealed class PhoneSigner(string device, ECDsa key) : IRequestSigner
    {
        public string DeviceId => device;

        public byte[] Sign(ReadOnlySpan<byte> digest) => key.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private sealed class ProofStream(Func<string, byte[]> reply) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] response = reply(Encoding.ASCII.GetString(buffer.Span));
            Position = 0;
            SetLength(0);
            Write(response);
            Position = 0;
            return ValueTask.CompletedTask;
        }
    }
}
