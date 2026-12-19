// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private bool RenderOnlyEffect(RecordEnvelope operation) =>
        EffectReviewPolicy.IsRenderOnly(operation) || Providers.DeclaresRenderOnlyEffect(operation);

    private bool HasReviewedExit(RecordEnvelope operation) =>
        EffectReviewPolicy.PinnedExit(operation) is { } exit && ReviewProviderFor(operation)?.ReviewedExit(operation.Body) == exit;

    private static bool ReviewedEffectLifecycle(RecordEnvelope operation) => EffectReviewPolicy.IsRequired(operation);

    private static bool CancelsBeforeDispatch(RecordEnvelope revision) =>
        EstateModel.BodyString(revision, "status") == "canceled" && !EffectStopIdentity.HasDispatchEvidence(revision);

    private RecordEnvelope? GuardedEffectRevision(EstateModel model, RecordEnvelope record)
    {
        if (record is not { Type: "operation", Supersedes: { } supersedes }
            || !model.ById.TryGetValue(supersedes, out RecordEnvelope? prior)) return null;
        RecordEnvelope stop = model.ById[model.Chain(prior)[0]];
        if (!OutwardExposure.IsStop(stop)) return null;
        return CancelsBeforeDispatch(record) || (ReviewedEffectLifecycle(stop) || RenderOnlyEffect(stop) || UnclassifiedEffectStop(stop))
            && (EffectStopIdentity.HasDispatchEvidence(record) || EffectStopIdentity.HasDispatchEvidence(prior)
                || EstateModel.BodyString(record, "status") == "observed-success") ? stop : null;
    }

    private static bool KeepsHeldEffectPins(RecordEnvelope earlier, RecordEnvelope revision) =>
        KeepsEffectIdentity(earlier, revision) && earlier.Subject == revision.Subject
        && RunExposure.Child(revision.Body, "exposure") is { ValueKind: JsonValueKind.Object } exposure
        && JsonElement.DeepEquals(RunExposure.Child(earlier.Body, "exposure"), exposure)
        && KeepsEffectTarget(earlier, revision);

    private static bool KeepsEffectIdentity(RecordEnvelope earlier, RecordEnvelope revision) =>
        EstateModel.BodyString(earlier, "identity") == EstateModel.BodyString(revision, "identity")
        && EstateModel.BodyString(earlier, "provider") == EstateModel.BodyString(revision, "provider")
        && EstateModel.BodyString(earlier, "action") == EstateModel.BodyString(revision, "action");

    private static bool KeepsEffectTarget(RecordEnvelope earlier, RecordEnvelope revision) =>
        RunExposure.Child(revision.Body, "target") is { ValueKind: JsonValueKind.Object } target
        && earlier.Body.GetProperty("target").EnumerateObject().All(pin =>
            target.TryGetProperty(pin.Name, out JsonElement value) && JsonElement.DeepEquals(pin.Value, value));

    private static bool ClaimsExactTarget(RecordEnvelope stop, RecordEnvelope dispatch) =>
        RunExposure.Child(dispatch.Body, "target") is { ValueKind: JsonValueKind.Object } target
        && JsonElement.DeepEquals(stop.Body.GetProperty("target"), target);

    private static bool HeldEffectRevisionChanged(EstateModel model, RecordEnvelope stop, RecordEnvelope record)
    {
        RecordEnvelope current = model.Latest(stop);
        return current.Id != record.Supersedes || !KeepsHeldEffectPins(current, record);
    }

    private static string StaleEffectRevision(RecordEnvelope record) => CancelsBeforeDispatch(record)
        ? "The stopped effect changed before its cancellation could be stored. Refresh the held items."
        : "The stopped effect changed before its outcome could be stored. Refresh the held items.";

    private static bool EffectOperatorAt(EstateModel model, RecordEnvelope record, bool signed = true) =>
        model.HasRoleAt(record.By, Roles.Operator, record) && GoalRules.IsPerson(model, record.By)
        && (!signed || SignatureChecks.IsAuthentic(model, record));

    private bool ObservedEffectCancellation(EstateModel model, RecordEnvelope cancellation, EffectAttemptState? evidence)
    {
        if (!CancelsBeforeDispatch(cancellation) || GuardedEffectRevision(model, cancellation) is not { } stop
            || evidence != EffectAttemptState.NeverDispatched
            || !KeepsHeldEffectPins(stop, cancellation) || !EffectStopIdentity.Verified(model, cancellation)
            || !EffectOperatorAt(model, cancellation, signed: ReviewedEffectLifecycle(stop))
            || EffectStopIdentity.MayHaveDispatched(model, cancellation, candidate => LegacyEffectPredecessor(model, candidate)))
            return false;

        ExposureOrigins origins = runAdmission.Origins(model);
        return ReviewedEffectLifecycle(stop) || Providers.DeclaredEffectReview(stop) is not null
            ? origins.ObservedWithoutExposure(cancellation)
            : origins.CanEstablishHumanOrigin(cancellation);
    }

    private bool CountsEffectCancellation(EstateModel model, RecordEnvelope cancellation) =>
        CancelsBeforeDispatch(cancellation) && EffectStopIdentity.Verified(model, cancellation)
        && model.Latest(cancellation).Reference == cancellation.Reference
        && DispositionOf(model, model.ById[model.Chain(cancellation)[0]]).State == EffectState.Canceled;

    private bool HasExactEffectWriteReceipt(RecordEnvelope root, RecordEnvelope revision) =>
        EffectStopIdentity.SameSubject(root.Subject, revision.Subject)
        && KeepsEffectIdentity(root, revision) && KeepsEffectTarget(root, revision)
        && ExposureWriteReceipts.Read(session.Home, session.Manifest.Estate, revision) is not null;

    private bool VerifiedEffectFailure(EstateModel model, RecordEnvelope root, RecordEnvelope revision, EffectAttemptState? evidence)
    {
        if (!OutwardExposure.IsStop(root) || !EffectReviewPolicy.ApprovalInvalidated(revision))
            return HasExactNonDispatchEvidence(model, root, revision, evidence);

        // A signed invalidation retires the rendering. The original attempt still needs an independent fence.
        return revision.Supersedes is not null && KeepsHeldEffectPins(root, revision)
            && RunExposure.Text(RunExposure.Child(revision.Body, "observed"), "summary") == EffectReviewPolicy.InvalidatedMessage
            && evidence == EffectAttemptState.NeverDispatched
            && (revision.Signatures.Count > 0 ? SignatureChecks.IsAuthentic(model, revision)
                : root.Signatures.Count == 0 && HasExactEffectWriteReceipt(root, revision));
    }

    private bool HasExactNonDispatchEvidence(EstateModel model, RecordEnvelope root, RecordEnvelope revision, EffectAttemptState? evidence) =>
        model.Chain(revision)[0] == root.Id && EffectStopIdentity.Verified(model, root)
        && EffectStopIdentity.Verified(model, revision) && HasExactEffectWriteReceipt(root, revision)
        && evidence == EffectAttemptState.NeverDispatched;

    private bool ObservedPredecessorCancellation(EstateModel model, RecordEnvelope root, RecordEnvelope cancellation,
        EffectAttemptState? evidence) =>
        (OutwardExposure.IsStop(root) ? ObservedEffectCancellation(model, cancellation, evidence)
            : HasExactNonDispatchEvidence(model, root, cancellation, evidence))
        && EffectOperatorAt(model, cancellation)
        && runAdmission.Origins(model).ObservedWithoutExposure(cancellation);

    // The proposal is checked against the same tree that stores its write receipt and revision.
    private string? HeldEffectWriteProblem(EstateModel model, RecordEnvelope stop, RecordEnvelope record,
        IReadOnlyList<ExposureOrigins.Evidence> exposure)
    {
        if (ActingRefusal.BeforeActing(model, "recording an outcome for the held effect") is { } invalid) return invalid.Message;
        EffectDisposition disposition = DispositionOf(model, stop);
        bool cancel = CancelsBeforeDispatch(record);
        if (HeldEffectRevisionChanged(model, stop, record)) return StaleEffectRevision(record);
        if (exposure.Count != 0 && cancel)
            return "Cancel the stopped effect from a person's session outside the open reading run.";
        if (!model.HasRole(record.By, Roles.Operator) || !EffectOperatorAt(model, record, signed: !cancel || ReviewedEffectLifecycle(stop))
            || exposure.Count != 0)
            return "Record the held effect's outcome from an eligible human operator's session outside any open reading run.";

        if (cancel)
            return EffectCancellationProblem(model, stop, record.By, disposition);

        if (UnclassifiedEffectStop(stop)) return EffectReviewPolicy.CommandLineWithPack;
        if (RenderOnlyEffect(stop)) return "This effect is held for rendering only. Dispatch and settlement are unavailable.";
        if (!HasReviewedExit(stop)) return "The exact reviewed exit declared for this held effect is unavailable.";
        if (EstateModel.BodyString(record, "status") == "dispatched")
        {
            if (disposition.State != EffectState.Active || disposition.Evidence != EffectAttemptState.NeverDispatched
                || !ClaimsExactTarget(stop, record)
                || CurrentOutwardStopRequest(model, stop, record.By) is not { } request
                || HeldEffectFor(model, request) is not { } exact || EffectApprovalProblem(model, record.By, exact) is not null
                || !DispatchApprovalVerified(model, stop, record, runAdmission.Origins(model), request))
                return "A dispatch claim needs the current operator's verified exact approval of this held effect.";
            return null;
        }

        ExposureOrigins origins = runAdmission.Origins(model);
        if (disposition.State != EffectState.PossibleDispatch
            || VerifiedEffectDispatch(model, stop, disposition.Current, origins) is not { } dispatch
            || !KeepsEffectDispatch(dispatch, record))
            return "The original approved dispatch could not be verified. Reconcile the exact held effect before recording its outcome.";
        return EstateModel.BodyString(record, "status") == "observed-success"
            && !PackVerifiesSettlement(model, stop, dispatch, record, AttemptEvidenceFor(model, stop, record))
            ? "The Domain Pack could not verify the outcome from the original provider." : null;
    }

    private bool VerifiedEffectSettlement(EstateModel model, RecordEnvelope stop, RecordEnvelope settlement, AttemptEvidence evidence)
    {
        ExposureOrigins origins = runAdmission.Origins(model);
        return HasReviewedExit(stop) && EffectOperatorAt(model, settlement) && origins.ObservedWithoutExposure(settlement)
            && VerifiedEffectDispatch(model, stop, settlement, origins) is { } dispatch
            && PackVerifiesSettlement(model, stop, dispatch, settlement, evidence);
    }

    private static bool KeepsEffectDispatch(RecordEnvelope dispatch, RecordEnvelope revision) =>
        KeepsHeldEffectPins(dispatch, revision)
        && EstateModel.BodyString(dispatch, "dispatchedAt") == EstateModel.BodyString(revision, "dispatchedAt");

    private static RecordEnvelope? VerifiedEffectDispatch(EstateModel model, RecordEnvelope stop, RecordEnvelope current, ExposureOrigins origins)
    {
        RecordEnvelope[] chain = [.. model.Chain(current).Select(id => model.ById[id])];
        int first = Array.FindIndex(chain, EffectStopIdentity.HasDispatchEvidence);
        if (first < 1 || chain.Take(first).Any(revision => CancelsBeforeDispatch(revision) || EffectReviewPolicy.ApprovalInvalidated(revision))) return null;
        RecordEnvelope dispatch = chain[first];
        if (EstateModel.BodyString(dispatch, "status") != "dispatched" || !EffectStopIdentity.Verified(model, dispatch)
            || !KeepsHeldEffectPins(stop, dispatch) || !ClaimsExactTarget(stop, dispatch)
            || !EffectOperatorAt(model, dispatch) || !origins.ObservedWithoutExposure(dispatch)
            || !DispatchApprovalVerified(model, stop, dispatch, origins)) return null;
        return chain.Skip(first + 1).All(revision => KeepsEffectDispatch(dispatch, revision)
            && EstateModel.BodyString(revision, "status") is not ("canceled" or "dispatched")) ? dispatch : null;
    }

    private static bool DispatchApprovalVerified(EstateModel model, RecordEnvelope stop, RecordEnvelope dispatch,
        ExposureOrigins origins, RecordEnvelope? currentRequest = null)
    {
        foreach (RecordEnvelope close in model.OfType("operator-request-close"))
        {
            if (close.By != dispatch.By || EstateModel.BodyString(close, "outcome") != "done"
                || !RunExposure.Items(RunExposure.Child(dispatch.Body, "evidence")).Any(item =>
                    RunExposure.Text(item, "hash") == close.ComputedHash && RunExposure.Text(item, "location") == close.ExpectedPath)
                || !EffectStopIdentity.Verified(model, close) || !GoalRules.Before(close, dispatch) || !EffectOperatorAt(model, close)
                || close.Subject is not { Type: "operator-request" } subject
                || !model.ById.TryGetValue(subject.Id, out RecordEnvelope? request) || request.Reference != subject
                || request.Subject != stop.Reference || EstateModel.BodyString(request, "to") != close.By
                || !EffectStopIdentity.Verified(model, request) || currentRequest is not null && currentRequest.Reference != subject)
                continue;
            if (origins.CanCut(close)) return true;
        }
        return false;
    }

    private bool PackVerifiesSettlement(EstateModel model, RecordEnvelope stop, RecordEnvelope dispatch, RecordEnvelope settlement,
        AttemptEvidence evidence)
    {
        if (evidence.Authoritative) return evidence.State == EffectAttemptState.ObservedSuccess;
        try { return ReviewProviderFor(stop)?.VerifySettlement(session.Home, session.Manifest.Estate, model, stop, dispatch, settlement) == true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ObjectCorruptedException)
        {
            return false;
        }
    }
}
