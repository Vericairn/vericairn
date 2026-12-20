// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private bool RecordedCutCounts(EstateModel model, RecordEnvelope judgment, RecordEnvelope? subject)
    {
        if (judgment.Format < 3) return true;
        if (EstateModel.BodyString(judgment, CutRendering.Field) is not null)
            return (subject?.Type != "operator-request" || judgment.Subject == subject.Reference)
                && runAdmission.Origins(model).CanCut(judgment);
        if (subject is null) return true;

        ExposureOrigins origins = runAdmission.Origins(model);
        if (ExposedForJudgment(origins, subject)) return false;
        return subject.Type != "operator-request" || subject.Subject is not { } pin
            || model.ById.GetValueOrDefault(pin.Id) is not { } target || target.Reference != pin
            || !OutwardExposure.IsStop(target) && !ExposedForJudgment(origins, target);
    }

    // The writer has already observed the exact rendering on the signing device. It checks it again before
    // publication and retains it by exact record reference in the write receipt.
    private bool ProposedCutCounts(EstateModel model, RecordEnvelope judgment, RecordEnvelope? subject) =>
        Vericairn.Records.Estate.OperatorRequests.IsClosure(judgment) && subject is { Type: "operator-request" }
        && EstateModel.BodyString(judgment, CutRendering.Field) is string hash
            ? judgment.Subject == subject.Reference && renderedCuts.TryGetValue(judgment, out RenderedCut? reviewed) && reviewed.Hash == hash
            : RecordedCutCounts(model, judgment, subject);

    private static bool ExposedForJudgment(ExposureOrigins origins, RecordEnvelope record) => RunExposure.OutsideOriginal(record)
        || origins.Of(record).Any(origin => origin.Reads && (origin.Run is not null
            || origin.Source.StartsWith("unlaunched session ", StringComparison.Ordinal)));

    // Callers check that every current review of the exact revision passes. A held listing also asks whether an outside-derived
    // result has a passing rendered operator review independently of any failing review. Null means there is no qualifying cut.
    private RecordEnvelope[]? PassingReviewBasis(EstateModel model, RecordEnvelope subject, RecordEnvelope[] reviews, Lazy<ExposureOrigins> origins)
    {
        if (subject.Type != "result" || (model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat) < 3
            || !ExposedForJudgment(origins.Value, subject))
            return reviews;

        ExposureOrigins exposure = origins.Value;
        RecordEnvelope[] cuts = [.. reviews.Where(review => EstateModel.BodyString(review, "outcome") == "pass"
            && model.HasRoleAt(review.By, Roles.Operator, review) && exposure.CanCut(review))];
        return cuts.Length == 0 ? null : cuts;
    }

    private Problem? CutBasisProblem(EstateModel model, RecordEnvelope proposed, bool checkInstructions = true)
    {
        if (proposed.Format < 3) return null;
        if (Vericairn.Records.Estate.OperatorRequests.IsClosure(proposed)
            && proposed.Subject is { Type: "operator-request" } requestPin
            && model.ById.GetValueOrDefault(requestPin.Id) is { } request && request.Reference == requestPin
            && EstateModel.BodyString(proposed, CutRendering.Field) is null && !RecordedCutCounts(model, proposed, request))
        {
            if (checkInstructions && InstructionClosureProblem(model, proposed) is string instructions)
                return new("rejected", instructions, [new("error", "operator-request.instructions", proposed.ExpectedPath, instructions)]);
            const string reason = "Closing this exposure request requires the exact rendering and verified presence from its signing device.";
            return new("presence-required", reason, [new("error", "operator-request.cut-required", proposed.ExpectedPath, reason)]);
        }

        if (proposed.Type == "acceptance" && proposed.Subject is { } subject
            && model.ById.GetValueOrDefault(subject.Id) is { } target && target.Reference == subject
            && proposed.Body.TryGetProperty("basis", out JsonElement basis) && basis.ValueKind == JsonValueKind.Array)
        {
            if (AcceptanceType.BasisOutcomeFinding(model, proposed, proposed.ExpectedPath) is { } outcome)
                return new("rejected", outcome.Message, [new("error", outcome.Code, outcome.Location, outcome.Message)]);
            ExposureOrigins? origins = null;
            foreach (JsonElement reference in basis.EnumerateArray())
            {
                if (reference.ValueKind != JsonValueKind.String || reference.GetString() is not string id
                    || model.ById.GetValueOrDefault(id) is not { Type: "review" } review) continue;

                origins ??= runAdmission.Origins(model);
                if (EstateModel.BodyString(review, CutRendering.Field) is null && !ExposedForJudgment(origins, target)) continue;

                if (review.Subject != subject || !model.IsCurrent(review) || !origins.CanCut(review))
                    return CutBasisRefusal(proposed, "acceptance.cut-basis", $"Basis review {id} does not establish a current rendered cut for the exact accepted revision.");
            }
        }
        else if (proposed.Type == "estate-policy")
        {
            RecordEnvelope? previous = proposed.Supersedes is string prior ? model.ById.GetValueOrDefault(prior) : null;
            if (!EstatePolicyType.RequiresApproval(proposed, previous)) return null;

            RecordEnvelope[] approvals = [.. PolicyRequirements.ExactApprovals(model, proposed, previous)];
            // The record type reports a missing or mismatched exact approval, including its signature requirement.
            if (approvals.Length == 0) return null;

            ExposureOrigins origins = runAdmission.Origins(model);
            if (approvals.Any(decision => model.IsCurrent(decision) && origins.CanCut(decision))) return null;

            return CutBasisRefusal(proposed, "policy.cut-approval",
                "The exact policy approval does not have a current rendered cut observed by this runtime.");
        }

        return null;
    }

    private static Problem CutBasisRefusal(RecordEnvelope proposed, string code, string reason) => new("rejected",
        reason + " Read the exact material and record a new presence-signed judgment with this runtime.",
        [new("error", code, proposed.ExpectedPath + "#body.basis", reason)]);
}
