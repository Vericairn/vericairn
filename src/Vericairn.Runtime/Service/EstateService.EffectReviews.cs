// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private JsonObject? RetainEffectPins<TPreparation>(string action, TPreparation preparation) =>
        (Providers.EffectReview(action) as IEffectReviewPreparer<TPreparation>)
            ?.Retain(session.Home, session.Manifest.Estate, preparation);

    private static void PinEffectReview(JsonObject target, JsonObject? pins)
    {
        target[EffectReviewPolicy.RequiredField] = "required";
        if (pins is null) target[EffectReviewPolicy.UnavailableField] = "true";
        else
            foreach (var pin in pins) target[pin.Key] = pin.Value?.DeepClone();
    }

    private static bool EffectPinsMatch(RecordEnvelope operation, JsonObject? pins) =>
        pins is not null && pins.All(pin => operation.Body.GetProperty("target").TryGetProperty(pin.Key, out JsonElement recorded)
            && JsonElement.DeepEquals(recorded, JsonSerializer.SerializeToElement(pin.Value)));

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private void HoldPreparedEffect(ChangeClaim claim)
    {
        BeforeDispatch(claim, "recording the held effect");
        lock (gate)
        {
            RequireChangeAuthority(claim.By);
            RequireCurrentChangeDeclaration(session.Load(), claim.Configuration);
            CheckChangeDispatchExposure(claim);
        }
        throw new ProviderRefusedException("The prepared effect needs a new checked attempt before dispatch.");
    }

    private Problem? CheckPreparedEffectReview(ChangeClaim claim, EstateModel model, JsonObject intent, Problem? problem)
    {
        RecordEnvelope? stopped = claim.StoppedIntent;
        if (stopped is not null && claim.EffectPins is null)
            throw InvalidateEffectReview(claim);
        if (problem is not null && !ChangeExposureProblem(problem))
        {
            if (stopped is not null && claim.EffectPreparationChanged) throw InvalidateEffectReview(claim);
            return problem;
        }
        if (stopped is null && !ChangeExposureProblem(problem)) return problem;

        JsonObject target = intent["target"]!.AsObject();
        PinEffectReview(target, claim.EffectPins);
        if (stopped is not null && !claim.EffectPreparationChanged
            && KeepsStoppedTarget(stopped, EstateServiceValues.Element(target))
            && !WidenedChangeExposure(stopped, intent, retainEarlierFacts: false))
            return problem;

        if (stopped is not null)
        {
            RetainChangeExposure(stopped.Body.GetProperty("exposure"), intent["exposure"]!.AsObject());
            intent["identity"] = ReplacementStopIdentity(claim.StopBaseIdentity!, stopped.Id);
            intent["evidence"]!.AsArray().Add(new JsonObject
            {
                ["summary"] = "The prepared effect or its exposure changed after the operator's review.",
                ["hash"] = stopped.ComputedHash, ["location"] = stopped.ExpectedPath,
            });

            // Preserve the original attempt's signed pins. The replacement carries the fresh preparation.
            claim.Body["target"] = JsonNode.Parse(model.ById[claim.Written.Id].Body.GetProperty("target").GetRawText());
        }

        FinishChange(claim, "known-failure", stopped is null ? OutwardStopMessage(problem!.Code)
            : "The prepared effect or its exposure changed. Render the replacement stop before approving another effect.");
        throw new ChangeExposureStopException(RecordChangeExposureStop(claim.Configuration, claim.By, intent, openingPayload: null));
    }

    private static void MarkEffectReviewInvalidated(ChangeClaim claim) =>
        claim.Body["target"]![EffectReviewPolicy.InvalidatedField] = "true";

    private static ProviderRefusedException InvalidateEffectReview(ChangeClaim claim)
    {
        MarkEffectReviewInvalidated(claim);
        return new(EffectReviewPolicy.InvalidatedMessage + " Cancel the held intent before requesting a fresh checked effect.");
    }

}
