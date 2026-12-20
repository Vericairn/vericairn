// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software.Compatibility;

// Historical checked operations predate the signed requirement for a registered review provider.
// The compatibility declarations neither prepare material nor enable a transport.
internal static class CheckedEffectCompatibility
{
    private static readonly LegacyReview Push = new("change-push");
    private static readonly LegacyReview Opening = new("change-open");
    private static readonly LegacyReview Merge = new("change-merge");
    private static readonly string[] LegacyTargetPins =
        ["product", "productHash", "repository", "repositoryHash", "destination", "target", "branch", "head"];

    internal static IReadOnlyList<IEffectReviewProvider> Reviews { get; } = [Push, Opening, Merge];

    internal const string MergeRangeHoldMessage =
        "The incoming commits need a range review before merging. Review the exact range and retry the merge.";

    private static bool IsOperatorAction(RecordEnvelope operation) => operation.Type == "operation"
        && OutwardExposure.IsStop(operation) && HasOperatorRecord(operation.Body);

    internal static EffectReviewMaterial Read(EstateModel model, RecordEnvelope operation, EffectReviewMaterial material)
    {
        JsonElement pins = RunExposure.Child(operation.Body, "target");
        if (RunExposure.Text(pins, "operatorRecord") is not { } id) return material;
        string? hash = RunExposure.Text(pins, "operatorRecordHash");
        return ContentHash.IsValid(hash) && model.ById.TryGetValue(id, out RecordEnvelope? record)
            ? material with { Records = [.. material.Records, new(record.Type, id, hash)] }
            : new([], [], "The exact operator record pinned by the effect could not be verified.");
    }

    private static bool HasOperatorRecord(JsonElement intent) => intent.TryGetProperty("target", out JsonElement target)
        && target.ValueKind == JsonValueKind.Object && target.TryGetProperty("operatorRecord", out JsonElement record)
        && record.ValueKind == JsonValueKind.String;

    private static bool IsStandalonePush(RecordEnvelope record) => record.Type == "operation"
        && EstateModel.BodyString(record, "action") == Push.Action && !HasOperatorRecord(record.Body);

    internal static RecordEnvelope? FindHistoricalPushPredecessor(EstateModel model, RecordEnvelope operation)
    {
        if (!IsStandalonePush(operation) || !OutwardExposure.IsStop(operation) || operation.Supersedes is not null
            || !EffectStopIdentity.Verified(model, operation) || EstateModel.BodyString(operation, "status") != "not-started"
            || EstateModel.BodyString(operation, "identity") is not { } identity) return null;
        JsonElement target = operation.Body.GetProperty("target");
        if (target.TryGetProperty(EffectStopIdentity.LineageField, out _) || EffectReviewPolicy.IsRequired(operation)) return null;

        // The older checked writer named the original passing attempt in the stop's identity. Authenticate
        // that relationship separately from whether the attempt's failure proved it had never dispatched.
        int separator = identity.LastIndexOf(':');
        if (separator < 0) return null;
        string id = identity[(separator + 1)..];
        if (!Ulid.IsValid(id) || !model.ById.TryGetValue(id, out RecordEnvelope? attempt) || !IsStandalonePush(attempt)
            || attempt.Supersedes is not null || !EffectStopIdentity.Verified(model, attempt)
            || RunExposure.Text(RunExposure.Child(attempt.Body, "exposure"), "verdict") != "pass"
            || EstateModel.BodyString(attempt, "identity") is not { } basis || identity != EffectStopIdentity.Replacement(basis, id)
            || !EffectStopIdentity.KeepsPredecessor(operation, attempt, checkedBaseIdentity: basis)) return null;

        if (!model.Chain(model.Latest(attempt)).Select(revision => model.ById[revision]).Any(revision =>
            revision.By == operation.By && StringComparer.Ordinal.Compare(revision.At, operation.At) <= 0
            && EstateModel.BodyString(revision, "status") == "known-failure" && EffectStopIdentity.Verified(model, revision))) return null;

        JsonElement earlier = attempt.Body.GetProperty("target");
        return LegacyTargetPins.All(pin => RunExposure.Text(target, pin) is { } value && value == RunExposure.Text(earlier, pin))
            && RunExposure.Text(target, "declaration") == RunExposure.Text(earlier, "declaration")
            && RunExposure.Text(target, "declarationHash") == RunExposure.Text(earlier, "declarationHash") ? attempt : null;
    }

    private sealed class LegacyReview(string action) : IEffectReviewProvider
    {
        public string Action { get; } = action;

        public bool RequiresHold(JsonElement intent) => Action == Push.Action && !HasOperatorRecord(intent);

        public bool IsRenderOnly(JsonElement intent) => RequiresHold(intent);

        public RecordEnvelope? FindHistoricalPredecessor(EstateModel model, RecordEnvelope operation) =>
            Action == Push.Action ? FindHistoricalPushPredecessor(model, operation) : null;

        public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

        public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
            ChangePayload.ReadHistoricalEffect(home, estate, operation, maximumBytes) ?? EffectReviewMaterial.Empty;

        public EffectReviewMaterial Read(EstateModel model, string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
            CheckedEffectCompatibility.Read(model, operation, Read(home, estate, operation, judging, maximumBytes));

        public string? CancellationProblem(EstateModel model, RecordEnvelope operation) =>
            CheckedChangeUpgrade.CheckedWriteProblem(model);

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
