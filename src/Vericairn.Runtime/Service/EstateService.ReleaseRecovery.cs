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
    private bool ReleaseRecoveryOperator(EstateModel model, string by, bool dispatch)
    {
        if (model.CurrentEstate is not { } estate || EstateModel.BodyString(estate, "operator") != by
            || !GoalRules.IsPerson(model, by) || !model.HasRole(by, Roles.Operator)
            || dispatch && session.IsReadOnly || McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null)
            return false;

        return requestDevice.Value is not { Closed: false } device
            || !dispatch && RequestDeviceRefusal(model) is null && Standing(model, device.Device)?.Principal == by;
    }

    private (JsonElement? Rendering, Problem? Problem) RenderReleaseRecovery(EstateModel model, RecordEnvelope request, string by)
    {
        if (HoldReviewAudienceProblem(model, by) is { } denied)
            return (null, denied with { Message = "Open the exact release approval on the runtime's desktop with the addressed operator's admitted device. In the CLI, add --device <device-id> to release observe --check." });

        CutRendering? rendering = RenderCut(model, new RecordDraft("operator-request-close", by,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference));
        return rendering is null
            ? (null, new("release.rendering", "The complete exact approval could not be rendered from its retained evidence.", []))
            : (rendering.Document, null);
    }
}
