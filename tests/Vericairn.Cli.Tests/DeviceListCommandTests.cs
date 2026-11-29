// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class DeviceListCommandTests
{
    [Fact]
    public void DevicesListNamesTheDevelopmentSigningKeyOnTheEnrolledDevice()
    {
        using var fixture = new HistoryFixture();
        string device = AddDevelopmentEnrollment(fixture);

        string[] lines = CliHarness.Ok("--estate", fixture.Root, "devices", "list").Out.Split('\n');
        string phone = Assert.Single(lines, line => line.StartsWith(device + " ", StringComparison.Ordinal));
        Assert.Contains("  development signing key  ", phone, StringComparison.Ordinal);
        Assert.Single(lines, line => line.Contains("development signing key", StringComparison.Ordinal));
    }

    [Fact]
    public void DevicesListJsonMarksTheDevelopmentEnrollmentAndOmitsTheFieldForOtherDevices()
    {
        using var fixture = new HistoryFixture();
        string device = AddDevelopmentEnrollment(fixture);

        JsonElement devices = CliHarness.Ok("--estate", fixture.Root, "devices", "list", "--json").Json;
        JsonElement phone = Assert.Single(devices.EnumerateArray(), row => row.GetProperty("id").GetString() == device);
        Assert.True(phone.GetProperty("developmentBuild").GetBoolean());
        JsonElement operatorDevice = Assert.Single(devices.EnumerateArray(), row => row.GetProperty("id").GetString() == fixture.OperatorDevice.Id);
        Assert.False(operatorDevice.TryGetProperty("developmentBuild", out _));
    }

    private static string AddDevelopmentEnrollment(HistoryFixture fixture)
    {
        TestEstate estate = fixture.Estate;
        string id = Ulid.NewUlid(estate.Clock.AddSeconds(1)).Value;
        using ECDsa phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        JsonObject body = DeviceRecords.Body(estate.OperatorId, "Android presence key", "android", DeviceKeyStores.AndroidKeystoreKind,
            RecordSigning.EncodePublicKey(phoneKey.ExportSubjectPublicKeyInfo()), ["local-network"], estate.RecordFormat, "required");
        body["presenceVerification"] = DeviceRecords.AndroidKeyAttestation;
        body["developmentBuild"] = true;
        RecordEnvelope device = estate.Add("device", estate.OperatorId, body.ToJsonString(), id: id, signer: new KeySigner(phoneKey, id));

        // The input to the command is the signed enrollment left by pairing. Certificate trust is exercised by the pairing tests.
        byte[] certificate = [1];
        var evidence = new AndroidAttestationEvidence([Base64Url.EncodeToString(certificate)], ContentHash.Sha256(certificate),
            Base64Url.EncodeToString(new byte[32]), "trusted-environment", "trusted-environment", 1, true, "verified",
            AndroidAttestationEvidence.RemotePackage, 1, [AndroidAttestationApplication.DevelopmentSignerSha256], 130000, 202610, null, null)
        {
            DevelopmentBuild = true,
        };
        var admission = new JsonObject
        {
            ["principal"] = estate.OperatorId,
            ["status"] = "admitted",
            ["note"] = DeviceRecords.PairingAdmissionNote + "issued by the fixture.",
            [AndroidAttestationEvidence.Field] = JsonNode.Parse(evidence.ToElement().GetRawText()),
        };
        estate.Add("admission", estate.OperatorId, admission.ToJsonString(), subject: device.Reference, signer: fixture.OperatorSigner);
        return id;
    }
}
