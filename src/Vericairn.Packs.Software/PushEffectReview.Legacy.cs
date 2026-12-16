// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software.Compatibility;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview
{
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
            && (CheckedEffectCompatibility.FindHistoricalPushPredecessor(model, candidate)?.Reference == attempt.Reference
                || Text(candidate.Body.GetProperty("target"), EffectStopIdentity.BaseIdentityField) == identity
                    && EffectStopIdentity.HasValidLineage(model, candidate)));
}
