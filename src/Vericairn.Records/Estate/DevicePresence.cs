// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Estate;

internal static class DevicePresence
{
    // Read signed pairing evidence without requiring network access or the original runtime's local state.
    internal static string? Historical(EstateModel model, RecordEnvelope device) =>
        Reported(model, device, model.AndroidAttestation ?? AndroidKeyAttestation.Historical);

    internal static string? Reported(EstateModel model, RecordEnvelope device, AndroidKeyAttestation verifier)
    {
        string? presence = EstateModel.BodyString(device, "presence");
        if (presence != "required") return presence;
        string? custody = EstateModel.BodyString(device, "custody");
        string? platform = EstateModel.BodyString(device, "platform");
        RecordEnvelope initial = model.ById[model.Chain(device)[0]];
        if (custody == DeviceKeyStores.AndroidKeystoreKind && platform == "android"
            && EstateModel.BodyString(device, "presenceVerification") == DeviceRecords.AndroidKeyAttestation
            && EstateModel.BodyString(device, "publicKey") is { } key
            && HasVerifiedAndroidPresence(model, initial, key, verifier)) return "required";

        // Earlier phone pairings were declarations. A rotation retains the original device identity. Before 0.9.5 a pairing
        // took any stated custody on the device's word, and from 0.9.5 only verified Android attestation records required, so a
        // device a pairing admitted is declared. The note only lowers what a device reports; it never raises it.
        return IsPhoneOrPaired(model, device, initial) ? "declared" : presence;
    }

    internal static bool IsPhoneOrPaired(EstateModel model, RecordEnvelope device, RecordEnvelope initial) =>
        IsPhone(device) || IsPhone(initial) || WasPaired(model, initial);

    private static bool WasPaired(EstateModel model, RecordEnvelope initial) => model.About(initial.Id, "admission").Any(admission =>
        EstateModel.BodyString(admission, "note")?.StartsWith(DeviceRecords.PairingAdmissionNote, StringComparison.Ordinal) == true
        && SignatureChecks.Counts(model, admission));

    private static bool IsPhone(RecordEnvelope device) => EstateModel.BodyString(device, "platform") is "android" or "ios"
        || EstateModel.BodyString(device, "custody") is DeviceKeyStores.AndroidKeystoreKind or DeviceKeyStores.IosSecureEnclaveKind;

    internal static bool TryRecordedAndroidEvidence(EstateModel model, RecordEnvelope initial, RecordEnvelope admission, out JsonElement evidence)
    {
        evidence = default;
        return admission.Subject?.Hash == initial.ComputedHash && admission.Signatures.Count > 0 && admission.Format >= 2
            && admission.Supersedes is null && admission.AtTime >= initial.AtTime
            && EstateModel.BodyString(admission, "status") == "admitted"
            && admission.Body.TryGetProperty(AndroidAttestationEvidence.Field, out evidence) && evidence.ValueKind == JsonValueKind.Object
            && SignatureChecks.Counts(model, admission);
    }

    private static bool HasVerifiedAndroidPresence(EstateModel model, RecordEnvelope initial, string key, AndroidKeyAttestation verifier)
    {
        if (EstateModel.BodyString(initial, "publicKey") != key || EstateModel.BodyString(initial, "platform") != "android"
            || EstateModel.BodyString(initial, "custody") != DeviceKeyStores.AndroidKeystoreKind
            || EstateModel.BodyString(initial, "presence") != "required"
            || EstateModel.BodyString(initial, "presenceVerification") != DeviceRecords.AndroidKeyAttestation) return false;

        foreach (RecordEnvelope admission in model.About(initial.Id, "admission"))
        {
            if (!TryRecordedAndroidEvidence(model, initial, admission, out JsonElement evidence)
                || !evidence.TryGetProperty("certificates", out JsonElement certificates) || certificates.ValueKind != JsonValueKind.Array
                || certificates.GetArrayLength() is < 1 or > AndroidAttestationEvidence.MaxCertificates
                || !evidence.TryGetProperty("challenge", out JsonElement challenge) || challenge.ValueKind != JsonValueKind.String) continue;

            string[] supplied = certificates.EnumerateArray().Select(cert => cert.ValueKind == JsonValueKind.String ? cert.GetString()! : "").ToArray();
            // Certificate validity is judged at admission. Active runtime use also checks current Google status.
            // The classification is pinned by the exact device record and its signed admission, so a new release's
            // signer or patch policy cannot change the standing of an earlier enrollment.
            AndroidAttestationEvidence? verified = verifier.Verify(supplied, challenge.GetString()!, key, admission.AtTime);
            if (verified is not null && JsonElement.DeepEquals(evidence,
                (verified with { DevelopmentBuild = DeviceRecords.IsDevelopmentBuild(initial.Body) }).ToElement())) return true;
        }

        return false;
    }
}
