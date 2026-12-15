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

    private static bool RequiresEffectReview(RecordEnvelope operation) =>
        EffectReviewPolicy.IsRequired(operation) || HistoricalCheckedStopRequiresReview(operation);

    private bool WantsExactEffectReview(RecordEnvelope operation) =>
        RequiresEffectReview(operation) || ReviewProviderFor(operation)?.Policy(operation) is not null;

    private EffectReviewStop? DescribeHeldEffect(EstateModel model, string by, HeldEffectRequest stop)
    {
        EffectReviewStop? disposition = stop.Provider?.DescribeStop(model, stop.Operation, by);
        if (disposition?.Reconcile is not null) return disposition;
        if (!EffectStopIdentity.IsCurrentUndispatched(model, stop.Operation)) return null;
        if (EffectRenderingInvalidated(model, stop.Operation))
            return new(disposition?.Title ?? "Held effect", null, disposition?.Cancel, EffectReviewPolicy.InvalidatedMessage);
        if (EffectReviewPolicy.PreparationRefusal(stop.Operation) is { } refusal)
            return new(disposition?.Title ?? "Held effect", null, disposition?.Cancel,
                disposition?.ReviewProblem is { } reason ? reason + " " + refusal : refusal);
        if (disposition is not null) return disposition;
        return stop.Provider is null
            ? new("Held effect", null, null, "Restore the Domain Pack for this effect, then refresh the held items.")
            : new("Held effect", null, null, "The Domain Pack supplies no checked route for this effect.");
    }

    private static string InactiveEffectReview(EstateModel model, RecordEnvelope operation)
    {
        if (EstateModel.BodyString(model.Latest(operation), "status") == "canceled") return "The effect was canceled.";
        RecordEnvelope latest = EffectStopIdentity.Latest(model, EffectStopIdentity.Base(operation), operation);
        return latest.Reference != operation.Reference ? $"The effect was replaced. Review the current stop {latest.Id}."
            : "The effect no longer has a current review for the addressed operator.";
    }

    private Problem? EffectApprovalProblem(EstateModel model, string by, HeldEffectRequest stop)
    {
        EffectReviewStop? disposition = DescribeHeldEffect(model, by, stop);
        if (disposition is null) return new("refused", InactiveEffectReview(model, stop.Operation), []);
        if (disposition.Reconcile is { } reconcile)
            return new("refused", "The original effect needs reconciliation." + (reconcile.Length == 0 ? "" : "\n" + reconcile), []);
        if (!disposition.PreviewWhileHeld && disposition.ReviewProblem is null && !string.IsNullOrWhiteSpace(disposition.Resume)) return null;

        string reason = disposition.ReviewProblem ?? "There is no checked resume route for this effect.";
        (string? cancel, string? wait) = HeldEffectCancellation(model, by, disposition.Cancel);
        return new("refused", (disposition.PreviewWhileHeld ? "Approval is unavailable. " : "Exact review unavailable. ") + reason
            + (cancel is not null ? " Cancel the held intent with this command.\n" + cancel : wait is not null ? " " + wait : ""), []);
    }

    private IEnumerable<OperatorHeldItem> HeldEffects(EstateModel model, string by)
    {
        foreach (RecordEnvelope request in model.Current("operator-request"))
        {
            if (EstateModel.BodyString(request, "to") != by || !model.Counts(request) || HeldEffectFor(model, request) is not { } stop
                || DescribeHeldEffect(model, by, stop) is not { } disposition)
                continue;

            yield return InspectHeldEffect(model, by, stop, disposition).Item;
        }
    }

    private (OperatorHeldItem Item, CutRendering? Rendering) InspectHeldEffect(EstateModel model, string by, HeldEffectRequest stop,
        EffectReviewStop disposition)
    {
        (RecordEnvelope request, RecordEnvelope operation, IEffectReviewProvider? provider) = stop;
        string reason;
        string next;
        string status;
        RecordEnvelope[] closures = [.. Requests.Closures(model, request)];
        CutRendering? rendering = null;
        bool? previewAvailable = null;
        string CompleteRead() => "The complete rendering exceeds Workbench's preview limit. On the runtime's desktop, run "
            + $"vericairn operator act --review-request {request.Id} --device <device-id> --by {by} to read it.";
        if (disposition.Reconcile is { } reconcile)
        {
            reason = disposition.ReviewProblem ?? "The original effect may have taken effect. Reconcile its outcome by observation.";
            status = OperatorHeldItem.EffectReconcile;
            next = reconcile;
        }
        else if (disposition.PreviewWhileHeld && provider is not null)
        {
            rendering = RenderHeldEffect(model, by, request);
            previewAvailable = rendering is null ? null : FitsDesktopPreview(rendering);
            string previewDetail = previewAvailable switch
            {
                true => "The exact recorded material is available on the runtime's desktop.",
                false => CompleteRead(),
                null => "Exact review unavailable. " + (provider.ReviewProblem(session.Home, session.Manifest.Estate, operation)
                    ?? "The complete rendering could not be verified from its pinned records and custody material."),
            };
            reason = (disposition.ReviewProblem ?? "The effect remains held.") + " " + previewDetail;
            status = OperatorHeldItem.EffectUnavailable;
            (string? cancel, string? wait) = HeldEffectCancellation(model, by, disposition.Cancel);
            next = cancel ?? wait ?? "";
        }
        else if (disposition.ReviewProblem is null && disposition.Resume is { Length: > 0 } resume && provider is not null
            && closures.Length > 0 && CurrentOutwardStopApproval(model, operation, by) is not null)
        {
            reason = "The exact approval is recorded. A checked resume is required.";
            status = OperatorHeldItem.EffectResume;
            next = resume;
        }
        else if (disposition.ReviewProblem is null && disposition.Resume is { Length: > 0 } && provider is not null
            && closures.Length == 0 && (rendering = RenderHeldEffect(model, by, request)) is not null)
        {
            previewAvailable = FitsDesktopPreview(rendering);
            reason = previewAvailable.Value ? "The exact approval material is available for review."
                : CompleteRead();
            status = OperatorHeldItem.EffectReview;
            next = $"vericairn --embedded operator done {request.Id} --by {by} --expected {request.ComputedHash}";
        }
        else
        {
            string unavailable = disposition.ReviewProblem ?? (string.IsNullOrWhiteSpace(disposition.Resume)
                ? "There is no checked resume route for this effect."
                : provider?.ReviewProblem(session.Home, session.Manifest.Estate, operation)
                    ?? (closures.Length > 0 ? "The request closed without a valid rendered approval."
                        : "The complete rendering could not be verified from its pinned records and custody material."));
            reason = "Exact review unavailable. " + unavailable;
            status = OperatorHeldItem.EffectUnavailable;
            (string? cancel, string? wait) = HeldEffectCancellation(model, by, disposition.Cancel);
            next = cancel ?? wait ?? "";
        }

        JsonElement exposure = RunExposure.Child(operation.Body, "exposure");
        // The addressed operator gets the recorded exposure states. Custody content is only sent by the local preview.
        IEnumerable<string> facts = RunExposure.Items(RunExposure.Child(exposure, "facts"))
            .Where(fact => RunExposure.Text(fact, "state") != "absent")
            .Select(fact => $"{RunExposure.Text(fact, "kind")} {RunExposure.Text(fact, "name")} is {RunExposure.Text(fact, "state")}.")
            .Distinct(StringComparer.Ordinal);
        string detail = string.Join('\n', new[] { $"Operation {operation.Id} at {operation.ComputedHash}.", reason }.Concat(facts));
        return (new("request:" + request.Id, OperatorHeldItem.EffectStop, null, disposition.Title, request.Type,
            new(request.Id, request.ComputedHash), status, detail, next, []) { LocalPreviewAvailable = previewAvailable }, rendering);
    }

    // The close draft defines the canonical rendering. Serving these bytes does not prepare or sign a close.
    private CutRendering? RenderHeldEffect(EstateModel model, string by, RecordEnvelope request) =>
        RenderCut(model, new("operator-request-close", by, JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference));

    private static bool FitsDesktopPreview(CutRendering rendering) =>
        Encoding.UTF8.GetByteCount(rendering.Document.GetRawText()) <= DesktopEffectReviewByteLimit;

    private OperatorActListResponse OpenHeldEffectReview(EstateModel model, string by, string reviewRequest, bool complete)
    {
        if (CloseModelProblem(model) is { } invalid) return new(by, [], invalid);
        if (!model.ById.TryGetValue(reviewRequest, out RecordEnvelope? request) || !model.IsCurrent(request) || !model.Counts(request)
            || EstateModel.BodyString(request, "to") != by || HeldEffectFor(model, request) is not { } stop)
            return new(by, [], new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []));
        if (DescribeHeldEffect(model, by, stop) is not { } disposition)
            return new(by, [], new("refused", InactiveEffectReview(model, stop.Operation), []));

        (OperatorHeldItem item, CutRendering? rendering) = InspectHeldEffect(model, by, stop, disposition);
        if (rendering is null || !complete && item.LocalPreviewAvailable != true)
            return new(by, [], new("refused", item.Reason + (item.Clears.Length == 0 ? "" : "\n" + item.Clears), []));
        if (EffectRenderingInvalidated(model, stop.Operation))
            return new(by, [], new("refused", EffectReviewPolicy.InvalidatedMessage, []));

        return new(by, [])
        {
            ExactReview = new(new(request.Id, request.ComputedHash), new(stop.Operation.Id, stop.Operation.ComputedHash),
                rendering.Hash, rendering.Document),
        };
    }
}
