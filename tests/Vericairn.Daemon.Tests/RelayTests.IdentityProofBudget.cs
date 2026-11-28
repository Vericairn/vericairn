// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;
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
        WriteOutcome created = service.DeviceCreate(new DeviceCreateRequest(estate.OperatorId, "Recorded phone", "file", ["local-network"]));
        Assert.True(created.Ok, created.Problem?.Message);
        string recorded = created.Written!.Id;
        Assert.True(service.DeviceAdmit(new AdmitRequest(recorded, estate.OperatorId, "Fixture.")).Ok);
        Assert.True(service.DeviceRevoke(new RevokeRequest(recorded, estate.OperatorId, "Fixture.")).Ok);

        string neverPaired = Ulid.NewUlid().Value;
        using var strangerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var recordedKey = ECDsa.Create();
        byte[] fixture = File.ReadAllBytes(Path.Combine(VericairnHome.Path(), "keys", recorded + ".p8"));
        try { recordedKey.ImportPkcs8PrivateKey(fixture, out _); }
        finally { CryptographicOperations.ZeroMemory(fixture); }

        using X509Certificate2 stranger = PublicCertificate(strangerKey, time.GetUtcNow());
        using X509Certificate2 known = PublicCertificate(recordedKey, time.GetUtcNow());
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

    private static X509Certificate2 PublicCertificate(ECDsa key, DateTimeOffset now)
    {
        using var leaf = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = new X500DistinguishedName("CN=Test device");
        var request = new CertificateRequest(name, leaf, HashAlgorithmName.SHA256);
        return request.Create(name, X509SignatureGenerator.CreateForECDsa(key), now.AddMinutes(-5), now.AddDays(1), [1]);
    }

    [Fact]
    public void RefusalProofBurstsAreLimitedAcrossAddressesAndDevices()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var proofs = new IdentityProofBudget(time);
        IPAddress address = IPAddress.Parse("2001:db8:1::1");
        IPAddress samePeer = IPAddress.Parse("2001:db8:1::2");
        IPAddress otherPeer = IPAddress.Parse("2001:db8:2::1");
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
