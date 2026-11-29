// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public void OnlyTheRecordedClientCertificateCanReceiveARefusalProof()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var authenticator = new RequestAuthenticator(service, 100, () => null, time);
        string recorded = AdmitProofDevice(service, estate.OperatorId, "Recorded phone", RequestAuthenticator.LocalNetworkProfile);
        Assert.True(service.DeviceRevoke(new RevokeRequest(recorded, estate.OperatorId, "Fixture.")).Ok);

        string neverPaired = Ulid.NewUlid().Value;
        using var strangerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        using X509Certificate2 stranger = PublicCertificate(strangerKey, time.GetUtcNow());
        using X509Certificate2 known = RecordedCertificate(recorded, time.GetUtcNow());
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Connection.ClientCertificate = stranger;
        context.Request.Headers[RequestSigning.DeviceHeader] = neverPaired;
        Assert.False(authenticator.TakeIdentityProof(context));
        context.Request.Headers[RequestSigning.DeviceHeader] = recorded;
        Assert.False(authenticator.TakeIdentityProof(context));
        context.Connection.ClientCertificate = known;
        Assert.True(authenticator.TakeIdentityProof(context));
    }

    [Fact]
    public async Task ARelayedRefusalProofRequiresTheTicketedDevice()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var authenticator = new RequestAuthenticator(service, 100, () => null, time);
        string device = AdmitProofDevice(service, estate.OperatorId, "Recorded phone", RequestAuthenticator.RelayProfile);
        string other = AdmitProofDevice(service, estate.OperatorId, "Other phone", RequestAuthenticator.RelayProfile);
        Assert.True(service.DeviceRevoke(new RevokeRequest(device, estate.OperatorId, "Fixture.")).Ok);
        using X509Certificate2 certificate = RecordedCertificate(device, time.GetUtcNow());

        await using var connection = new DefaultConnectionContext();
        connection.Items[DaemonHost.RelayMarker] = true;
        var context = new DefaultHttpContext();
        context.Features.Set<IConnectionItemsFeature>(connection);
        context.Connection.ClientCertificate = certificate;
        context.Request.Headers[RequestSigning.DeviceHeader] = device;

        // Check the refusal signer independently of the relay listener's certificate check.
        Assert.False(authenticator.TakeIdentityProof(context, other));
        Assert.False(authenticator.TakeIdentityProof(context));
        Assert.True(authenticator.TakeIdentityProof(context, device));
    }

    private static string AdmitProofDevice(EstateService service, string operatorId, string name, string profile)
    {
        WriteOutcome created = service.DeviceCreate(new DeviceCreateRequest(operatorId, name, "file", [profile]));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        WriteOutcome admitted = service.DeviceAdmit(new AdmitRequest(device, operatorId, "Fixture."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        return device;
    }

    private static X509Certificate2 RecordedCertificate(string device, DateTimeOffset now)
    {
        using var key = ECDsa.Create();
        byte[] fixture = File.ReadAllBytes(Path.Combine(VericairnHome.Path(), "keys", device + ".p8"));
        try { key.ImportPkcs8PrivateKey(fixture, out _); }
        finally { CryptographicOperations.ZeroMemory(fixture); }
        return PublicCertificate(key, now);
    }

    private static X509Certificate2 PublicCertificate(ECDsa key, DateTimeOffset now)
    {
        using var leaf = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = new X500DistinguishedName("CN=Test device");
        var request = new CertificateRequest(name, leaf, HashAlgorithmName.SHA256);
        return request.Create(name, X509SignatureGenerator.CreateForECDsa(key), now.AddMinutes(-5), now.AddDays(1), [1]);
    }

    [Theory]
    [InlineData("192.0.2.1", "::ffff:192.0.2.1", "192.0.2.2")]
    [InlineData("2001:db8:1::1", "2001:db8:1::2", "2001:db8:2::1")]
    [InlineData(null, null, "192.0.2.2")]
    public void RefusalProofBurstsAreLimitedAcrossAddressesAndDevices(string? first, string? shared, string separate)
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var proofs = new IdentityProofBudget(time);
        IPAddress? address = first is null ? null : IPAddress.Parse(first);
        IPAddress? samePeer = shared is null ? null : IPAddress.Parse(shared);
        IPAddress otherPeer = IPAddress.Parse(separate);
        string[] devices = Enumerable.Range(0, 5).Select(_ => Ulid.NewUlid().Value).ToArray();

        Assert.Equal(8, Enumerable.Range(0, 20).Count(i => proofs.Take(devices[0], i % 2 == 0 ? address : otherPeer, refused: true)));
        foreach (string device in devices.Skip(1).Take(3))
        {
            Assert.Equal(8, Enumerable.Range(0, 8).Count(_ => proofs.Take(device, address, refused: true)));
        }

        Assert.Equal(4, Enumerable.Range(0, 8).Count(_ => proofs.Take(devices[4], samePeer, refused: true)));
        Assert.True(proofs.Take(devices[4], otherPeer, refused: true));
        Assert.True(proofs.Take(devices[4], samePeer, refused: false));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(proofs.Take(devices[0], samePeer, refused: true));
    }

    [Theory]
    [InlineData(false, 1024)]
    [InlineData(true, 128)]
    public void RuntimeWideProofBudgetAppliesAcrossPeersAndDevices(bool refused, int limit)
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var proofs = new IdentityProofBudget(time);
        for (int i = 0; i < limit; i++)
        {
            // Every request uses a new device and a new peer /64, so only the runtime limit can refuse it.
            Assert.True(proofs.Take(Ulid.NewUlid().Value, IPAddress.Parse($"2001:db8:{i:x}::1"), refused));
        }

        string next = Ulid.NewUlid().Value;
        IPAddress nextPeer = IPAddress.Parse("2001:db8:ffff::1");
        Assert.False(proofs.Take(next, nextPeer, refused));
        if (refused)
        {
            Assert.True(proofs.Take(next, nextPeer, refused: false));
        }
        else
        {
            Assert.False(proofs.Take(next, nextPeer, refused: true));
        }

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(proofs.Take(next, nextPeer, refused));
    }

    [Fact]
    public async Task AuthenticatedProofsReturn429AtTheDeviceLimitWithoutSigning()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate(2);
        using EstateService service = EstateService.Open(estate.Root);
        string device = AdmitProofDevice(service, estate.OperatorId, "Recorded phone", RequestAuthenticator.LocalNetworkProfile);
        var keys = new FileKeyStore(VericairnHome.Path());
        var signer = new DeviceRequestSigner(keys, device);
        RuntimeIdentity identity = RuntimeIdentity.LoadOrCreate(Path.Combine(estate.Root, "identity"), keys);
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var authenticator = new RequestAuthenticator(service, 100, () => identity.PublicKey, time);
        authenticator.StartAccepting();
        time.Advance(TimeSpan.FromSeconds(1));
        using X509Certificate2 certificate = RecordedCertificate(device, time.GetUtcNow());
        string runtimeFingerprint = RuntimeIdentityScheme.CertificateFingerprint("Runtime certificate"u8);
        string clientFingerprint = RuntimeIdentityScheme.CertificateFingerprint(certificate.RawData);
        int signed = 0;

        await using var connection = new DefaultConnectionContext();
        connection.Items[DaemonHost.LocalNetworkMarker] = true;
        for (int i = 0; i < 64; i++)
        {
            Assert.Equal(StatusCodes.Status200OK, await ProveAsync());
        }

        Assert.Equal(StatusCodes.Status429TooManyRequests, await ProveAsync());
        Assert.Equal(64, signed);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(StatusCodes.Status200OK, await ProveAsync());

        async Task<int?> ProveAsync()
        {
            string nonce = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            var context = new DefaultHttpContext { RequestAborted = TestStop };
            context.Features.Set<IConnectionItemsFeature>(connection);
            context.Connection.RemoteIpAddress = IPAddress.Loopback;
            context.Connection.ClientCertificate = certificate;
            context.Request.Method = HttpMethods.Get;
            context.Request.Path = RuntimeIdentityScheme.Path;
            context.Request.QueryString = QueryString.Create("nonce", nonce);
            string target = context.Request.Path + context.Request.QueryString;
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
            string signedAt = RequestSigning.FormatTime(time.GetUtcNow());
            context.Request.Headers[RequestSigning.DeviceHeader] = device;
            context.Request.Headers[RequestSigning.SignedAtHeader] = signedAt;
            context.Request.Headers[RequestSigning.SignatureHeader] = Base64Url.EncodeToString(signer.Sign(RequestSigning.Digest(HttpMethods.Get, target, signedAt, [])));
            Assert.Null(await authenticator.VerifyLocalNetworkAsync(context));
            using Stream verifiedBody = context.Request.Body;
            IResult response = DaemonRoutes.Prove(context, nonce, hasIdentity: true, authenticator, (_, requestNonce) =>
            {
                signed++;
                return identity.Prove(estate.Estate.Id, runtimeFingerprint, clientFingerprint, requestNonce);
            });
            return Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode;
        }
    }

    [Fact]
    public async Task ANeverPairedDeviceGetsNoSignedRefusalAndARevokedDeviceShowsDenied()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync();
        RuntimeConnection paired = harness.Pair(harness.Estate.BuilderId);
        string stranger = Ulid.NewUlid().Value;
        byte[] strangerKey = harness.DeviceKeys.Create(stranger);
        RuntimeConnection unpaired = paired with { Id = stranger, Device = stranger, DevicePublicKey = Base64Url.EncodeToString(strangerKey) };
        ConnectionStatus unavailable = await harness.Connections.ProbeAsync(unpaired, cancellationToken: TestStop);
        Assert.Equal(ConnectionStates.Unavailable, unavailable.State);

        Assert.True(harness.Socket.DeviceRevoke(new RevokeRequest(paired.Device, harness.Estate.OperatorId, "Fixture.")).Ok);
        ConnectionStatus denied = await harness.Connections.ProbeAsync(paired, cancellationToken: TestStop);
        Assert.Equal(ConnectionStates.Denied, denied.State);
        Assert.Contains("revoked", denied.Message, StringComparison.Ordinal);
    }
}
