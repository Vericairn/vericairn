// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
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
        EffectReviewPolicy.IsRequired(operation) || RequiresRegisteredEffectReview(operation);

    private bool WantsExactEffectReview(RecordEnvelope operation) =>
        RequiresEffectReview(operation) || ReviewProviderFor(operation)?.Policy(operation) is not null;

    private EffectReviewStop? DescribeHeldEffect(EstateModel model, string by, HeldEffectRequest stop, EffectDisposition? state = null)
    {
        EffectDisposition disposition = state ?? DispositionOf(model, stop.Operation);
        if (!disposition.Holds) return null;
        EffectReviewStop? route = stop.Provider?.DescribeStop(model, stop.Operation, by);
        if (disposition.Reconciliation)
            return new(route?.Title ?? "Held effect", null, null, disposition.Reason,
                Reconcile: disposition.State == EffectState.PossibleDispatch ? route?.Reconcile ?? "" : "");
        if (disposition.State == EffectState.PreparationInterrupted)
            return Refused(disposition.Reason);
        if (EffectReviewPolicy.PreparationRefusal(stop.Operation) is { } refusal)
            return Refused(route?.ReviewProblem is { } reason ? reason + " " + refusal : refusal);
        if (route is not null) return route with { Reconcile = null };
        return stop.Provider is null
            ? new("Held effect", null, null, "Restore the Domain Pack for this effect, then refresh the held items.")
            : new("Held effect", null, null, "The Domain Pack supplies no checked route for this effect.");

        EffectReviewStop Refused(string reason) =>
            (route ?? new("Held effect", null, null)) with { Resume = null, ReviewProblem = reason, PreviewWhileHeld = false };
    }

    private string InactiveEffectReview(EstateModel model, RecordEnvelope operation) =>
        DispositionOf(model, operation).Reason;

    private Problem? EffectApprovalProblem(EstateModel model, string by, HeldEffectRequest stop)
    {
        if (!model.IsCurrent(stop.Request) || !model.Counts(stop.Request) || EstateModel.BodyString(stop.Request, "to") != by)
            return new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []);
        EffectReviewStop? disposition = DescribeHeldEffect(model, by, stop);
        if (disposition is null) return new("refused", InactiveEffectReview(model, stop.Operation), []);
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
                || HeldEffectFor(model, request) is not { } stop || !EffectStopIdentity.Verified(model, stop.Operation)
                || DescribeHeldEffect(model, by, stop) is not { } disposition)
                continue;

            yield return InspectHeldEffect(model, by, stop, disposition).Item;
        }
        foreach (OperatorHeldItem pending in PendingHeldEffects(model, by)) yield return pending;
    }

    private IEnumerable<OperatorHeldItem> PendingHeldEffects(EstateModel model, string? by)
    {
        string? addressed = OutwardRequestOperator(model);
        if (addressed is not null && by is not null && by != addressed) yield break;
        foreach (RecordEnvelope operation in model.OfType("operation"))
        {
            if (operation.Supersedes is not null || EffectRequestDestination(operation) is null
                || !EffectStopIdentity.Verified(model, operation)) continue;
            EffectDisposition disposition = DispositionOf(model, operation);
            if (!disposition.Holds || HasEffectRequest(model, operation)) continue;

            string details = disposition.State == EffectState.Active ? PendingEffectRequestMessage : disposition.Reason;
            string? preparation = EffectReviewPolicy.PreparationRefusal(operation);
            if (preparation is not null) details += " " + preparation;
            string next = addressed is null ? "A current human operator is needed to record its request."
                : model.Findings.HasErrors ? HeldEffectEstateRepair
                : disposition.Reconciliation && !disposition.Replaceable ? "Reconcile the original operation before preparing another effect."
                : "Retry the original preparation to repair the request.";
            yield return new("operation:" + operation.Id, OperatorHeldItem.EffectStop, null, "Held effect", operation.Type,
                new(operation.Id, operation.ComputedHash), disposition.Reconciliation ? OperatorHeldItem.EffectReconcile : OperatorHeldItem.EffectUnavailable,
                $"Operation {operation.Id} at {operation.ComputedHash}. {details}", next, [])
            { Availability = disposition.Reconciliation ? "reconciliation" : "request-pending", NextStepKind = "guidance" };
        }
    }

    private (OperatorHeldItem Item, CutRendering? Rendering) InspectHeldEffect(EstateModel model, string by, HeldEffectRequest stop,
        EffectReviewStop disposition, bool complete = false)
    {
        (RecordEnvelope request, RecordEnvelope operation, IEffectReviewProvider? provider) = stop;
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
        bool invalidated = disposition.Reconcile is null && EffectRenderingInvalidated(model, operation);
        if (invalidated)
        {
            disposition = disposition with { Resume = null, ReviewProblem = EffectReviewPolicy.InvalidatedMessage, PreviewWhileHeld = false };
            read = null;
            approved = false;
        }
        CutRendering? rendering = closures.Length == 0 || disposition.PreviewWhileHeld ? read?.Rendering : null;
        string? nextKind;
        bool? previewAvailable = null;
        string CompleteRead() => "The complete rendering exceeds Workbench's preview limit. On the runtime's desktop, run "
            + $"vericairn operator act --review-request {request.Id} --device <device-id> --by {by} to read it.";
        if (disposition.Reconcile is { } reconcile)
        {
            reason = disposition.ReviewProblem ?? "The original effect may have taken effect. Reconcile its outcome by observation.";
            status = OperatorHeldItem.EffectReconcile;
            if (canInspect && reconcile.Length == 0 && DispositionOf(model, operation).State == EffectState.ReplacementInterrupted)
            {
                next = "Retry the original preparation to finish recording the replacement.";
                nextKind = "guidance";
            }
            else
            {
                next = canInspect ? reconcile : HeldEffectEstateRepair;
                nextKind = !canInspect ? "guidance" : next.Length == 0 ? null : "command";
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
            previewAvailable = rendering is not null ? FitsDesktopPreview(rendering)
                : !complete && read?.Availability == CutAvailability.CustodyTooLarge ? false : null;
            string previewDetail = previewAvailable switch
            {
                true => "The exact recorded material is available on the runtime's desktop.",
                false => CompleteRead(),
                null => "Exact review unavailable. " + (read?.Problem
                    ?? "The complete rendering could not be verified from its pinned records and custody material."),
            };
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
            && closures.Length == 0 && (rendering is not null || !complete && read?.Availability == CutAvailability.CustodyTooLarge))
        {
            previewAvailable = rendering is not null && FitsDesktopPreview(rendering);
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

        JsonElement exposure = RunExposure.Child(operation.Body, "exposure");
        // The addressed operator gets the recorded exposure states. Custody content is only sent by the local preview.
        IEnumerable<string> facts = RunExposure.Items(RunExposure.Child(exposure, "facts"))
            .Where(fact => RunExposure.Text(fact, "state") != "absent")
            .Select(fact => $"{RunExposure.Text(fact, "kind")} {RunExposure.Text(fact, "name")} is {RunExposure.Text(fact, "state")}.")
            .Distinct(StringComparer.Ordinal);
        string detail = string.Join('\n', new[] { $"Operation {operation.Id} at {operation.ComputedHash}.", reason }.Concat(facts));
        return (new("request:" + request.Id, OperatorHeldItem.EffectStop, null, disposition.Title, request.Type,
            new(request.Id, request.ComputedHash), status, detail, next, [])
        {
            LocalPreviewAvailable = previewAvailable, NextStepKind = nextKind,
            Availability = invalidated ? "invalidated"
                : read?.Code ?? (EffectReviewPolicy.PreparationRefusal(operation) is null ? null : "preparation-unavailable"),
        }, rendering);

        (string Next, string? Kind) Cancellation()
        {
            (string? cancel, string? wait) = HeldEffectCancellation(model, by, disposition.Cancel, disposition.CancellationProblem);
            return cancel is not null ? (cancel, "command") : wait is not null ? (wait, "guidance") : ("", null);
        }
    }

    // The close draft defines the canonical rendering. Serving these bytes does not prepare or sign a close.
    private CutRead ReadHeldEffect(EstateModel model, string by, RecordEnvelope request, bool complete) =>
        ReadCut(model, new("operator-request-close", by, JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference),
            complete ? EffectReviewMaterialPins.MaximumCustodyBytes : DesktopEffectReviewByteLimit);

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
        if (DescribeHeldEffect(model, by, stop) is not { } disposition)
            return new(by, [], new("refused", InactiveEffectReview(model, stop.Operation), []));

        (OperatorHeldItem item, CutRendering? rendering) = InspectHeldEffect(model, by, stop, disposition, complete);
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
        if (complete && Encoding.UTF8.GetByteCount(rendering.Document.GetRawText()) > CompleteEffectReviewByteLimit)
            return new(by, [], new("refused", "The complete rendering exceeds the signed export limit.", []));

        return new(by, [])
        {
            ExactReview = new(new(request.Id, request.ComputedHash), new(stop.Operation.Id, stop.Operation.ComputedHash),
                rendering.Hash, rendering.Document),
        };
    }
}
