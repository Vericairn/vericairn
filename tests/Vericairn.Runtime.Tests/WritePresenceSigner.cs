// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>A test phone or desktop signer, optionally held by the runtime in an estate with a presence policy.</summary>
public sealed class WritePresenceSigner : IDisposable
{
    private static readonly string[] Profiles = ["local-network"];
    private readonly EstateService service;
    private readonly IReadOnlyList<IDeviceKeyStore>? originalStores;
    private readonly MemoryKey store;
    private readonly SyntheticAndroidAttestation? attestation;

    public WritePresenceSigner(TestEstate estate, EstateService service, string presence, string? charterPresence = "per-signature",
        bool holdKey = true, bool standInAndroidTrust = false, string? desktopPrincipal = null)
    {
        if (presence == "required" && !standInAndroidTrust) SyntheticAndroidAttestation.RequireNativeTrust();
        this.service = service;
        originalStores = service.KeyStores;
        if (charterPresence is not null)
        {
            JsonObject charter = JsonNode.Parse(estate.Estate.Body.GetRawText())!.AsObject();
            charter["policies"]!["presence"] = charterPresence;
            estate.Add("estate", estate.OperatorId, charter.ToJsonString(), supersedes: estate.Estate.Id);
        }

        using var localAuthority = new MemoryKey(Ulid.NewUlid().Value, "file-owner-only");
        if (SignatureChecks.FirstAuthority(estate.Load(), estate.OperatorId) is null)
        {
            var authorityBody = DeviceRecords.Body(estate.OperatorId, "Test administrator", "other", localAuthority.Kind,
                EncodeKey(localAuthority), Profiles, estate.RecordFormat, "none");
            estate.Add("device", estate.OperatorId, authorityBody.ToJsonString(), id: localAuthority.Identity,
                signer: new StoreSigner(localAuthority, localAuthority.Identity));
            service.KeyStores = [localAuthority];
            WriteOutcome admission = service.DeviceAdmit(new(localAuthority.Identity, estate.OperatorId, "Test first authority."));
            Assert.True(admission.Ok, admission.Problem?.Message);
        }
        if (presence == "desktop")
        {
            string principal = desktopPrincipal ?? estate.OperatorId;
            store = new MemoryKey(Ulid.NewUlid().Value, "macos-secure-enclave");
            PublicKey = EncodeKey(store);
            var desktop = DeviceRecords.Body(principal, "Test desktop", "macos", store.Kind,
                PublicKey, Profiles, estate.RecordFormat, "required");
            estate.Add("device", principal, desktop.ToJsonString(), id: Device, signer: new StoreSigner(store, Device));
            WriteOutcome admission = service.DeviceAdmit(new(Device, estate.OperatorId, "Enrolled at the desk by the test operator."));
            Assert.True(admission.Ok, admission.Problem?.Message);
            Select("required", holdKey);
            return;
        }

        (PairingAuthority? issuer, string? refusal) = service.PairingIssuer(estate.OperatorId, estate.OperatorId, Profiles);
        Assert.True(issuer is not null, refusal);
        PairingPlan plan = service.PairingPlan(estate.OperatorId);
        string platform = presence == "declared" ? "ios" : "android";
        string custody = presence == "declared" ? DeviceKeyStores.IosSecureEnclaveKind : DeviceKeyStores.AndroidKeystoreKind;
        store = new MemoryKey(plan.Record, custody);
        PublicKey = EncodeKey(store);

        IReadOnlyList<string>? certificates = null;
        if (presence == "required")
        {
            attestation = new SyntheticAndroidAttestation();
            service.PairingAttestation = standInAndroidTrust ? attestation.VerifierWithChainTrustStandIn() : attestation.Verifier();
            certificates = attestation.Issue(store.PublicKey(store.Identity)!, Base64Url.DecodeFromChars(plan.RuntimeNonce));
        }
        var device = new PairingDevice("Test phone", platform, custody, PublicKey, presence) { AndroidAttestation = certificates };
        JsonObject body = DeviceRecords.Body(plan.Principal, device.Name, platform, custody, PublicKey, Profiles, plan.Format, presence);
        if (certificates is not null) body["presenceVerification"] = DeviceRecords.AndroidKeyAttestation;
        string hash = DeviceRecords.Hash(DeviceRecords.Draft(plan.Principal, plan.Record,
            DateTimeOffset.Parse(plan.At, CultureInfo.InvariantCulture), plan.Format, body));
        (WriteOutcome written, WriteOutcome? admitted) = service.PairDevice(plan, Profiles, device, Sign(RecordSigning.Digest(hash)), issuer!, "Test phone pairing.");
        Assert.True(written.Ok, PairingFailure(written));
        Assert.True(admitted?.Ok, PairingFailure(admitted));
        Select(presence, holdKey);
    }

    private static string? PairingFailure(WriteOutcome? outcome) => outcome?.Problem is { } problem
        ? string.Join('\n', new[] { problem.Message }.Concat(problem.Findings.Select(finding => $"{finding.Code} {finding.Location}: {finding.Message}")))
        : null;

    private void Select(string presence, bool holdKey)
    {
        Assert.Equal(presence, Assert.Single(service.Devices(), row => row.Id == Device).Presence);
        service.KeyStores = holdKey ? [store] : originalStores;
        store.Signatures = 0;
    }

    public string Device => store.Identity;
    public string PublicKey { get; }
    public int Signatures => store.Signatures;
    public Action? BeforeSign { set => store.BeforeSign = value; }

    public string Sign(ReadOnlySpan<byte> digest) => Base64Url.EncodeToString(store.Sign(Device, digest));

    public void Dispose()
    {
        service.KeyStores = originalStores;
        store.Dispose();
        attestation?.Dispose();
    }

    private static string EncodeKey(MemoryKey key) => RecordSigning.EncodePublicKey(key.PublicKey(key.Identity)!);

    private sealed class MemoryKey(string identity, string custody) : IDeviceKeyStore, IDisposable
    {
        private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string Identity => identity;
        public string Kind => custody;
        public int Signatures { get; set; }
        public Action? BeforeSign { get; set; }
        public bool Has(string deviceId) => deviceId == identity;
        public byte[]? PublicKey(string deviceId) => Has(deviceId) ? key.ExportSubjectPublicKeyInfo() : null;
        public byte[] Sign(string deviceId, ReadOnlySpan<byte> digest)
        {
            Assert.True(Has(deviceId));
            BeforeSign?.Invoke();
            Signatures++;
            return key.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        public byte[] Create(string deviceId) => throw new NotSupportedException();
        public void Remove(string deviceId) => throw new NotSupportedException();
        public void Promote(string keyId, string deviceId) => throw new NotSupportedException();
        public void Dispose() => key.Dispose();
    }
}
