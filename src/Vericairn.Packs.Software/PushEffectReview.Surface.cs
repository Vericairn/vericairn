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

        JsonElement target = operation.Body.GetProperty("target");
        string? effective = Text(target, PushReviewPins.EffectiveDestination);
        string? destination = effective is null || ContentHash.IsValid(effective) ? Text(target, "destination") : effective;
        string title = $"Push {Text(target, "head")} to {destination} ({Text(target, "branch")})";

        string cancel = $"vericairn changes observe --operation {operation.Id} --by {by} --cancel <reason>";
        string reason = "Standalone pushes are held in 0.9.7. Wait for the applicable checked push route in 0.9.8.";
        return new(title, null, cancel, reason, PreviewWhileHeld: true)
        {
            CancellationProblem = CheckedChangeUpgrade.CheckedWriteProblem(model),
            Recover = $"vericairn changes push --recover {operation.Id} --by {by}",
        };
    }
}
