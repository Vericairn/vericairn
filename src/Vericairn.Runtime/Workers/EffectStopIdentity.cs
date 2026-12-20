// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

internal static class EffectStopIdentity
{
    internal const string LineageField = OutwardExposure.LineageField;
    internal const string BaseIdentityField = "effectBaseIdentity";
    private const string Original = "original";
    private const string ReplacesHold = OutwardExposure.ReplacesHold;
    private const string AfterSettlement = "after-settlement";
    private const string LegacySeparator = ":exposure:";

    internal static string Replacement(string identity, string earlierId) => identity + LegacySeparator + earlierId;

    internal static string Base(RecordEnvelope stopped, Func<RecordEnvelope, string?>? legacyBase = null)
    {
        string identity = EstateModel.BodyString(stopped, "identity")!;
        if (HasLineage(stopped))
            return Pin(stopped, LineageField) is ReplacesHold or AfterSettlement ? Pin(stopped, BaseIdentityField) ?? identity : identity;
        int separator = LegacySeparatorIndex(stopped, identity);
        return separator < 0 ? legacyBase?.Invoke(stopped) ?? identity : identity[..separator];
    }

    internal static void PinOriginal(JsonObject target)
    {
        target[LineageField] = Original;
        target.Remove(BaseIdentityField);
        target.Remove(EffectReviewPolicy.PredecessorField);
        target.Remove(EffectReviewPolicy.PredecessorHashField);
    }

    internal static void PinReplacement(JsonObject intent, RecordEnvelope earlier, string? validatedBase = null) =>
        PinLink(intent, ReplacesHold, validatedBase ?? Base(earlier), earlier, earlier.Id);

    internal static void PinAfterSettlement(JsonObject intent, EstateModel model, RecordEnvelope settlement) =>
        PinLink(intent, AfterSettlement, intent["identity"]!.GetValue<string>(), settlement, model.Chain(settlement)[0]);

    private static void PinLink(JsonObject intent, string kind, string identity, RecordEnvelope predecessor, string identitySuffix)
    {
        intent["identity"] = Replacement(identity, identitySuffix);
        JsonObject target = intent["target"]!.AsObject();
        target[LineageField] = kind;
        target[BaseIdentityField] = identity;
        target[EffectReviewPolicy.PredecessorField] = predecessor.Id;
        target[EffectReviewPolicy.PredecessorHashField] = predecessor.ComputedHash;
    }

    internal static bool CanFollowSettlement(EstateModel model, RecordEnvelope settlement, RecordReference? subject,
        JsonObject intent, Func<RecordEnvelope, bool> verifySettlement)
    {
        if (!IsCurrentSettlement(model, settlement) || MayHaveDispatched(model, settlement)) return false;
        RecordEnvelope root = model.ById[model.Chain(settlement)[0]];
        return Verified(model, settlement) && Verified(model, root) && !OutwardExposure.IsStop(root) && SameSubject(root.Subject, subject)
            && EstateModel.BodyString(root, "identity") == intent["identity"]!.GetValue<string>()
            && EstateModel.BodyString(root, "action") == intent["action"]!.GetValue<string>()
            && EstateModel.BodyString(root, "provider") == intent["provider"]!.GetValue<string>()
            && verifySettlement(root);
    }

    private static bool IsCurrentSettlement(EstateModel model, RecordEnvelope settlement) =>
        settlement.Type == "operation" && model.ById.TryGetValue(settlement.Id, out RecordEnvelope? recorded)
        && recorded.Reference == settlement.Reference && model.Counts(recorded)
        && model.Latest(recorded).Reference == settlement.Reference
        && EstateModel.BodyString(recorded, "status") is "known-failure" or "canceled";

    // Historical operation subjects can omit the hash. The settlement itself is always pinned by its signed hash.
    internal static bool SameSubject(RecordReference? left, RecordReference? right) =>
        left?.Type == right?.Type && left?.Id == right?.Id
        && (left?.Hash is null || right?.Hash is null || left.Hash == right.Hash);

    internal static bool KeepsPredecessor(RecordEnvelope candidate, RecordEnvelope earlier, string? checkedBaseIdentity = null,
        Func<RecordEnvelope, string?>? legacyBase = null)
    {
        string earlierBase = Base(earlier, legacyBase);
        // A checked command can resolve an old dispatch-time stop using the identity it has already derived.
        // Generic pack lifecycle lookups have no such route binding and require signed predecessor evidence.
        bool legacyCheckedAttempt = checkedBaseIdentity == earlierBase && !HasLineage(candidate)
            && !EffectReviewPolicy.IsRequired(candidate) && !OutwardExposure.IsStop(earlier);
        if (candidate.Supersedes is not null || earlier.Supersedes is not null
            || !legacyCheckedAttempt && Base(candidate, legacyBase) != earlierBase || !SameAction(candidate, earlier)
            || (OutwardExposure.IsStop(earlier) ? candidate.Subject != earlier.Subject : !SameSubject(candidate.Subject, earlier.Subject))
            || EstateModel.BodyString(candidate, "identity") != Replacement(earlierBase, earlier.Id))
            return false;
        if (HasLineage(candidate))
            return Pin(candidate, LineageField) == ReplacesHold && MatchesPin(candidate, earlier);

        // Before explicit lineage, reviewed replacements kept either signed predecessor pins or structured evidence.
        if (HasPin(candidate, EffectReviewPolicy.PredecessorField) || HasPin(candidate, EffectReviewPolicy.PredecessorHashField))
            return MatchesPin(candidate, earlier);
        return legacyCheckedAttempt || Evidence(candidate).Any(item =>
            CutRendering.Property(item, "hash") is { ValueKind: JsonValueKind.String } hash && hash.ValueEquals(earlier.ComputedHash)
            && CutRendering.Property(item, "location") is { ValueKind: JsonValueKind.String } path && path.ValueEquals(earlier.ExpectedPath));
    }

    internal static bool Verified(EstateModel model, RecordEnvelope revision) =>
        model.ById.TryGetValue(revision.Id, out RecordEnvelope? recorded)
        && recorded.Reference == revision.Reference && model.Counts(recorded)
        && !model.Findings.Any(finding => finding.Severity == Severity.Error
            && (finding.Location == revision.ExpectedPath
                || finding.Location.StartsWith(revision.ExpectedPath + "#", StringComparison.Ordinal)));

    internal static bool HasDispatchEvidence(RecordEnvelope revision) =>
        EstateModel.BodyString(revision, "dispatchedAt") is not null
        || EstateModel.BodyString(revision, "status") is "dispatched" or "uncertain";

    internal static bool MayHaveDispatched(EstateModel model, RecordEnvelope operation,
        Func<RecordEnvelope, RecordEnvelope?>? legacyPredecessor = null) =>
        Revisions(model, operation, legacyPredecessor).Any(revision => model.Counts(revision) && HasDispatchEvidence(revision));

    // An unclassified historical stop can reserve an earlier attempt without authorizing a lifecycle action.
    // The earlier root's entire target must match the signed stop even though its writer omitted a hash pin.
    internal static RecordEnvelope? UnclassifiedHistoricalPredecessor(EstateModel model, RecordEnvelope stop)
    {
        if (HasLineage(stop) || EffectReviewPolicy.IsRequired(stop) || !Verified(model, stop)
            || EstateModel.BodyString(stop, "status") != "not-started"
            || EstateModel.BodyString(stop, "identity") is not { } identity) return null;
        int separator = identity.LastIndexOf(LegacySeparator, StringComparison.Ordinal);
        if (separator < 0) return null;
        string id = identity[(separator + LegacySeparator.Length)..];
        if (!Ulid.IsValid(id) || !model.ById.TryGetValue(id, out RecordEnvelope? attempt) || !Verified(model, attempt)
            || RunExposure.Text(RunExposure.Child(attempt.Body, "exposure"), "verdict") != "pass"
            || !KeepsPredecessor(stop, attempt, checkedBaseIdentity: identity[..separator])) return null;
        JsonElement target = stop.Body.GetProperty("target");
        if (!attempt.Body.GetProperty("target").EnumerateObject().All(pin =>
                target.TryGetProperty(pin.Name, out JsonElement value) && JsonElement.DeepEquals(pin.Value, value))) return null;
        return model.Chain(model.Latest(attempt)).Select(revision => model.ById[revision]).Any(revision =>
            revision.By == stop.By && StringComparer.Ordinal.Compare(revision.At, stop.At) <= 0
            && EstateModel.BodyString(revision, "status") == "known-failure" && Verified(model, revision)) ? attempt : null;
    }

    internal static IEnumerable<RecordEnvelope> Revisions(EstateModel model, RecordEnvelope operation,
        Func<RecordEnvelope, RecordEnvelope?>? legacyPredecessor = null)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        RecordEnvelope root = model.ById[model.Chain(operation)[0]];
        while (visited.Add(root.Id))
        {
            foreach (string id in model.Chain(model.Latest(root))) yield return model.ById[id];

            string identity = EstateModel.BodyString(root, "identity")!;
            int separator = LegacySeparatorIndex(root, identity);
            string? predecessor = HasLineage(root) ? Pin(root, EffectReviewPolicy.PredecessorField)
                : separator < 0 ? null : identity[(separator + LegacySeparator.Length)..];
            RecordEnvelope? earlier;
            if (predecessor is not null)
            {
                if (!model.ById.TryGetValue(predecessor, out earlier)
                    || !(HasLineage(root) ? MatchesPin(root, earlier) : KeepsPredecessor(root, earlier))) yield break;
            }
            else
            {
                if (HasLineage(root) || legacyPredecessor?.Invoke(root) is not { } supplied
                    || !Verified(model, supplied) || !KeepsPredecessor(root, supplied, checkedBaseIdentity: Base(supplied))) yield break;
                earlier = supplied;
            }
            root = model.ById[model.Chain(earlier)[0]];
        }
    }

    // A valid link describes the recorded predecessor. Disposition verifies its outcome separately
    // so a successor over an unproved settlement can still be located and shown for reconciliation.
    internal static bool HasValidLineage(EstateModel model, RecordEnvelope stopped, Func<RecordEnvelope, string?>? legacyBase = null)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (Pin(stopped, LineageField) == ReplacesHold)
        {
            if (!visited.Add(stopped.Id) || Pin(stopped, EffectReviewPolicy.PredecessorField) is not { } predecessorId
                || !model.ById.TryGetValue(predecessorId, out RecordEnvelope? earlier) || !model.Counts(earlier)
                || !KeepsPredecessor(stopped, earlier, legacyBase: legacyBase) || !WasReplaced(model, earlier, explicitLink: true))
                return false;
            stopped = earlier;
        }

        string identity = EstateModel.BodyString(stopped, "identity")!;
        if (!HasLineage(stopped))
        {
            int separator = LegacySeparatorIndex(stopped, identity);
            return separator < 0 || model.ById.TryGetValue(identity[(separator + LegacySeparator.Length)..], out RecordEnvelope? earlier)
                && model.Counts(earlier) && KeepsPredecessor(stopped, earlier, legacyBase: legacyBase)
                && (WasReplaced(model, earlier, explicitLink: false)
                    || !OutwardExposure.IsStop(earlier) && IsCurrentSettlement(model, model.Latest(earlier)));
        }

        string? kind = Pin(stopped, LineageField);
        if (kind == Original)
            return !HasPin(stopped, BaseIdentityField) && !HasPin(stopped, EffectReviewPolicy.PredecessorField)
                && !HasPin(stopped, EffectReviewPolicy.PredecessorHashField);
        if (Pin(stopped, EffectReviewPolicy.PredecessorField) is not { } id
            || !model.ById.TryGetValue(id, out RecordEnvelope? pinned) || !model.Counts(pinned) || !MatchesPin(stopped, pinned))
            return false;
        if (kind != AfterSettlement || !IsCurrentSettlement(model, pinned)) return false;

        RecordEnvelope root = model.ById[model.Chain(pinned)[0]];
        return model.Counts(root) && !OutwardExposure.IsStop(root) && SameSubject(stopped.Subject, root.Subject)
            && SameAction(stopped, root) && Pin(stopped, BaseIdentityField) is { } baseIdentity
            && EstateModel.BodyString(root, "identity") == baseIdentity && identity == Replacement(baseIdentity, root.Id);
    }

    private static bool WasReplaced(EstateModel model, RecordEnvelope predecessor, bool explicitLink)
    {
        RecordEnvelope current = model.Latest(predecessor);
        return Verified(model, current) && EstateModel.BodyString(current, "status") == "known-failure"
            && !MayHaveDispatched(model, predecessor)
            && (!explicitLink || OutwardExposure.IsStop(predecessor) && EffectReviewPolicy.ApprovalInvalidated(current));
    }

    internal static RecordEnvelope Latest(EstateModel model, string identity, RecordEnvelope stopped,
        Func<RecordEnvelope, string?>? legacyBase = null)
    {
        var stops = model.OfType("operation").Where(candidate => OutwardExposure.IsStop(candidate)
            && EstateModel.BodyString(candidate, "identity")?.StartsWith(Replacement(identity, ""), StringComparison.Ordinal) == true)
            .ToLookup(candidate => EstateModel.BodyString(candidate, "identity"));
        var visited = new HashSet<string>(StringComparer.Ordinal) { stopped.Id };
        while (stops[Replacement(identity, stopped.Id)].FirstOrDefault(next => Verified(model, next)
            && KeepsPredecessor(next, stopped, legacyBase: legacyBase)
            && WasReplaced(model, stopped, HasLineage(next)) && visited.Add(next.Id)) is { } next)
            stopped = next;
        return stopped;
    }

    private static int LegacySeparatorIndex(RecordEnvelope candidate, string identity)
    {
        int separator = identity.LastIndexOf(LegacySeparator, StringComparison.Ordinal);
        if (separator < 0) return -1;
        string id = identity[(separator + LegacySeparator.Length)..];
        if (!Ulid.IsValid(id)) return -1;
        return Pin(candidate, EffectReviewPolicy.PredecessorField) == id
            || Evidence(candidate).Any(item => CutRendering.Property(item, "hash") is { ValueKind: JsonValueKind.String }
                && CutRendering.Property(item, "location") is { ValueKind: JsonValueKind.String } path
                && path.GetString()!.EndsWith("/" + id + ".json", StringComparison.Ordinal)) ? separator : -1;
    }

    private static bool SameAction(RecordEnvelope left, RecordEnvelope right) =>
        EstateModel.BodyString(left, "action") == EstateModel.BodyString(right, "action")
        && EstateModel.BodyString(left, "provider") == EstateModel.BodyString(right, "provider");

    private static JsonElement.ArrayEnumerator Evidence(RecordEnvelope candidate) =>
        candidate.Body.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array
            ? evidence.EnumerateArray() : default;

    private static bool HasPin(RecordEnvelope stopped, string name) =>
        stopped.Body.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object && target.TryGetProperty(name, out _);

    private static string? Pin(RecordEnvelope stopped, string name) =>
        CutRendering.Property(CutRendering.Property(stopped.Body, "target"), name) is { ValueKind: JsonValueKind.String } pin
            ? pin.GetString() : null;

    private static bool HasLineage(RecordEnvelope stopped) => HasPin(stopped, LineageField);

    private static bool MatchesPin(RecordEnvelope candidate, RecordEnvelope predecessor) =>
        Pin(candidate, EffectReviewPolicy.PredecessorField) == predecessor.Id
        && Pin(candidate, EffectReviewPolicy.PredecessorHashField) == predecessor.ComputedHash;
}
