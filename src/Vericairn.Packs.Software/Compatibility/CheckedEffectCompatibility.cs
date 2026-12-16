// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software.Compatibility;

// Historical checked operations predate the signed requirement for a registered review provider.
// The compatibility declarations neither prepare material nor enable a transport.
internal static class CheckedEffectCompatibility
{
    private static readonly LegacyReview Push = new("change-push");
    private static readonly LegacyReview Opening = new("change-open");
    private static readonly LegacyReview Merge = new("change-merge");

    internal static IEffectReviewProvider? ForAction(string action) => action switch
    {
        "change-push" => Push,
        "change-open" => Opening,
        "change-merge" => Merge,
        _ => null,
    };

    internal static IReadOnlyList<string> OperatorActionSends { get; } = [Push.Action, Opening.Action, Merge.Action];

    internal const string MergeRangeHoldMessage =
        "The incoming commits need a range review before merging. Review the exact range and retry the merge.";

    internal static bool IsCheckedChange(RecordEnvelope operation) => operation.Type == "operation"
        && EstateModel.BodyString(operation, "action") is { } action && ForAction(action) is not null;

    internal static bool IsOperatorAction(RecordEnvelope operation) => IsCheckedChange(operation)
        && OutwardExposure.IsStop(operation) && HasOperatorRecord(operation.Body);

    private static bool HasOperatorRecord(JsonElement intent) => intent.TryGetProperty("target", out JsonElement target)
        && target.ValueKind == JsonValueKind.Object && target.TryGetProperty("operatorRecord", out JsonElement record)
        && record.ValueKind == JsonValueKind.String;

    private sealed class LegacyReview(string action) : IEffectReviewProvider
    {
        public string Action { get; } = action;

        public bool RequiresHold(JsonElement intent) => Action == Push.Action && !HasOperatorRecord(intent);

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
            EffectReviewMaterial.Empty;

        public EffectReviewRequest? DescribeRequest(RecordEnvelope operation)
        {
            if (IsOperatorAction(operation))
                return new("Review the operator action's push, opening and merge",
                    "Inspect the exact operation and its exposure facts before deciding how to proceed.",
                    "This operator action waits for a person to approve its exact head and effects.");

            if (Action == Merge.Action && operation.Body.TryGetProperty("exposure", out JsonElement exposure)
                && exposure.ValueKind == JsonValueKind.Object && exposure.TryGetProperty("code", out JsonElement code)
                && code.ValueKind == JsonValueKind.String && code.ValueEquals("operation.range-review"))
                return new("Review the stopped change-merge effect",
                    "Render and review the incoming commits by exact range before retrying the held merge.",
                    "The outward effect waits for a person.", MergeRangeHoldMessage);

            return null;
        }
    }
}
