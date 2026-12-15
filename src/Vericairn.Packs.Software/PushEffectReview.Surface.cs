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
        bool legacyLocalPin = ContentHash.IsValid(effective) && Text(target, PushReviewPins.ReceiverIdentityVersion) != PushReviewPins.LocalIdentityVersion;
        bool hosted = effective?.StartsWith("https://", StringComparison.Ordinal) == true;
        bool legacyHostedPin = hosted && !HasProviderRepository(target);
        string? hostedProblem = null;
        if (hosted)
            hostedProblem = providers.PushAdapter is { } adapter ? adapter.ReviewedPushProblem(effective!)
                : "Restore a qualified hosted adapter for this repository, then refresh the held items.";
        if (EstateModel.BodyString(current, "status") != "observed-success" && EstateModel.BodyString(current, "dispatchedAt") is not null)
        {
            if (legacyHostedPin)
                return new(title, null, null,
                    "The prior hosted review recorded only an address. Keep the outcome held for reconciliation against verified evidence of the original provider repository.",
                    Reconcile: "");
            if (hostedProblem is not null)
                return new(title, null, null,
                    "The hosted route is currently held. Keep the branch reserved until the original provider repository can be observed through a qualified route.",
                    Reconcile: "");
            if (legacyLocalPin || string.IsNullOrEmpty(effective))
                return new(title, null, null, "The original receiver was not identified in the review. The push remains unresolved.", Reconcile: "");
            return new(title, null, null, "The checked push may have reached the receiver. Observe this original operation.", Reconcile: command);
        }
        if (!EffectStopIdentity.IsCurrentUndispatched(model, operation)) return null;

        const string legacyInvalidated = "pushReviewInvalidated";
        string? problem = hostedProblem ?? Text(target, EffectReviewPolicy.PreparationProblemField);
        if (EffectReviewPolicy.ApprovalInvalidated(current) || Text(current.Body.GetProperty("target"), legacyInvalidated) == "true")
            problem = EffectReviewPolicy.InvalidatedMessage;
        else if (legacyLocalPin)
            problem = "This earlier review pins a local pathname digest. A verified receiver identity is required.";
        else if (legacyHostedPin)
            problem = "This earlier hosted review pins only the address. Wait for a qualified hosted route with stable repository identity and a provider-enforced target fence, then prepare a new review.";
        return new(title, problem is null ? command + " --resume" : null, command + " --cancel <reason>", problem);
    }
}
