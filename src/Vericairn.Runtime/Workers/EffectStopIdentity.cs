// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

internal static class EffectStopIdentity
{
    internal static string Replacement(string identity, string earlierId) => identity + ":exposure:" + earlierId;

    internal static string Base(RecordEnvelope stopped)
    {
        string identity = EstateModel.BodyString(stopped, "identity")!;
        int replacement = identity.IndexOf(":exposure:", StringComparison.Ordinal);
        return replacement < 0 ? identity : identity[..replacement];
    }

    internal static void PinPredecessor(RecordEnvelope earlier, JsonObject target)
    {
        target[EffectReviewPolicy.PredecessorField] = earlier.Id;
        target[EffectReviewPolicy.PredecessorHashField] = earlier.ComputedHash;
    }

    internal static void KeepPredecessor(RecordEnvelope stopped, JsonObject target)
    {
        JsonElement pins = stopped.Body.GetProperty("target");
        foreach (string field in new[] { EffectReviewPolicy.PredecessorField, EffectReviewPolicy.PredecessorHashField })
            if (pins.TryGetProperty(field, out JsonElement value)) target[field] = JsonNode.Parse(value.GetRawText());
    }

    internal static bool KeepsPredecessor(RecordEnvelope candidate, RecordEnvelope earlier)
    {
        if (candidate.Supersedes is not null || earlier.Supersedes is not null
            || Base(candidate) != Base(earlier)
            || candidate.Subject != earlier.Subject
            || EstateModel.BodyString(candidate, "action") != EstateModel.BodyString(earlier, "action")
            || EstateModel.BodyString(candidate, "provider") != EstateModel.BodyString(earlier, "provider"))
            return false;
        JsonElement pins = candidate.Body.GetProperty("target");
        if (pins.TryGetProperty(EffectReviewPolicy.PredecessorField, out JsonElement id)
            || pins.TryGetProperty(EffectReviewPolicy.PredecessorHashField, out _))
            return id.ValueKind == JsonValueKind.String && id.ValueEquals(earlier.Id)
                && pins.TryGetProperty(EffectReviewPolicy.PredecessorHashField, out JsonElement hash)
                && hash.ValueKind == JsonValueKind.String && hash.ValueEquals(earlier.ComputedHash);

        // Earlier signed replacements retained the predecessor in their structured evidence.
        if (!EffectReviewPolicy.IsRequired(candidate)) return true;
        return candidate.Body.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array
            && evidence.EnumerateArray().Any(item =>
                CutRendering.Property(item, "hash") is { ValueKind: JsonValueKind.String } hash && hash.ValueEquals(earlier.ComputedHash)
                && CutRendering.Property(item, "location") is { ValueKind: JsonValueKind.String } path && path.ValueEquals(earlier.ExpectedPath));
    }

    internal static bool IsCurrentUndispatched(EstateModel model, RecordEnvelope stopped)
    {
        RecordEnvelope current = model.Latest(stopped);
        string identity = Base(stopped);
        string actual = EstateModel.BodyString(stopped, "identity")!;
        if (actual != identity)
        {
            string prefix = Replacement(identity, "");
            if (!model.ById.TryGetValue(actual[prefix.Length..], out RecordEnvelope? earlier)
                || !KeepsPredecessor(stopped, earlier) || EstateModel.BodyString(model.Latest(earlier), "status") != "known-failure")
                return false;
        }
        return EstateModel.BodyString(current, "status") is "not-started" or "known-failure"
            && EstateModel.BodyString(current, "dispatchedAt") is null
            && Latest(model, identity, stopped).Reference == stopped.Reference;
    }

    internal static RecordEnvelope Latest(EstateModel model, string identity, RecordEnvelope stopped)
    {
        var stops = model.OfType("operation").Where(candidate => OutwardExposure.IsStop(candidate)
            && EstateModel.BodyString(candidate, "identity")?.StartsWith(Replacement(identity, ""), StringComparison.Ordinal) == true)
            .ToLookup(candidate => EstateModel.BodyString(candidate, "identity"));
        var visited = new HashSet<string>(StringComparer.Ordinal) { stopped.Id };
        while (EstateModel.BodyString(model.Latest(stopped), "status") == "known-failure"
            && stops[Replacement(identity, stopped.Id)].FirstOrDefault(next => KeepsPredecessor(next, stopped) && visited.Add(next.Id)) is { } next)
            stopped = next;
        return stopped;
    }
}
