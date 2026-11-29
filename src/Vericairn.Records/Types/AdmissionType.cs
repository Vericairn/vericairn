// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Types;

/// <summary>Admits a principal's device to author records in this estate, or revokes that admission.</summary>
public sealed class AdmissionType : IRecordType
{
    /// <inheritdoc />
    public string Name => "admission";

    /// <inheritdoc />
    public string Summary => "Admits a principal's device to author records in this estate (status admitted), or revokes it (a superseding record with status revoked and revokedAt). Authored by the operator or under the 'administer' scope; obtaining a clone grants nothing.";

    /// <inheritdoc />
    public string? SubjectType => "device";

    /// <inheritdoc />
    public bool SubjectHashRequired => true;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("principal", "ulid", true, "The device's principal, repeated for clarity; must match the device record."),
        new("status", "admitted|revoked", true, "admitted, or revoked by a superseding record."),
        new("note", "string", true, "Why."),
        new("revokedAt", FieldKinds.Timestamp, false, "When the admission ended; required when revoked; records signed by the device at or after this time are invalid."),
        new(AndroidAttestationEvidence.Field, "object", false, "Runtime-verified Android hardware presence evidence for the exact first device record named by this admission. Includes developmentBuild: true for evidence from the allowed development certificate.", 2),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        string? principal = body.Ulid("principal", true);
        string? status = body.Enum("status", true, "admitted", "revoked");
        body.Text("note", true, 2000);
        string? revokedAt = body.Timestamp("revokedAt", status == "revoked");
        BodyReader? attestation = body.Since(2, AndroidAttestationEvidence.Field) ? body.Nested(AndroidAttestationEvidence.Field, false) : null;
        body.NoOtherKeys();
        if (status == "admitted" && revokedAt is not null)
        {
            body.Error("admission.revoked-at", "revokedAt", "An admitted device has no revokedAt.");
        }

        if (context.Principal(context.Record.By) is null)
        {
            context.Error("admission.author", $"Admitting principal {context.Record.By} has no principal record.");
        }
        else if (!context.HasRole(context.Record.By, Roles.Operator) && !context.HasScope(context.Record.By, Scopes.Administer))
        {
            context.Error("admission.author", "Devices are admitted by the operator or under the 'administer' scope.");
        }

        RecordEnvelope? device = context.Record.Subject is null ? null : context.Find(context.Record.Subject.Id);
        if (device is not null && device.Type == "device" && principal is not null && EstateModel.BodyString(device, "principal") != principal)
        {
            context.Error("admission.principal", "The admission's principal must be the device's principal.");
        }

        if (attestation is not null)
        {
            bool developmentBuild = AndroidAttestationEvidence.Validate(attestation);
            // The device record a pairing writes in the same batch is not yet in the model the early check reads (FIX-158), so the
            // device's own fields are judged in the full judgment; the admission's own fields are judged in both.
            bool judgeDevice = !context.CheckingBody || device is not null;
            if (status != "admitted" || context.Record.Supersedes is not null || judgeDevice && (device is not { Type: "device", Supersedes: null }
                || EstateModel.BodyString(device, "platform") != "android"
                || EstateModel.BodyString(device, "custody") != DeviceKeyStores.AndroidKeystoreKind
                || EstateModel.BodyString(device, "presence") != "required"
                || EstateModel.BodyString(device, "presenceVerification") != DeviceRecords.AndroidKeyAttestation))
                body.Error("admission.attestation-device", AndroidAttestationEvidence.Field, "Android attestation belongs on an initial admission of the original Android presence device record.");

            if (device is { Type: "device" } && developmentBuild != DeviceRecords.IsDevelopmentBuild(device.Body))
                attestation.RelationshipError("admission.attestation-development-build", DeviceRecords.DevelopmentBuildField, "The development signing key marker must match the attested device record.");
        }

        if (status == "revoked" && context.Record.Supersedes is null)
        {
            context.BodyError("admission.revoke", "A revocation supersedes the admission it ends.");
        }
    }
}
