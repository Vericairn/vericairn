// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <summary>Whether the draft records a judgment for which the runtime checks signer presence.</summary>
    internal static bool IsPresenceJudgment(RecordDraft draft) =>
        draft.Type is "decision" or "acceptance" or "review" or "document-review" or "operator-request-close" or RunStopRecord
        || draft.Type == "possibility" && CutRendering.IsCut(draft.Type, draft.Body, draft.Supersedes)
        || PinnedPause(draft)
        || draft.Type == "result" && draft.Body.ValueKind == JsonValueKind.Object
            && draft.Body.TryGetProperty("decision", out JsonElement decision) && decision.ValueKind == JsonValueKind.Object;

    private static bool PinnedPause(RecordDraft draft) =>
        ReviewedPause(draft) && BodyText(draft, "activeStatusHash") is not null;

    private Problem? RecordPresenceRefusal(EstateModel model, RecordDraft draft, string? signer)
    {
        if (!RequiresVerifiedPresence(model, draft, signer)) return null;
        return RequiresPersonAuthor(model, draft)
            ? PersonAuthorRefusal(draft, signer is null ? [] : [signer])
            : VerifiedPresenceRefusal(model, signer, draft.By);
    }

    private static bool RequiresPersonAuthor(EstateModel model, RecordDraft draft) =>
        draft.Type == "decision" && !GoalRules.IsPerson(model, draft.By);

    private static Problem PersonAuthorRefusal(RecordDraft draft, List<string> devices)
    {
        string author = devices.Count == 0 ? $"Principal {draft.By}" : $"Principal {draft.By} (devices {string.Join(", ", devices)})";
        return new("presence-required",
            $"{author} cannot sign this {draft.Type} under the presence rule. This {draft.Type} must be recorded by the person using their presence device. Nothing was written.", []);
    }

    private bool RequiresVerifiedPresence(EstateModel model, RecordDraft draft, string? signer)
    {
        if (!IsPresenceJudgment(draft)) return false;
        if (draft.Type == RunStopRecord || PinnedPause(draft)) return true;

        // Agents can accept ordinary work, review evidence and record assigned flow steps under their own authority.
        if (draft.Type != "decision" && !GoalRules.IsPerson(model, draft.By)) return false;

        // Phone keys and paired devices retain request access. A device-signed request cannot use that access to get a
        // judgment signed without presence. Local unattended custody keeps its existing policy unless the estate requires it.
        return EstateType.PresencePolicy(model) is "per-signature" or "per-action"
            || requestDevice.Value is { Closed: false } or { RequireUnattendedSigner: true } || PairedOrDeclared(model, signer);
    }

    private static bool PairedOrDeclared(EstateModel model, string? identity)
    {
        if (identity is null || !model.ById.TryGetValue(identity, out RecordEnvelope? record) || record.Type != "device") return false;
        RecordEnvelope device = model.Latest(record);
        RecordEnvelope initial = model.ById[model.Chain(device)[0]];
        return EstateModel.BodyString(device, "presence") == "declared" || DevicePresence.IsPhoneOrPaired(model, device, initial);
    }

    private bool IsVerifiedPresenceSigner(EstateModel model, string device, string principal) =>
        Standing(model, device) is { Admission: "admitted" } standing && standing.Principal == principal
        && ReportedPresence(model, model.Latest(model.ById[standing.Identity])) == "required";

    private Problem? VerifiedPresenceRefusal(EstateModel model, string? device, string principal) =>
        device is not null && IsVerifiedPresenceSigner(model, device, principal)
            ? null
            : PresenceRefused(PresenceSignerDetail(device, principal));

    private string PresenceSignerDetail(string? device, string principal) =>
        device is not null
            ? $"Device {device} has no verified per-signature presence requirement for principal {principal}."
            : requestDevice.Value is { Closed: false } request
                ? $"No signing device with verified presence is available for the request from device {request.Device}."
                : $"No signing device with verified presence is available for principal {principal}.";

    private static Problem PresenceRefused(string detail) =>
        new("presence-required", detail + " Review and sign with an admitted device that requires presence, such as a desktop presence device or a phone paired with verified presence. Nothing was written.", []);

    private Problem LocalPresenceRefusal(EstateModel model, RecordDraft draft, List<string> held)
    {
        if (RequiresPersonAuthor(model, draft)) return PersonAuthorRefusal(draft, held);
        if (requestDevice.Value is { RequireUnattendedSigner: true } request)
        {
            string local = held.Count == 0 ? "" : $" Held devices: {string.Join(", ", held)}.";
            return PresenceRefused($"Device {request.Device} requested a judgment over the local network, where the runtime cannot ask a local key for presence.{local}");
        }

        return PresenceRefused(held.Count == 0 ? PresenceSignerDetail(null, draft.By)
            : $"None of the admitted devices held for principal {draft.By} has verified per-signature presence ({string.Join(", ", held)}).");
    }

    private Problem? LocalRecordPresenceRefusal(EstateModel model, RecordDraft draft)
    {
        _ = ResolveSigner(model, draft, out _, out Problem? refusal);
        return refusal;
    }
}
