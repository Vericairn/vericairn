// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview
{
    private static readonly string[] LegacyTargetPins =
        ["product", "productHash", "repository", "repositoryHash", "destination", "target", "branch", "head"];

    public Problem? ValidateIntent(JsonElement intent)
    {
        JsonElement target = CutRendering.Property(intent, "target");
        string? name = Text(target, "branch");
        string? revision = Text(target, "head");
        string? declaredTarget = Text(target, "target");
        if (string.IsNullOrEmpty(revision) || !Patterns.Commit.IsMatch(revision)
            || string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.StartsWith('-'))
            return new("refused", "An exact commit and an explicit branch are required.", []);

        if (name != declaredTarget) return null;
        const string code = EstateService.TargetPush;
        return new(code, $"A checked push never goes to the declared target branch {declaredTarget} ({code}). Nothing was recorded or pushed.", []);
    }

    public RecordEnvelope? FindHistoricalStop(EstateModel model, RecordEnvelope attempt, string identity) =>
        model.OfType("operation").FirstOrDefault(candidate => PushReviewPins.IsStandaloneStop(candidate)
            && EffectStopIdentity.Verified(model, candidate) && EstateModel.BodyString(candidate, "identity") == EffectStopIdentity.Replacement(identity, attempt.Id)
            && (HistoricalBase(model, candidate) == identity
                || Text(candidate.Body.GetProperty("target"), EffectStopIdentity.BaseIdentityField) == identity
                    && EffectStopIdentity.HasValidLineage(model, candidate)));

    public string? HistoricalBase(EstateModel model, RecordEnvelope operation)
    {
        if (!PushReviewPins.IsStandaloneStop(operation) || operation.Supersedes is not null || !model.Counts(operation)
            || EstateModel.BodyString(operation, "status") != "not-started"
            || EstateModel.BodyString(operation, "identity") is not { } identity) return null;
        JsonElement target = operation.Body.GetProperty("target");
        if (target.TryGetProperty(EffectStopIdentity.LineageField, out _) || EffectReviewPolicy.IsRequired(operation)) return null;

        // The old writer appended the earlier attempt's record id only after settling that attempt before dispatch.
        int separator = identity.LastIndexOf(':');
        if (separator < 0) return null;
        string id = identity[(separator + 1)..];
        if (!Ulid.IsValid(id) || !model.ById.TryGetValue(id, out RecordEnvelope? attempt) || attempt.Type != "operation" || !model.Counts(attempt)
            || attempt.Supersedes is not null || !PushReviewPins.IsStandaloneIntent(attempt.Body)
            || !attempt.Body.TryGetProperty("exposure", out JsonElement exposure) || Text(exposure, "verdict") != "pass"
            || EstateModel.BodyString(attempt, "identity") is not { } @base || identity != EffectStopIdentity.Replacement(@base, id)
            || !EffectStopIdentity.KeepsPredecessor(operation, attempt, checkedBaseIdentity: @base)) return null;

        RecordEnvelope settled = model.Latest(attempt);
        if (!EffectStopIdentity.Verified(model, settled) || settled.By != operation.By
            || EstateModel.BodyString(settled, "status") != "known-failure"
            || EffectStopIdentity.MayHaveDispatched(model, attempt)) return null;

        JsonElement earlier = attempt.Body.GetProperty("target");
        return LegacyTargetPins.All(pin => Text(target, pin) is { } value && value == Text(earlier, pin))
            && Text(target, "declaration") == Text(earlier, "declaration")
            && Text(target, "declarationHash") == Text(earlier, "declarationHash") ? @base : null;
    }
}
