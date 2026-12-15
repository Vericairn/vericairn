// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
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

    private JsonElement? RenderReleaseRecovery(EstateModel model, RecordEnvelope request, string by) =>
        RenderCut(model, new RecordDraft("operator-request-close", by,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference))?.Document;
}
