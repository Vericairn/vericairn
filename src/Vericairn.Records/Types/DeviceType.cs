// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Types;

/// <summary>A device that holds a signing key for a principal; signed by that key to prove possession.</summary>
public sealed class DeviceType : IRecordType
{
    /// <summary>Connectivity profiles a device may be permitted.</summary>
    public static readonly ImmutableArray<string> Profiles = ["embedded", "local-socket", "loopback", "local-network", "relay", "token"];

    /// <summary>Platforms.</summary>
    public static readonly ImmutableArray<string> Platforms = ["windows", "linux", "macos", "ios", "android", "other"];

    /// <summary>Whether each signature needs the owner's presence, from record format 2.</summary>
    public static readonly ImmutableArray<string> Presences = ["required", "declared", "none"];

    /// <summary>Ordinary signing, the operator's offline recovery, or a launched agent's run device (format 3).</summary>
    public static readonly ImmutableArray<string> Purposes = ["signing", "recovery", "run"];

    /// <inheritdoc />
    public string Name => "device";

    /// <inheritdoc />
    public string Summary => "A device holding a signing key for a principal: platform, custody strength, public key and permitted connectivity profiles. Signed by its own key to prove possession; admitted separately.";

    /// <inheritdoc />
    public string? SubjectType => null;

    /// <inheritdoc />
    public bool SubjectHashRequired => false;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("principal", "ulid", true, "The principal the device acts for."),
        new("name", "string", true, "Descriptive name, never a machine path."),
        new("platform", string.Join('|', Platforms), true, "Operating system family."),
        new("custody", string.Join('|', DeviceKeyStores.Format2Kinds), true, "How the private key is held; recorded strength, never assumed. From record format 2, macos-secure-enclave, offline for a recovery device's exported key, and from 0.9.0 a phone's ios-secure-enclave or android-keystore."),
        new("algorithm", RecordSigning.Algorithm, true, "Signature algorithm."),
        new("publicKey", "string", true, "Base64url SubjectPublicKeyInfo of the P-256 public key."),
        new("profiles", "string[]", true, "Permitted connectivity profiles: embedded, local-socket, loopback, local-network, relay, token (from record format 3)."),
        new("presence", string.Join('|', Presences), true, "Whether each signature needs the owner's presence, or the device only declared that it does. Required or declared only for a person's device.", 2),
        new("presenceVerification", DeviceRecords.AndroidKeyAttestation, false, "How the runtime verified that a paired presence key requires per-use hardware authentication.", 2),
        new(DeviceRecords.DevelopmentBuildField, "boolean", false, "True for an attested Android presence key enrolled by a Remote build signed with the allowed development certificate. Omitted otherwise.", 2),
        new("purpose", string.Join('|', Purposes), true, "Signing for ordinary work, recovery for the operator's offline recovery device, or run for an agent run device (format 3).", 2),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        string? principal = body.Ulid("principal", true);
        body.Text("name", true, 200);
        string? platform = body.Enum("platform", true, Platforms);
        string? custody = body.Enum("custody", true, context.Format >= 2 ? DeviceKeyStores.Format2Kinds : DeviceKeyStores.Kinds);
        body.Enum("algorithm", true, RecordSigning.Algorithm);
        string? publicKey = body.Text("publicKey", true, 400);
        IReadOnlyList<string>? profiles = body.StringArray("profiles", true, allowEmpty: false, maxItemLength: 50);
        string? presence = body.Since(2, "presence") ? body.Enum("presence", true, Presences) : null;
        string? presenceVerification = body.Since(2, "presenceVerification") ? body.Enum("presenceVerification", false, DeviceRecords.AndroidKeyAttestation) : null;
        bool? developmentBuild = body.Since(2, DeviceRecords.DevelopmentBuildField) ? body.Flag(DeviceRecords.DevelopmentBuildField, false) : null;
        string? purpose = body.Since(2, "purpose") ? body.Enum("purpose", true, context.Format >= 3 ? Purposes : ["signing", "recovery"]) : null;
        body.NoOtherKeys();
        if (publicKey is not null && !RecordSigning.IsPublicKey(publicKey))
        {
            body.Error("device.public-key", "publicKey", "Not a base64url P-256 SubjectPublicKeyInfo.");
        }

        foreach (string profile in (profiles ?? []).Where(p => Profiles.IndexOf(p) < 0))
        {
            body.Error("body.enum", "profiles", $"Unknown profile '{profile}'. Known: {string.Join(", ", Profiles)}.");
        }

        bool token = profiles?.Contains("token", StringComparer.Ordinal) == true;
        if (token && (context.Format < 3 || profiles!.Count != 1 || presence != "none" || purpose != "signing"))
        {
            body.Error("device.token-profile", "profiles", "A token device requires record format 3, unattended signing and the token profile alone.");
        }

        if (principal is null)
        {
            return;
        }

        RecordEnvelope? owner = context.Principal(principal);
        if (owner is null)
        {
            context.Error("device.principal", $"Principal {principal} has no principal record.");
        }

        if (token && owner is not null && EstateModel.BodyString(owner, "kind") is not ("agent" or "service"))
        {
            context.Error("device.token-profile", "A token device belongs to an agent or a service.");
        }

        // Custody never claims presence it cannot enforce, and an agent's or a service's device signs unattended.
        if (presence is "required" or "declared" && custody is not null && DeviceKeyStores.PresenceKinds.IndexOf(custody) < 0)
        {
            context.BodyError("device.presence", $"{custody} custody cannot enforce its owner's presence, so the device cannot claim it.");
        }

        if (presence is "required" or "declared" && owner is not null && EstateModel.BodyString(owner, "kind") != "human")
        {
            context.Error("device.presence", "An agent's or a service's device signs unattended and never claims presence.");
        }

        if (purpose == "run" && (owner is null || EstateModel.BodyString(owner, "kind") != "agent"))
        {
            context.Error("device.purpose", "A run device belongs to an agent.");
        }

        if (purpose == "run" && (profiles ?? []).Any(profile => profile is not ("embedded" or "local-socket")))
        {
            context.Error("device.purpose", "A run device has only embedded or local-socket profiles.");
        }

        if (presenceVerification is not null && (presence != "required" || platform != "android" || custody != DeviceKeyStores.AndroidKeystoreKind))
        {
            context.Error("device.presence-verification", "Android key attestation describes an Android Keystore device requiring presence.");
        }

        if (developmentBuild == false || (developmentBuild == true && presenceVerification is null))
        {
            body.Error("device.development-build", DeviceRecords.DevelopmentBuildField, "Use true to mark an attested Android presence key enrolled with the development signing key. Omit the field otherwise.");
        }

        if (purpose == "recovery" && !context.HasRole(principal, Roles.Operator))
        {
            context.Error("device.purpose", "A recovery device belongs to an operator.");
        }

        // A recovery device's key left the machine that made it, so its custody is offline; no other device's key is.
        if (purpose is not null && custody is not null && (purpose == "recovery") != (custody == DeviceKeyStores.OfflineKind))
        {
            context.BodyError("device.recovery", "A recovery device's key is kept offline (custody 'offline'), and only a recovery device's is.");
        }

        if (context.Record.By != principal && !context.HasRole(context.Record.By, Roles.Operator) && !context.HasScope(context.Record.By, Scopes.Administer))
        {
            context.Error("device.author", "A device record is authored by its principal, by the operator, or under the 'administer' scope.");
        }

        RecordEnvelope? previous = context.Record.Supersedes is null ? null : context.Find(context.Record.Supersedes);
        bool revision = previous is not null && previous.Type == Name;
        if (revision && token != (previous!.Body.TryGetProperty("profiles", out var oldProfiles)
            && oldProfiles.ValueKind == JsonValueKind.Array && oldProfiles.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.String && p.GetString() == "token")))
        {
            context.Error("device.token-profile", "A device revision keeps its token profile; a different profile needs a different device.");
        }

        bool keyChanged = revision && EstateModel.BodyString(previous!, "publicKey") != publicKey;
        if (context.Format >= 2 && revision)
        {
            // From format 2 a device keeps its identity, its first record, across renames and rotations: a revision is signed in the
            // identity's name, and a new key is signed both by the previous key (continuity) and by the new one (possession).
            string identity = context.Model.Chain(previous!)[0];
            int named = context.Record.Signatures.Count(s => s.Device == identity);
            if (named == 0)
            {
                context.Error("device.unsigned", $"A device revision is signed by the device itself, in the name of its identity {identity}.");
            }
            else if (keyChanged && named < 2)
            {
                context.Error("device.rotation", "A new key is signed both by the device's previous key and by the new one.");
            }

            if (keyChanged && presenceVerification is not null)
            {
                context.Error("device.presence-verification", "Pair a new device to verify a new Android presence key.");
            }

            bool expectedDevelopmentBuild = !keyChanged && DeviceRecords.IsDevelopmentBuild(previous!.Body);
            if ((developmentBuild == true) != expectedDevelopmentBuild)
            {
                context.Error("device.development-build", "Keep the development signing key marker with the verified key and omit it on rotation.");
            }

            if (!keyChanged && (EstateModel.BodyString(previous!, "custody") != custody || (EstateModel.BodyString(previous!, "presence") ?? "none") != presence
                || EstateModel.BodyString(previous!, "presenceVerification") != presenceVerification))
            {
                context.Error("device.custody", "A device's custody, presence and verification change only with its key, by a rotation.");
            }
        }
        else
        {
            if (!context.Record.Signatures.Any(s => s.Device == context.Record.Id))
            {
                context.Error("device.unsigned", "A device record is signed by its own key to prove possession.");
            }

            if (keyChanged)
            {
                context.Error("device.key-change", "A device revision keeps its public key; a new key is a new device, or a rotation from record format 2.");
            }
        }

        if (previous is not null && previous.Type == Name && (EstateModel.BodyString(previous, "principal") != principal || (context.Format >= 2 && (EstateModel.BodyString(previous, "purpose") ?? "signing") != purpose)))
        {
            context.Error("device.identity", "A device revision keeps its principal and its purpose; a different one is a different device.");
        }
    }
}
