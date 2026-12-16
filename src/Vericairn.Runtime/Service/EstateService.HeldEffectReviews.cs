// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Requests = Vericairn.Records.Estate.OperatorRequests;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const int DesktopEffectReviewByteLimit = 512 * 1024;
    private const int CompleteEffectReviewByteLimit = 32 * 1024 * 1024;
    private const string HeldEffectEstateRepair = "Resolve the estate's record errors and refresh the held items.";

    private sealed record HeldEffectRequest(RecordEnvelope Request, RecordEnvelope Operation, IEffectReviewProvider? Provider);

    private HeldEffectRequest? HeldEffectFor(EstateModel model, RecordEnvelope request)
    {
        if (request is not { Type: "operator-request", Subject: { Type: "operation" } pin }
            || !model.ById.TryGetValue(pin.Id, out RecordEnvelope? operation) || operation.Reference != pin)
            return null;
        IEffectReviewProvider? provider = ReviewProviderFor(operation);
        if (provider?.Policy(operation) is not null) return new(request, operation, provider);
        return RequiresEffectReview(operation) ? new(request, operation, null) : null;
    }

    private bool RequiresEffectReview(RecordEnvelope operation) =>
        EffectReviewPolicy.IsRequired(operation) || RequiresRegisteredEffectReview(operation)
        || Providers.HasEffectReviewConflict(operation);

    private bool WantsExactEffectReview(RecordEnvelope operation) =>
        RequiresEffectReview(operation) || ReviewProviderFor(operation)?.Policy(operation) is not null;

    private EffectReviewStop? DescribeHeldEffect(EstateModel model, string by, HeldEffectRequest stop, EffectDisposition? state = null)
    {
        EffectDisposition disposition = state ?? DispositionOf(model, stop.Operation);
        if (!disposition.Holds) return null;
        EffectReviewStop? route = stop.Provider?.DescribeStop(model, stop.Operation, by);
        if (route is not null && RenderOnlyEffect(stop.Operation))
            route = route with { Resume = null, ReviewProblem = route.ReviewProblem ?? "The effect is held for rendering only." };
        if (disposition.Reconciliation)
            return new(route?.Title ?? "Held effect", null, null, disposition.Reason,
                Reconcile: disposition.State is EffectState.PossibleDispatch or EffectState.UnverifiedSettlement ? route?.Reconcile ?? "" : "");
        if (disposition.State == EffectState.PreparationInterrupted)
            return Refused(disposition.Reason);
        if (Providers.HasEffectReviewConflict(stop.Operation))
            return Refused(EffectReviewPolicy.ConflictingDeclarationsMessage);
        if (EffectReviewPolicy.PreparationRefusal(stop.Operation) is { } refusal)
            return Refused(route?.ReviewProblem is { } reason ? reason + " " + refusal : refusal);
        if (route is not null) return route with { Reconcile = null };
        return stop.Provider is null
            ? new("Held effect", null, null, "Restore the Domain Pack for this effect, then refresh the held items.")
            : new("Held effect", null, null, "The Domain Pack supplies no checked route for this effect.");

        EffectReviewStop Refused(string reason) =>
            (route ?? new("Held effect", null, null)) with { Resume = null, ReviewProblem = reason, PreviewWhileHeld = false };
    }

    private Problem? EffectApprovalProblem(EstateModel model, string by, HeldEffectRequest stop)
    {
        if (!model.IsCurrent(stop.Request) || !model.Counts(stop.Request) || EstateModel.BodyString(stop.Request, "to") != by)
            return new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []);
        EffectDisposition state = DispositionOf(model, stop.Operation);
        EffectReviewStop? disposition = DescribeHeldEffect(model, by, stop, state);
        if (disposition is null) return new("refused", state.Reason, []);
        if (disposition.Reconcile is { } reconcile)
            return new("refused", (disposition.ReviewProblem ?? "The original effect needs reconciliation.")
                + (reconcile.Length == 0 ? "" : "\n" + reconcile), []);
        if (!disposition.PreviewWhileHeld && disposition.ReviewProblem is null && !string.IsNullOrWhiteSpace(disposition.Resume)) return null;

        string reason = disposition.ReviewProblem ?? "There is no checked resume route for this effect.";
        (string? cancel, string? wait) = HeldEffectCancellation(model, by, disposition.Cancel, disposition.CancellationProblem);
        return new("refused", (disposition.PreviewWhileHeld ? "Approval is unavailable. " : "Exact review unavailable. ") + reason
            + (cancel is not null ? " Cancel the held intent with this command.\n" + cancel : wait is not null ? " " + wait : ""), []);
    }

    private IEnumerable<OperatorHeldItem> HeldEffects(EstateModel model, string by)
    {
        foreach (RecordEnvelope request in model.Current("operator-request"))
        {
            if (EstateModel.BodyString(request, "to") != by || !EffectStopIdentity.Verified(model, request)
                || HeldEffectFor(model, request) is not { } stop || !HeldEffectRootReadable(model, stop.Operation))
                continue;

            EffectDisposition state = DispositionOf(model, stop.Operation);
            if (DescribeHeldEffect(model, by, stop, state) is { } disposition)
                yield return InspectHeldEffect(model, by, stop, disposition, state: state).Item;
        }

        foreach (OperatorHeldItem pending in PendingHeldEffects(model, by)) yield return pending;
    }

    private IEnumerable<OperatorHeldItem> PendingHeldEffects(EstateModel model, string? by)
    {
        string? addressed = OutwardRequestOperator(model);
        if (addressed is not null && by is not null && by != addressed) yield break;
        foreach (RecordEnvelope operation in model.OfType("operation"))
        {
            if (operation.Supersedes is not null || !OutwardExposure.IsStop(operation)
                || (EffectRequestDestination(operation) is null && !WantsExactEffectReview(operation))
                || !HeldEffectRootReadable(model, operation)) continue;
            EffectDisposition state = DispositionOf(model, operation);
            if (!state.Holds) continue;

            RecordEnvelope[] roots = [.. OperatorRequestType.StopRequestRoots(model, operation)];
            RecordEnvelope? request = roots.FirstOrDefault(root => HeldEffectRootReadable(model, root))
                ?? roots.FirstOrDefault(root => SignatureChecks.IsAuthentic(model, root)
                    && ActorRefusal(model, EstateModel.BodyString(root, "to")) is not null);
            if (request is not null && CanSeeEffectRequest(model, request) && (by is null || EstateModel.BodyString(request, "to") == by))
                continue;

            bool reassignRequest = request is not null && ActorRefusal(model, EstateModel.BodyString(request, "to")) is not null;
            yield return OperationOnlyHeldEffect(model, addressed, operation, state, request is not null, reassignRequest);
        }
    }

    private static bool HeldEffectRootReadable(EstateModel model, RecordEnvelope root) =>
        EffectStopIdentity.Verified(model, root) || RunExposureStatus.ValidRoot(model, root);

    // Operation status is independently readable. Request wording and custody remain with the addressed operator.
    private bool CanSeeEffectRequest(EstateModel model, RecordEnvelope request)
    {
        string? addressed = EstateModel.BodyString(request, "to");
        return ActorRefusal(model, addressed) is null
            && (requestDevice.Value is not { Closed: false } device
                || RequestDeviceRefusal(model) is null && Standing(model, device.Device)?.Principal == addressed);
    }

    private OperatorHeldItem OperationOnlyHeldEffect(EstateModel model, string? by, RecordEnvelope operation,
        EffectDisposition state, bool requestOutsideAudience = false, bool reassignRequest = false)
    {
        EffectReviewStop? route = ReviewProviderFor(operation)?.DescribeStop(model, operation, by ?? operation.By);
        string audienceReason = reassignRequest ? "The held operation needs a request for the current operator."
            : "The request is available to its addressed operator.";
        string details = state.State == EffectState.Active
            ? requestOutsideAudience ? audienceReason : "The effect is held while its operator request is pending."
            : state.Reason;
        string next = state.State == EffectState.UnverifiedLineage ? "Reconcile the original operation's record lineage and refresh the held items."
            : by is null ? "A current human operator is needed to record its request."
            : model.Findings.HasErrors ? HeldEffectEstateRepair
            : state.Reconciliation && !state.Replaceable ? "Reconcile the original operation before preparing another effect."
            : reassignRequest ? "Ask the original producer to prepare a replacement for the current operator."
            : requestOutsideAudience ? "Ask the addressed operator to review the operation."
            : "Retry the original preparation to repair the request.";
        JsonElement exposure = RunExposure.Child(operation.Body, "exposure");
        string? packReason = Providers.DescribeEffectRequest(operation)?.Reason ?? route?.ReviewProblem;
        string? signedStop = StopCode(exposure) is { } code ? $"Recorded stop {code}." : null;
        string reason = string.Join(' ', new[] { details, packReason, signedStop, EffectReviewPolicy.PreparationRefusal(operation) }
            .OfType<string>().Select(EffectReviewText.Bounded));
        return new("operation:" + operation.Id, OperatorHeldItem.EffectStop, null, route?.Title ?? "Held effect", operation.Type,
            new(operation.Id, operation.ComputedHash), state.Reconciliation ? OperatorHeldItem.EffectReconcile : OperatorHeldItem.EffectUnavailable,
            EffectHoldDetail(operation, reason), next, [])
        {
            Availability = requestOutsideAudience ? "request-audience-unavailable" : state.Reconciliation ? "reconciliation" : "request-pending",
            NextStepKind = "guidance",
        };
    }

    private (OperatorHeldItem Item, CutRendering? Rendering) InspectHeldEffect(EstateModel model, string by, HeldEffectRequest stop,
        EffectReviewStop disposition, bool complete = false, EffectDisposition? state = null)
    {
        (RecordEnvelope request, RecordEnvelope operation, IEffectReviewProvider? provider) = stop;
        state ??= DispositionOf(model, operation);
        string reason;
        string next;
        string status;
        bool canInspect = !model.Findings.HasErrors;
        RecordEnvelope[] closures = canInspect ? [.. Requests.Closures(model, request)] : [];
        bool actionable = canInspect && disposition.Reconcile is null && provider is not null
            && disposition.ReviewProblem is null && disposition.Resume is { Length: > 0 };
        CutRead? read = null;
        bool approved = actionable && closures.Length > 0 && CurrentOutwardStopApproval(model, operation, by,
            render: close => (read ??= ReadCut(model, CutRendering.DraftOf(close))).Rendering?.Hash) is not null;
        if (canInspect && !approved && disposition.Reconcile is null && provider is not null && (disposition.PreviewWhileHeld || actionable))
            read ??= ReadHeldEffect(model, by, request, complete);
        bool invalidated = disposition.Reconcile is null && state.State == EffectState.PreparationInterrupted;
        if (invalidated)
        {
            disposition = disposition with { Resume = null, ReviewProblem = EffectReviewPolicy.InvalidatedMessage, PreviewWhileHeld = false };
            read = null;
            approved = false;
        }
        bool desktopOverflow = read?.Availability == CutAvailability.CustodyTooLarge
            || read?.Rendering is { } desktopCandidate && !FitsDesktopPreview(desktopCandidate);
        if (!complete && read?.Availability == CutAvailability.CustodyTooLarge)
            read = ReadHeldEffect(model, by, request, complete: true);
        CutRendering? rendering = closures.Length == 0 || disposition.PreviewWhileHeld ? read?.Rendering : null;
        string? nextKind;
        bool? previewAvailable = null;
        string CompleteRead() => "The complete rendering exceeds Workbench's preview limit. On the runtime's desktop, run "
            + $"vericairn operator act --review-request {request.Id} --device <device-id> --by {by} to read it.";
        if (disposition.Reconcile is { } reconcile)
        {
            reason = disposition.ReviewProblem ?? "The original effect may have taken effect. Reconcile its outcome by observation.";
            status = OperatorHeldItem.EffectReconcile;
            if (state.State == EffectState.UnverifiedLineage)
            {
                next = "Reconcile the original operation's record lineage and refresh the held items.";
                nextKind = "guidance";
            }
            else if (canInspect && reconcile.Length == 0 && state.State == EffectState.ReplacementInterrupted)
            {
                next = "Retry the original preparation to finish recording the replacement.";
                nextKind = "guidance";
            }
            else if (canInspect && reconcile.Length == 0)
            {
                next = "Reconcile the original operation before preparing another effect.";
                nextKind = "guidance";
            }
            else
            {
                next = canInspect ? reconcile : HeldEffectEstateRepair;
                nextKind = canInspect ? "command" : "guidance";
            }
        }
        else if (!canInspect)
        {
            reason = disposition.ReviewProblem ?? "The effect remains held.";
            status = OperatorHeldItem.EffectUnavailable;
            next = HeldEffectEstateRepair;
            nextKind = "guidance";
        }
        else if (disposition.PreviewWhileHeld && provider is not null)
        {
            previewAvailable = rendering is not null ? !desktopOverflow : null;
            string previewDetail = rendering is null
                ? "Exact review unavailable. " + (read?.Problem
                    ?? "The complete rendering could not be verified from its pinned records and custody material.")
                : desktopOverflow ? CompleteRead() : "The exact recorded material is available on the runtime's desktop.";
            reason = (disposition.ReviewProblem ?? "The effect remains held.") + " " + previewDetail;
            status = OperatorHeldItem.EffectUnavailable;
            (next, nextKind) = Cancellation();
        }
        else if (approved && disposition.Resume is { } resume)
        {
            reason = "The exact approval is recorded. A checked resume is required.";
            status = OperatorHeldItem.EffectResume;
            next = resume;
            nextKind = "command";
        }
        else if (disposition.ReviewProblem is null && disposition.Resume is { Length: > 0 } && provider is not null
            && closures.Length == 0 && rendering is not null)
        {
            previewAvailable = !desktopOverflow;
            reason = previewAvailable.Value ? "The exact approval material is available for review."
                : CompleteRead();
            status = OperatorHeldItem.EffectReview;
            next = $"vericairn --embedded operator done {request.Id} --by {by} --expected {request.ComputedHash}";
            nextKind = "command";
        }
        else
        {
            string unavailable = disposition.ReviewProblem ?? (string.IsNullOrWhiteSpace(disposition.Resume)
                ? "There is no checked resume route for this effect."
                : read?.Problem
                    ?? (closures.Length > 0 ? "The request closed without a valid rendered approval."
                        : "The complete rendering could not be verified from its pinned records and custody material."));
            reason = "Exact review unavailable. " + unavailable;
            status = OperatorHeldItem.EffectUnavailable;
            (next, nextKind) = Cancellation();
        }

        return (new("request:" + request.Id, OperatorHeldItem.EffectStop, null, disposition.Title, request.Type,
            new(request.Id, request.ComputedHash), status, EffectHoldDetail(operation, reason), next, [])
        {
            LocalPreviewAvailable = previewAvailable, NextStepKind = nextKind,
            Availability = invalidated ? "invalidated" : state.Reconciliation ? "reconciliation"
                : read?.Code ?? (EffectReviewPolicy.PreparationRefusal(operation) is null ? null : "preparation-unavailable"),
        }, rendering);

        (string Next, string? Kind) Cancellation()
        {
            (string? cancel, string? wait) = HeldEffectCancellation(model, by, disposition.Cancel, disposition.CancellationProblem);
            if (cancel is not null) return (cancel, "command");
            if (wait is not null) return (wait, "guidance");
            return read?.Availability == CutAvailability.ExportTooLarge
                ? ("Ask the Domain Pack maintainer how to prepare material within the signed export limit.", "guidance")
                : ("", null);
        }
    }

    private static string EffectHoldDetail(RecordEnvelope operation, string reason)
    {
        // Signed exposure facts are bounded here. Custody content is sent only by the local exact review.
        JsonElement exposure = RunExposure.Child(operation.Body, "exposure");
        IEnumerable<string> facts = RunExposure.Items(RunExposure.Child(exposure, "facts"))
            .Where(fact => RunExposure.Text(fact, "state") != "absent")
            .Select(fact => EffectReviewText.Bounded($"{RunExposure.Text(fact, "kind")} {RunExposure.Text(fact, "name")} is {RunExposure.Text(fact, "state")}."))
            .Distinct(StringComparer.Ordinal).Take(8);
        return string.Join('\n', new[] { $"Operation {operation.Id} at {operation.ComputedHash}.", reason }.Concat(facts));
    }

    // The close draft defines the canonical rendering. Serving these bytes does not prepare or sign a close.
    private CutRead ReadHeldEffect(EstateModel model, string by, RecordEnvelope request, bool complete)
    {
        CutRead read = ReadCut(model,
            new("operator-request-close", by, JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference),
            complete ? EffectReviewPolicy.MaximumCustodyBytes : DesktopEffectReviewByteLimit);
        return read.Rendering is { } rendering && Encoding.UTF8.GetByteCount(rendering.Document.GetRawText()) > CompleteEffectReviewByteLimit
            ? new(null, CutAvailability.ExportTooLarge, "The complete rendering exceeds the signed export limit.")
            : read;
    }

    private static bool FitsDesktopPreview(CutRendering rendering) =>
        Encoding.UTF8.GetByteCount(rendering.Document.GetRawText()) <= DesktopEffectReviewByteLimit;

    private Problem? HoldReviewAudienceProblem(EstateModel model, string by)
    {
        if (McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null
            || PresenceProfile != LocalSocketProfile || requestDevice.Value is not { Closed: false } device
            || RequestDeviceRefusal(model) is not null || Standing(model, device.Device)?.Principal != by
            || ActorRefusal(model, by) is not null)
            return new("denied", "Open the exact effect rendering with the addressed operator's admitted device on the runtime's desktop.", []);
        return null;
    }

    private OperatorActListResponse OpenHeldEffectReview(EstateModel model, string by, string reviewRequest, bool complete)
    {
        if (CloseModelProblem(model) is { } invalid) return new(by, [], invalid);
        if (!model.ById.TryGetValue(reviewRequest, out RecordEnvelope? request) || !model.IsCurrent(request) || !model.Counts(request)
            || EstateModel.BodyString(request, "to") != by || HeldEffectFor(model, request) is not { } stop)
            return new(by, [], new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []));
        EffectDisposition state = DispositionOf(model, stop.Operation);
        if (DescribeHeldEffect(model, by, stop, state) is not { } disposition)
            return new(by, [], new("refused", state.Reason, []));

        (OperatorHeldItem item, CutRendering? rendering) = InspectHeldEffect(model, by, stop, disposition, complete, state);
        EstateModel current = session.Read();
        if (HoldReviewAudienceProblem(current, by) is { } denied) return new(by, [], denied);
        if (CloseModelProblem(current) is { } currentInvalid) return new(by, [], currentInvalid);
        if (!current.ById.TryGetValue(request.Id, out RecordEnvelope? currentRequest) || currentRequest.Reference != request.Reference
            || EstateModel.BodyString(currentRequest, "to") != by || !current.IsCurrent(currentRequest) || !current.Counts(currentRequest))
            return new(by, [], new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []));
        EffectDisposition latest = DispositionOf(current, stop.Operation);
        if (latest.State != EffectState.Active) return new(by, [], new("refused", latest.Reason, []));
        if (rendering is null || !complete && item.LocalPreviewAvailable != true)
            return new(by, [], new("refused", item.Reason + (item.Clears.Length == 0 ? "" : "\n" + item.Clears), []));
        return new(by, [])
        {
            ExactReview = new(new(request.Id, request.ComputedHash), new(stop.Operation.Id, stop.Operation.ComputedHash),
                rendering.Hash, rendering.Document),
        };
    }
}
