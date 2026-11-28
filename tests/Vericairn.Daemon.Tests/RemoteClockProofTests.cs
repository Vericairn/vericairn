// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed class RemoteClockProofTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClockRefusalRetriesOnlyIdentityProofAndTrustsTimeOnlyAfterVerification(bool validProof)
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

        Task Prove() => LocalNetworkTransport.ProveAsync(stream, connection, signer, certificate, client, clock, token);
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
            Assert.Contains("did not prove the runtime identity", refusal.Message, StringComparison.Ordinal);
            Assert.False(clock.Current);
            Assert.Equal(phone.GetUtcNow(), clock.Now);
        }
        Assert.Equal(2, requests);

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
                return HttpResponse("401 Unauthorized", runtime, []);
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
    }

    private static byte[] HttpResponse(string status, DateTimeOffset date, byte[] body)
    {
        string head = FormattableString.Invariant($"HTTP/1.1 {status}\r\nDate: {date.ToString("R", CultureInfo.InvariantCulture)}\r\nContent-Length: {body.Length}\r\n\r\n");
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
