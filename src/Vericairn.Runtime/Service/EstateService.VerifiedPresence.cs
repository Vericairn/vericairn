// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static bool IsPresenceJudgment(RecordDraft draft) =>
        draft.Type is "decision" or "acceptance" or "review" or "document-review" or "operator-request-close" or RunStopRecord
        || ReviewedPause(draft)
        || draft.Type == "result" && draft.Body.ValueKind == JsonValueKind.Object
            && draft.Body.TryGetProperty("decision", out JsonElement decision) && decision.ValueKind == JsonValueKind.Object;

    private Problem? RecordPresenceRefusal(EstateModel model, RecordDraft draft, string? signer)
    {
        if (!IsPresenceJudgment(draft)) return null;
        if (draft.Type == RunStopRecord || ReviewedPause(draft) && BodyText(draft, "activeStatusHash") is not null)
            return VerifiedPresenceRefusal(model, signer, draft.By);

        // An agent may hold authority to accept ordinary work and can review evidence without acting for a person.
        if (draft.Type != "decision" && !GoalRules.IsPerson(model, draft.By)) return null;

        // Phone keys and paired devices retain request access. A device-signed request cannot use that access to get a
        // judgment signed without presence. Local unattended custody keeps its existing policy unless the estate requires it.
        return EstateType.PresencePolicy(model) is "per-signature" or "per-action"
            || requestDevice.Value is { Closed: false } || PairedOrDeclared(model, signer)
            ? VerifiedPresenceRefusal(model, signer, draft.By)
            : null;
    }

    private static bool PairedOrDeclared(EstateModel model, string? identity)
    {
        if (identity is null || !model.ById.TryGetValue(identity, out RecordEnvelope? record) || record.Type != "device") return false;
        RecordEnvelope device = model.Latest(record);
        RecordEnvelope initial = model.ById[model.Chain(device)[0]];
        return EstateModel.BodyString(device, "presence") == "declared" || IsPhone(device) || IsPhone(initial) || WasPaired(model, initial);
    }

    private Problem? VerifiedPresenceRefusal(EstateModel model, string? device, string principal)
    {
        if (device is not null && Standing(model, device) is { Admission: "admitted" } standing && standing.Principal == principal
            && ReportedPresence(model, model.Latest(model.ById[standing.Identity])) == "required")
            return null;

        string signer = device is not null
            ? $"Device {device} has no verified per-signature presence requirement for principal {principal}."
            : requestDevice.Value is { Closed: false } request
                ? $"No signing device with verified presence is available for the request from device {request.Device}."
                : $"No signing device with verified presence is available for principal {principal}.";
        return new("presence-required", signer + " Review and sign with an admitted device that requires presence, such as a desktop presence device or a phone paired with verified presence. Nothing was written.", []);
    }

    private Problem? LocalRecordPresenceRefusal(EstateModel model, RecordDraft draft)
    {
        _ = ResolveSigner(model, draft, out var signer);
        return RecordPresenceRefusal(model, draft, signer?.DeviceId);
    }
}
