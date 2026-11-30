// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Tests;

/// <summary>
/// A phone's device key, held by its Secure Enclave or Android Keystore, is recorded as such. Its request key states presence none;
/// from 0.9.0 (REMOTE-11) its presence key, made in the same custody with user presence or per-use authentication, states presence
/// required, which only a person's device may.
/// </summary>
public sealed class PhoneCustodyTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vericairn-phone-custody-").FullName;

    // Only a person's phone presence key claims presence.
    [Trait("Journey", "J135")]
    [Theory]
    [InlineData("ios", DeviceKeyStores.IosSecureEnclaveKind)]
    [InlineData("android", DeviceKeyStores.AndroidKeystoreKind)]
    public void APhoneDeviceRecordsItsKeystoreAndClaimsPresenceOnlyForAPersonsPresenceKey(string platform, string custody)
    {
        using var estate = new TestEstate(recordFormat: 2);
        RecordEnvelope phone = Device(estate, platform, custody, "none");
        RecordEnvelope presence = Device(estate, platform, custody, "required");
        RecordEnvelope agent = Device(estate, platform, custody, "required", estate.BuilderId);
        List<Finding> findings = estate.Load().Findings.ToList();
        Assert.DoesNotContain(findings, f => f.Severity == Severity.Error && f.Location.StartsWith(phone.ExpectedPath, StringComparison.Ordinal));
        Assert.DoesNotContain(findings, f => f.Severity == Severity.Error && f.Location.StartsWith(presence.ExpectedPath, StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Code == "device.presence" && f.Location == agent.ExpectedPath);
        Assert.Contains(custody, DeviceKeyStores.PresenceKinds);
        Assert.DoesNotContain("file-owner-only", DeviceKeyStores.PresenceKinds);

        // Format 1 knows neither.
        using var early = new TestEstate();
        RecordEnvelope old = Device(early, platform, custody, null);
        Assert.Contains(early.Load().Findings, f => f.Code == "body.enum" && f.Location == old.ExpectedPath + "#body.custody");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, null)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AndroidDevelopmentBuildMarkerMatchesTheInitialAdmission(bool markDevice, bool? markEvidence)
    {
        using var fixture = new HistoryFixture();
        TestEstate estate = fixture.Estate;
        RecordEnvelope device = Device(estate, "android", DeviceKeyStores.AndroidKeystoreKind, "required", verified: true, developmentBuild: markDevice);
        byte[] standIn = [1];
        var evidence = new AndroidAttestationEvidence([Base64Url.EncodeToString(standIn)], ContentHash.Sha256(standIn), Base64Url.EncodeToString(new byte[32]),
            "trusted-environment", "trusted-environment", 1, true, "verified", AndroidAttestationEvidence.RemotePackage, 1, [ContentHash.Sha256(standIn)],
            130000, 202610, null, null);
        JsonObject attestation = JsonNode.Parse(evidence.ToElement().GetRawText())!.AsObject();
        if (markEvidence is bool marker) attestation["developmentBuild"] = marker;
        var body = new JsonObject
        {
            ["principal"] = estate.OperatorId,
            ["status"] = "admitted",
            ["note"] = "Attested in a fixture for record validation.",
            [AndroidAttestationEvidence.Field] = attestation,
        };
        RecordEnvelope admission = estate.Add("admission", estate.OperatorId, body.ToJsonString(), device.Reference, signer: fixture.OperatorSigner);

        List<Finding> findings = estate.Load().Findings.ToList();
        if (markEvidence is not false && markDevice == (markEvidence == true))
            Assert.DoesNotContain(findings, f => f.Severity == Severity.Error && f.Location.StartsWith(admission.ExpectedPath, StringComparison.Ordinal));
        else
            Assert.Contains(findings, f => f.Code == "admission.attestation-development-build"
                && f.Location.StartsWith(admission.ExpectedPath, StringComparison.Ordinal)
                && f.Message.Contains("development signing key", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, f => f.Severity == Severity.Error && f.Location.StartsWith(device.ExpectedPath, StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnattestedAndroidDeviceCannotClaimTheDevelopmentBuildMarker()
    {
        using var estate = new TestEstate(recordFormat: 2);
        RecordEnvelope device = Device(estate, "android", DeviceKeyStores.AndroidKeystoreKind, "required", developmentBuild: true);

        Assert.Contains(estate.Load().Findings, f => f.Code == "device.development-build"
            && f.Location.StartsWith(device.ExpectedPath, StringComparison.Ordinal)
            && f.Message.Contains("development signing key", StringComparison.Ordinal));
    }

    [Fact]
    public void ADeviceRevisionKeepsTheDevelopmentBuildMarkerForTheSameKey()
    {
        using var estate = new TestEstate(recordFormat: 2);
        RecordEnvelope device = Device(estate, "android", DeviceKeyStores.AndroidKeystoreKind, "required", verified: true, developmentBuild: true);
        JsonObject body = JsonNode.Parse(device.Body.GetRawText())!.AsObject();
        body["name"] = "Renamed phone";
        body.Remove("developmentBuild");
        RecordEnvelope rename = estate.Add("device", estate.OperatorId, body.ToJsonString(), supersedes: device.Id, signer: new StoreSigner(new FileKeyStore(home), device.Id));

        Assert.Contains(estate.Load().Findings, f => f.Code == "device.development-build"
            && f.Location.StartsWith(rename.ExpectedPath, StringComparison.Ordinal)
            && f.Message.Contains("development signing key", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePlatformsPointAndDerSignatureBecomeTheDeviceKeyContractsEncodings()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECParameters parameters = key.ExportParameters(false);
        byte[] point = [0x04, .. parameters.Q.X!, .. parameters.Q.Y!];
        Assert.Equal(key.ExportSubjectPublicKeyInfo(), PhoneKeyEncoding.SubjectPublicKeyInfo(point));

        for (int i = 0; i < 64; i++)
        {
            byte[] digest = SHA256.HashData(BitConverter.GetBytes(i));
            byte[] der = key.SignHash(digest, DSASignatureFormat.Rfc3279DerSequence);
            byte[] p1363 = PhoneKeyEncoding.P1363FromDer(der);
            Assert.Equal(64, p1363.Length);
            Assert.True(key.VerifyHash(digest, p1363, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }

        Assert.Throws<ArgumentException>(() => PhoneKeyEncoding.SubjectPublicKeyInfo(point.AsSpan(1)));
        Assert.ThrowsAny<Exception>(() => PhoneKeyEncoding.P1363FromDer([0x30, 0x03, 0x02, 0x01, 0x01]));
    }

    public void Dispose() => Directory.Delete(home, recursive: true);

    private RecordEnvelope Device(TestEstate estate, string platform, string custody, string? presence, string? principal = null,
        bool verified = false, bool developmentBuild = false)
    {
        var store = new FileKeyStore(home);
        string id = Ulid.NewUlid(estate.Clock.AddSeconds(1)).Value;
        string publicKey = RecordSigning.EncodePublicKey(store.Create(id));
        string extra = presence is null ? "" : $$""","presence":"{{presence}}","purpose":"signing" """;
        if (verified) extra += ",\"presenceVerification\":\"android-key-attestation\"";
        if (developmentBuild) extra += ""","developmentBuild":true""";
        string owner = principal ?? estate.OperatorId;
        return estate.Add("device", estate.OperatorId, $$"""{"principal":"{{owner}}","name":"Phone","platform":"{{platform}}","custody":"{{custody}}","algorithm":"ecdsa-p256-sha256","publicKey":"{{publicKey}}","profiles":["local-network"]{{extra}}}""", id: id, signer: new StoreSigner(store, id));
    }
}
