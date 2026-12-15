// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    internal EffectReviewPreparation PreparePackEffect<TRequest>(string action, TRequest request) =>
        (Providers.EffectReview(action) as IEffectReviewPreparer<TRequest>)
            ?.Prepare(session.Home, session.Manifest.Estate, request) ?? new(null);

    internal static void PinEffectReview(JsonObject target, EffectReviewPreparation preparation)
    {
        target[EffectReviewPolicy.RequiredField] = "required";
        if (preparation.Pins is not { Count: > 0 } pins)
        {
            target[EffectReviewPolicy.UnavailableField] = "true";
            if (preparation.Problem is { } problem) target[EffectReviewPolicy.PreparationProblemField] = problem;
            return;
        }
        foreach (var pin in pins) target[pin.Key] = pin.Value?.DeepClone();
        target[EffectReviewPolicy.PreparationHashField] = EffectPinsHash(pins);
    }

    internal static bool EffectPinsMatch(RecordEnvelope operation, JsonObject? pins)
    {
        if (pins is not { Count: > 0 }) return false;
        JsonElement target = operation.Body.GetProperty("target");
        return (!target.TryGetProperty(EffectReviewPolicy.PreparationHashField, out JsonElement hash)
                || hash.ValueKind == JsonValueKind.String && hash.ValueEquals(EffectPinsHash(pins)))
            && pins.All(pin => target.TryGetProperty(pin.Key, out JsonElement recorded)
                && JsonElement.DeepEquals(recorded, JsonSerializer.SerializeToElement(pin.Value)));
    }

    private static string EffectPinsHash(JsonObject pins) =>
        ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(pins)));

    // The pack places this callback at the checked receiver's handoff. The runtime revalidates the
    // exact approval and records dispatch once, while the receiver still holds its own preconditions.
    internal void DispatchReviewedEffect(RecordEnvelope stop, RecordReference expectedApproval, string by,
        EffectReviewPreparation preparation, EffectReviewHandoff handoff, Action recordDispatch)
    {
        bool authorized = false;
        handoff(() =>
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                if (authorized || CurrentOutwardStopApproval(model, stop, by, requireUsableRoute: true)?.Reference != expectedApproval)
                    throw new ProviderRefusedException("The effect's approval or pinned target changed. Nothing was dispatched.");
                if (!EffectPinsMatch(stop, preparation.Pins))
                {
                    StoreEffectInvalidation(model.Latest(stop), by);
                    throw new ProviderRefusedException(EffectReviewPolicy.InvalidatedMessage);
                }
                recordDispatch();
                authorized = true;
            }
        });
        if (!authorized) throw new ProviderRefusedException("The effect returned before the checked handoff.");
    }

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

    private Problem? CheckPreparedEffectReview(ChangeClaim claim, JsonObject intent, Problem? problem)
    {
        RecordEnvelope? stopped = claim.StoppedIntent;
        EffectReviewPreparation preparation = claim.EffectPreparation!;
        if (stopped is not null && preparation.Pins is null)
            throw InvalidateEffectReview(claim);
        if (problem is not null && !ChangeExposureProblem(problem))
        {
            if (stopped is not null && claim.EffectPreparationChanged) throw InvalidateEffectReview(claim);
            return problem;
        }
        if (stopped is null && !ChangeExposureProblem(problem)) return problem;

        JsonObject target = intent["target"]!.AsObject();
        PinEffectReview(target, preparation);
        if (stopped is not null)
        {
            EffectStopIdentity.KeepPredecessor(stopped, target);
            if (!claim.EffectPreparationChanged && KeepsStoppedTarget(stopped, EstateServiceValues.Element(target))
                && !WidenedChangeExposure(stopped, intent, retainEarlierFacts: false))
                return problem;

            PersistEffectInvalidation(claim);
            RetainChangeExposure(stopped.Body.GetProperty("exposure"), intent["exposure"]!.AsObject());
            intent["identity"] = EffectStopIdentity.Replacement(claim.StopBaseIdentity!, stopped.Id);
            EffectStopIdentity.PinPredecessor(stopped, target);
            intent["evidence"]!.AsArray().Add(new JsonObject
            {
                ["summary"] = "The prepared effect or its exposure changed after the operator's review.",
                ["hash"] = stopped.ComputedHash, ["location"] = stopped.ExpectedPath,
            });
        }
        else
        {
            FinishChange(claim, "known-failure", OutwardStopMessage(problem!.Code));
            EstateModel model = session.Load();
            RecordEnvelope predecessor = model.ById[model.Chain(model.ById[claim.Written.Id])[0]];
            EffectStopIdentity.PinPredecessor(predecessor, target);
        }
        throw new ChangeExposureStopException(RecordChangeExposureStop(claim.Configuration, claim.By, intent, openingPayload: null));
    }

    private void PersistEffectInvalidation(ChangeClaim claim)
    {
        lock (gate)
        {
            RecordEnvelope current = session.Load().ById[claim.Written.Id];
            if (EffectReviewPolicy.ApprovalInvalidated(current)) return;
            RecordWritten written = StoreEffectInvalidation(current, claim.By);
            claim.Body["target"] = JsonNode.Parse(current.Body.GetProperty("target").GetRawText());
            claim.Body["target"]![EffectReviewPolicy.InvalidatedField] = "true";
            claim.Body["status"] = "known-failure";
            claim.Written = written;
            ClientOperationActivity.Wrote(written.Id, ChangeStopStep(claim));
        }
    }

    internal RecordWritten StoreEffectInvalidation(RecordEnvelope current, string by)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            RequireChangeStopOperator(model, by);
            if (model.Latest(current).Reference != current.Reference || EstateModel.BodyString(current, "dispatchedAt") is not null)
                throw new ProviderRefusedException("The effect can no longer be invalidated before dispatch.");
            JsonObject body = JsonNode.Parse(current.Body.GetRawText())!.AsObject();
            body["target"]![EffectReviewPolicy.InvalidatedField] = "true";
            body["status"] = "known-failure";
            body["observed"] = new JsonObject { ["summary"] = EffectReviewPolicy.InvalidatedMessage, ["at"] = Now() };
            WriteOutcome written = NewRecord(new("operation", by, EstateServiceValues.Element(body), current.Subject?.ToString(), current.Id));
            return written.Written ?? throw new ChangeWriteException(written.Problem!);
        }
    }

    private ProviderRefusedException InvalidateEffectReview(ChangeClaim claim)
    {
        PersistEffectInvalidation(claim);
        return new(EffectReviewPolicy.InvalidatedMessage + " Cancel the held intent before requesting a fresh checked effect.");
    }
}
