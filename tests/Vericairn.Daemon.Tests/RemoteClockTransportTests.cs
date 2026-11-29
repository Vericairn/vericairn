// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RemoteClockTransportTests
{
    [Fact]
    public async Task OnlyAnAdmittedDevicesOptInIdentityProofGetsTheRuntimeClockOnFreshnessRefusal()
    {
        DaemonTestHome.Ensure();
        using var fixture = new HistoryFixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string principal = fixture.Estate.OperatorId;
        string id = Ulid.NewUlid(fixture.Estate.Clock.AddSeconds(1)).Value;
        string publicKey = RecordSigning.EncodePublicKey(key.ExportSubjectPublicKeyInfo());
        var signer = new StandInSigner(id, key);
        var body = DeviceRecords.Body(principal, "Phone fixture", "android", "file-owner-only", publicKey, ["local-network"], 3);
        RecordEnvelope device = fixture.Estate.Add("device", principal, body.ToJsonString(), id: id, signer: signer);
        fixture.Estate.Add("admission", principal, HistoryFixture.Admission(principal, "Admit the phone fixture."), device.Reference, signer: fixture.OperatorSigner);
        using EstateService service = EstateService.Open(fixture.Root);
        Assert.Equal("admitted", service.Standing(id)?.Admission);

        var runtime = new ManualTime(fixture.Estate.Clock.AddMinutes(1));
        var authenticator = new RequestAuthenticator(service, 10, () => publicKey, runtime);
        authenticator.StartAccepting();
        runtime.Advance(TimeSpan.FromSeconds(1));
        DateTimeOffset now = runtime.GetUtcNow();
        string expectedDate = now.ToString("R", CultureInfo.InvariantCulture);
        var name = new X500DistinguishedName("CN=fixture");
        using X509Certificate2 certificate = new CertificateRequest(name, key, HashAlgorithmName.SHA256)
            .Create(name, X509SignatureGenerator.CreateForECDsa(key), now.AddMinutes(-1), now.AddMinutes(10), [1]);
        string nonce = PairingProtocol.NewNonce();
        string query = "?nonce=" + nonce + "&clock=1";
        DateTimeOffset phone = now.AddMinutes(5);

        DefaultHttpContext staleProof = Request(RuntimeIdentityScheme.Path, query, phone);
        Assert.Contains("ahead of the runtime's clock", (await authenticator.VerifyLocalNetworkAsync(staleProof))!.Message, StringComparison.Ordinal);
        Assert.Equal(expectedDate, staleProof.Response.Headers.Date.ToString());
        Assert.False(staleProof.Items.ContainsKey(RequestAuthenticator.DeviceItem));

        DefaultHttpContext freshProof = Request(RuntimeIdentityScheme.Path, query, now);
        Assert.Null(await authenticator.VerifyLocalNetworkAsync(freshProof));
        Assert.Equal(expectedDate, freshProof.Response.Headers.Date.ToString());
        Assert.Equal(id, Assert.IsType<AuthenticatedDevice>(freshProof.Items[RequestAuthenticator.DeviceItem]).Identity);

        DefaultHttpContext replay = Request(RuntimeIdentityScheme.Path, query, now);
        replay.Request.Headers[RequestSigning.SignatureHeader] = freshProof.Request.Headers[RequestSigning.SignatureHeader];
        Assert.NotNull(await authenticator.VerifyLocalNetworkAsync(replay));
        Assert.DoesNotContain("Date", replay.Response.Headers.Keys, StringComparer.OrdinalIgnoreCase);

        DefaultHttpContext oldProof = Request(RuntimeIdentityScheme.Path, "?nonce=" + nonce, phone);
        Assert.NotNull(await authenticator.VerifyLocalNetworkAsync(oldProof));
        Assert.DoesNotContain("Date", oldProof.Response.Headers.Keys, StringComparer.OrdinalIgnoreCase);

        DefaultHttpContext ordinary = Request("/v1/status", query, phone);
        Assert.NotNull(await authenticator.VerifyLocalNetworkAsync(ordinary));
        Assert.DoesNotContain("Date", ordinary.Response.Headers.Keys, StringComparer.OrdinalIgnoreCase);

        DefaultHttpContext unpaired = Request(RuntimeIdentityScheme.Path, query, phone);
        unpaired.Connection.ClientCertificate = null;
        Assert.NotNull(await authenticator.VerifyLocalNetworkAsync(unpaired));
        Assert.DoesNotContain("Date", unpaired.Response.Headers.Keys, StringComparer.OrdinalIgnoreCase);

        DefaultHttpContext Request(string path, string queryString, DateTimeOffset signedAt)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "GET";
            context.Request.Path = path;
            context.Request.QueryString = new QueryString(queryString);
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = path + queryString;
            context.Request.Body = new MemoryStream();
            string at = RequestSigning.FormatTime(signedAt);
            byte[] digest = path == RuntimeIdentityScheme.Path
                ? RequestSigning.Digest("GET", path + queryString, at, [])
                : RequestSigning.LocalNetworkDigest(fixture.Estate.Estate.Id, publicKey, "GET", path + queryString, at, []);
            context.Request.Headers[RequestSigning.DeviceHeader] = id;
            context.Request.Headers[RequestSigning.SignedAtHeader] = at;
            context.Request.Headers[RequestSigning.SignatureHeader] = signer.Sign(digest).Signature;
            context.Connection.ClientCertificate = certificate;
            return context;
        }
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(300)]
    [InlineData(-300)]
    [InlineData(660)]
    public async Task APreviouslyPairedPhoneCanReadTheRuntimeAcrossClockDifferences(double seconds)
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync();
        RuntimeConnection connection = harness.Pair(harness.Estate.BuilderId);
        // Separate the controlled runtime from the machine clock that would otherwise supply the HTTP Date header.
        harness.Time.Advance(TimeSpan.FromMinutes(6));
        var phone = new OffsetTime(harness.Time, TimeSpan.FromSeconds(seconds));
        using VericairnClient client = VericairnClient.LocalNetwork(connection, harness.Signer(connection), timeout: null, clock: phone, useRuntimeTime: true);

        // Even a larger difference can read current material so Remote can explain why it refuses to sign.
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Equal(harness.Estate.Estate.Id, (await client.HealthAsync(token)).Estate);
        Assert.False((await client.StatusAsync(token)).HasErrors);
    }

    [Theory]
    [InlineData(960, "16 minutes ahead of")]
    [InlineData(-86460, "24 hours behind")]
    public async Task APreviouslyPairedPhoneReportsSkewBeyondTheCredentialWindow(int seconds, string estimate)
    {
        // Kestrel supplies the Date on an admission refusal, so use the same clock for the runtime.
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(systemClock: true);
        RuntimeConnection connection = harness.Pair(harness.Estate.BuilderId);
        var phone = new OffsetTime(TimeProvider.System, TimeSpan.FromSeconds(seconds));
        using VericairnClient client = VericairnClient.LocalNetwork(connection, harness.Signer(connection), timeout: null, clock: phone, useRuntimeTime: true);

        ClientUnavailableException refusal = await Assert.ThrowsAsync<ClientUnavailableException>(() => client.HealthAsync(TestContext.Current.CancellationToken));
        Assert.False(refusal.OutcomeUnknown);
        Assert.Equal("unavailable", ClientFailure.FromException(refusal)?.Code);
        Assert.Contains("The phone's clock may be wrong", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(estimate, refusal.Message, StringComparison.Ordinal);
    }

    private sealed class StandInSigner(string id, ECDsa key) : IRecordSigner
    {
        public string DeviceId => id;

        public RecordSignature Sign(ReadOnlySpan<byte> digest) => new(RecordSigning.Algorithm, DeviceId,
            Base64Url.EncodeToString(key.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    private sealed class OffsetTime(TimeProvider runtime, TimeSpan difference) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => runtime.GetUtcNow() + difference;
    }
}
