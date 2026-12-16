// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview
{
    public EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by)
    {
        if (!PushReviewPins.IsStandaloneStop(operation)) return null;

        RecordEnvelope current = model.Latest(operation);
        JsonElement target = operation.Body.GetProperty("target");
        string? effective = Text(target, PushReviewPins.EffectiveDestination);
        string? destination = effective is null || ContentHash.IsValid(effective) ? Text(target, "destination") : effective;
        string title = $"Push {Text(target, "head")} to {destination} ({Text(target, "branch")})";

        if (EstateModel.BodyString(current, "status") == "canceled" && EstateModel.BodyString(current, "dispatchedAt") is null
            && model.VerifyStoppedChangeCancellation?.Invoke(current) != true)
            return new(title, null, null,
                "A recorded cancellation could not be verified. Reconcile the original operation before proceeding.", Reconcile: "");

        if (EstateModel.BodyString(current, "status") != "observed-success" && EstateModel.BodyString(current, "dispatchedAt") is not null)
            return new(title, null, null,
                "A prior push may have reached its receiver. Keep the branch reserved for reconciliation using verified evidence from the original receiver.",
                Reconcile: "");

        string cancel = $"vericairn changes observe --operation {operation.Id} --by {by} --cancel <reason>";
        if (Text(current.Body.GetProperty("target"), "pushReviewInvalidated") == "true")
            return new(title, null, cancel, EffectReviewPolicy.InvalidatedMessage)
                { CancellationProblem = CheckedChangeUpgrade.CheckedWriteProblem(model) };

        string reason = "Standalone pushes are held in 0.9.7. Wait for the applicable checked push route in 0.9.8.";
        return new(title, null, cancel, reason, PreviewWhileHeld: true)
            { CancellationProblem = CheckedChangeUpgrade.CheckedWriteProblem(model) };
    }
}
