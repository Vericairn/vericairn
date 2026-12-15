// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview
{
    public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by)
    {
        if (!PushReviewPins.IsStandaloneStop(operation)) return null;

        RecordEnvelope current = model.Latest(operation);
        JsonElement target = CutRendering.Property(operation.Body, "target");
        string? effective = Text(target, PushReviewPins.EffectiveDestination);
        string? destination = effective is null || ContentHash.IsValid(effective) ? Text(target, "destination") : effective;
        string title = $"Push {Text(target, "head")} to {destination} ({Text(target, "branch")})";
        string command = $"vericairn changes observe --operation {operation.Id} --by {by}";
        bool legacyLocalPin = ContentHash.IsValid(effective) && Text(target, PushReviewPins.ReceiverIdentityVersion) != "1";
        if (EstateModel.BodyString(current, "status") != "observed-success" && EstateModel.BodyString(current, "dispatchedAt") is not null)
            return legacyLocalPin || string.IsNullOrEmpty(effective)
                ? new(title, null, null, "The original receiver was not identified in the review. The push remains unresolved.", Reconcile: "")
                : new(title, null, null, "The checked push may have reached the receiver. Observe this original operation.", Reconcile: command);
        if (!EffectStopIdentity.IsCurrentUndispatched(model, operation)) return null;

        const string legacyInvalidated = "pushReviewInvalidated";
        string? problem = EffectReviewPolicy.ApprovalInvalidated(current) || Text(current.Body.GetProperty("target"), legacyInvalidated) == "true"
            ? EffectReviewPolicy.InvalidatedMessage : legacyLocalPin
                ? "This earlier review pins a local pathname digest. A verified receiver identity is required." : null;
        return new(title, problem is null ? command + " --resume" : null, command + " --cancel <reason>", problem);
    }
}
