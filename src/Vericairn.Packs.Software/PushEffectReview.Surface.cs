// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview
{
    public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by)
    {
        if (!PushReviewPins.IsStandaloneStop(operation) || !EffectStopIdentity.IsCurrentUndispatched(model, operation)) return null;

        JsonElement target = CutRendering.Property(operation.Body, "target");
        string? effective = Text(target, PushReviewPins.EffectiveDestination);
        string? destination = effective is null || ContentHash.IsValid(effective) ? Text(target, "destination") : effective;
        string title = $"Push {Text(target, "head")} to {destination} ({Text(target, "branch")})";
        string command = $"vericairn changes observe --operation {operation.Id} --by {by}";
        string? problem = PushReviewPins.ApprovalInvalidated(model.Latest(operation)) ? PushReviewPins.LateReviewUnavailable : null;
        return new(title, command + " --resume", command + " --cancel <reason>", problem);
    }
}
