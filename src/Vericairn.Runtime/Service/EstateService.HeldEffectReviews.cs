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
        || Providers.HasEffectReviewConflict(operation) || UnclassifiedEffectStop(operation);

    private bool WantsExactEffectReview(RecordEnvelope operation) =>
        RequiresEffectReview(operation) || ReviewProviderFor(operation)?.Policy(operation) is not null;

    private EffectReviewStop? DescribeHeldEffect(EstateModel model, string by, HeldEffectRequest stop, EffectDisposition? state = null)
    {
        EffectDisposition disposition = state ?? DispositionOf(model, stop.Operation);
        if (!disposition.Holds) return null;
        if (UnclassifiedEffectStop(stop.Operation))
            return new("Held effect", null, null, BasicHeldEffectReason(stop.Operation, disposition));
        EffectReviewStop? route = stop.Provider?.DescribeStop(model, stop.Operation, by);
        if (route is not null && RenderOnlyEffect(stop.Operation))
            route = route with { Resume = null, ReviewProblem = route.ReviewProblem ?? "The effect is held for rendering only." };
        else if (route?.Resume is not null && ReviewedEffectLifecycle(stop.Operation) && !HasReviewedExit(stop.Operation))
            route = route with { Resume = null, ReviewProblem = route.ReviewProblem ?? "The exact reviewed exit is unavailable." };
        else if (route?.Resume is not null && ReviewedEffectLifecycle(stop.Operation) && disposition.Evidence != EffectAttemptState.NeverDispatched)
            route = route with { Resume = null, ReviewProblem = (disposition with { State = EffectState.UnverifiedEvidence }).Reason };
        if (disposition.Reconciliation)
            return new(route?.Title ?? "Held effect", null, null, disposition.Reason,
                Reconcile: disposition.State is EffectState.PossibleDispatch or EffectState.UnverifiedEvidence or EffectState.UnverifiedSettlement
                    ? route?.Reconcile ?? "" : "",
                PreviewWhileHeld: route?.PreviewWhileHeld == true && CanPreviewReservedEffect(model, disposition))
            {
                Recover = route?.Recover,
                CancellationProblem = route?.CancellationProblem,
            };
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

    private bool CanPreviewReservedEffect(EstateModel model, EffectDisposition state) =>
        state.State == EffectState.UnverifiedEvidence && EffectReviewPolicy.PreparationRefusal(state.Stop) is null
        && CanRepairEffectRequest(model, state);

    private Problem? EffectApprovalProblem(EstateModel model, string by, HeldEffectRequest stop)
    {
        if (VerifiedCurrentEffectRequest(model, stop.Operation)?.Reference != stop.Request.Reference
            || EstateModel.BodyString(stop.Request, "to") != by)
            return new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []);
        EffectDisposition state = DispositionOf(model, stop.Operation);
        EffectReviewStop? disposition = DescribeHeldEffect(model, by, stop, state);
        if (disposition is null) return new("refused", state.Reason, []);
        if (disposition.Reconcile is { } reconcile)
            return new("refused", (disposition.ReviewProblem ?? "The original effect needs reconciliation.")
                + (reconcile.Length == 0 ? "" : "\n" + reconcile), []);
        if (!disposition.PreviewWhileHeld && disposition.ReviewProblem is null && !string.IsNullOrWhiteSpace(disposition.Resume)) return null;

        string reason = disposition.ReviewProblem ?? "There is no checked resume route for this effect.";
        (string? cancel, string? wait) = HeldEffectCancellation(model, stop.Operation, by, state, disposition.Cancel);
        return new("refused", (disposition.PreviewWhileHeld ? "Approval is unavailable. " : "Exact review unavailable. ") + reason
            + (cancel is not null ? " Cancel the held intent with this command.\n" + cancel : wait is not null ? " " + wait : ""), []);
    }

    private static RecordEnvelope? VerifiedCurrentEffectRequest(EstateModel model, RecordEnvelope operation)
    {
        RecordEnvelope[] roots = [.. OperatorRequestType.StopRequestRoots(model, operation)
            .OrderBy(root => root.At, StringComparer.Ordinal).ThenBy(root => root.Id, StringComparer.Ordinal)];
        if (roots.Length == 0 || DuplicateChangeStopRequests(model, operation) is not null) return null;
        RecordEnvelope? previous = null;
        foreach (RecordEnvelope candidate in roots)
        {
            if (!EffectStopIdentity.Verified(model, candidate)
                || !OperatorRequestType.AttributesStopRequest(model, operation, candidate))
                return null;
            if (previous is not null && (OperatorRequestType.ReaddressedStopRequest(model, operation, candidate) is not { } former
                || model.Chain(former)[0] != previous.Id))
                return null;
            previous = candidate;
        }
        RecordEnvelope root = roots[^1];
        RecordEnvelope current = model.Latest(root);
        return model.IsCurrent(current) && current.Subject == operation.Reference
            && EstateModel.BodyString(current, "to") == EstateModel.BodyString(root, "to")
            && model.Chain(current).All(id => EffectStopIdentity.Verified(model, model.ById[id])) ? current : null;
    }

    private IEnumerable<OperatorHeldItem> HeldEffects(EstateModel model, string by)
    {
        foreach (RecordEnvelope request in model.Current("operator-request"))
        {
            if (EstateModel.BodyString(request, "to") != by || !CanSeeEffectRequest(model, request)
                || HeldEffectFor(model, request) is not { } stop || !HeldEffectRootReadable(model, stop.Operation)
                || VerifiedCurrentEffectRequest(model, stop.Operation)?.Reference != request.Reference)
                continue;

            EffectDisposition state = DispositionOf(model, stop.Operation);
            if (DescribeHeldEffect(model, by, stop, state) is { } disposition)
                yield return InspectHeldEffect(model, by, stop, disposition, state: state).Item;
        }

        foreach (OperatorHeldItem pending in PendingHeldEffects(model, by)) yield return pending;
    }

    private IEnumerable<OperatorHeldItem> PendingHeldEffects(EstateModel model, string? by) =>
        PendingHeldEffectRows(model, by).Select(row => row.Item);

    private IEnumerable<(RecordEnvelope Operation, OperatorHeldItem Item)> PendingHeldEffectRows(EstateModel model, string? by)
    {
        string? acting = by ?? OutwardRequestOperator(model);
        var unreadable = new HashSet<RecordReference>();
        foreach (RecordEnvelope root in RunExposureStatus.UnreadableStops(model))
        {
            unreadable.Add(root.Reference);
            var state = new EffectDisposition(EffectState.UnverifiedLineage, root, root);
            string? packReason = Providers.DescribeEffectRequest(root)?.Reason;
            string reason = EffectHoldDetail(root, BasicHeldEffectReason(root, state, RunExposureStatus.UnreadableStopReason, packReason));
            string next = RunExposureStatus.ReconcileStopLine;
            if (UnclassifiedEffectStop(root)) next += " " + EffectReviewPolicy.CommandLineWithPack;
            yield return (root, new("operation:" + root.Id, OperatorHeldItem.EffectStop, null, "Held effect", root.Type,
                new(root.Id, root.ComputedHash), OperatorHeldItem.EffectReconcile, reason, next, [])
            {
                Availability = "reconciliation", NextStepKind = "guidance",
            });
        }
        foreach (RecordEnvelope operation in model.OfType("operation"))
        {
            if (operation.Supersedes is not null || !OutwardExposure.IsStop(operation) || unreadable.Contains(operation.Reference)
                || (EffectRequestDestination(operation) is null && !WantsExactEffectReview(operation))
                || !HeldEffectRootReadable(model, operation)) continue;
            EffectDisposition state = DispositionOf(model, operation);
            if (!state.Holds) continue;

            RecordEnvelope? request = VerifiedCurrentEffectRequest(model, operation);
            if (request is not null && CanSeeEffectRequest(model, request) && (acting is null || EstateModel.BodyString(request, "to") == acting))
                continue;
            yield return (operation, OperationOnlyHeldEffect(model, acting, operation, state));
        }
    }

    private static bool HeldEffectRootReadable(EstateModel model, RecordEnvelope root) =>
        RunExposureStatus.ReadableRoot(model, root);

    // Operation status is independently readable. Request wording and custody remain with the addressed operator.
    private bool CanSeeEffectRequest(EstateModel model, RecordEnvelope request)
    {
        string? addressed = EstateModel.BodyString(request, "to");
        return ActorRefusal(model, addressed) is null
            && (requestDevice.Value is not { Closed: false } device
                || RequestDeviceRefusal(model) is null && Standing(model, device.Device)?.Principal == addressed);
    }

    private OperatorHeldItem OperationOnlyHeldEffect(EstateModel model, string? by, RecordEnvelope operation, EffectDisposition state)
    {
        EffectReviewStop? route = ReviewProviderFor(operation)?.DescribeStop(model, operation, by ?? operation.By);
        RecordEnvelope? request = VerifiedCurrentEffectRequest(model, operation);
        bool requestOutsideAudience = request is not null;
        bool unverifiedRequest = request is null && OperatorRequestType.StopRequestRoots(model, operation).Any();
        bool needsReassignment = OutwardRequestOperator(model) is { } currentOperator
            && request is not null && OperatorRequestType.FormerEffectAudience(model, request, currentOperator);
        bool missingDeclaration = UnclassifiedEffectStop(operation);
        string? declaration = EffectDeclarationProblem(operation);
        string details = state.State != EffectState.Active ? state.Reason
            : unverifiedRequest ? "The exact request lineage could not be verified."
            : missingDeclaration ? "The Domain Pack's verified declaration for this effect is unavailable on this host."
            : needsReassignment ? "The held operation needs a request for the current operator."
            : requestOutsideAudience ? "The request is available to its addressed operator."
            : "The effect is held while its operator request is pending.";
        string next;
        string nextKind = "guidance";
        if (declaration is not null)
            next = declaration;
        else if (state.State == EffectState.UnverifiedLineage || unverifiedRequest)
            next = "Reconcile the record lineage and refresh the held items.";
        else if (by is null)
            next = "A current human operator is needed to record its request.";
        else if (model.Findings.HasErrors)
            next = HeldEffectEstateRepair;
        else if (state.Reconciliation && !state.Replaceable)
            next = "Reconcile the original operation before preparing another effect.";
        else
        {
            (string? cancel, string? wait) = HeldEffectCancellation(model, operation, by, state, route?.Cancel);
            next = cancel ?? (needsReassignment ? wait ?? "Use the current operator's admitted signing session to recover the held operation."
                : requestOutsideAudience ? "Ask the addressed operator to review the operation."
                : "Retry the original preparation to repair the request.");
            if (cancel is not null) nextKind = "command";
        }

        (string? recover, string? recoveryGuidance) = HeldEffectRecovery(model, by, state, route);
        if (recoveryGuidance is not null) details += " " + recoveryGuidance;
        string? packReason = Providers.DescribeEffectRequest(operation)?.Reason ?? route?.ReviewProblem;
        if (packReason is null && missingDeclaration && request is not null
            && by == EstateModel.BodyString(request, "to") && CanSeeEffectRequest(model, request))
            packReason = EstateModel.BodyString(request, "why");
        return new("operation:" + operation.Id, OperatorHeldItem.EffectStop, null, route?.Title ?? "Held effect", operation.Type,
            new(operation.Id, operation.ComputedHash), state.Reconciliation || unverifiedRequest ? OperatorHeldItem.EffectReconcile : OperatorHeldItem.EffectUnavailable,
            EffectHoldDetail(operation, BasicHeldEffectReason(operation, state, details, packReason)), next, [])
        {
            Availability = state.Reconciliation || unverifiedRequest ? "reconciliation"
                : requestOutsideAudience ? "request-audience-unavailable" : "request-pending",
            NextStepKind = nextKind,
            RecoveryCommand = recover,
        };
    }

    private (string? Command, string? Guidance) HeldEffectRecovery(EstateModel model, string? by, EffectDisposition state,
        EffectReviewStop? route)
    {
        if (by is null || route?.Recover is not { } command || route.CancellationProblem is not null
            || model.Findings.HasErrors || EffectRequestDestination(state.Stop) is null)
            return (null, null);
        if (EffectDeclarationProblem(state.Stop) is { } declaration) return (null, declaration);

        if (ReplacementWasInterrupted(state))
        {
            if (!VerifiedEffectProvenance(model, state, current: true)) return (null, null);
            if (!CanRecoverEffect(model, by, prospective: true)) return (null, EffectRecoverySigner);
            EffectReviewRecovery? preparation = ReviewProviderFor(state.Stop)?.CheckRepreparation(this, model, state.Stop);
            return preparation is { Problem: null }
                ? (command, null)
                : (null, EffectReviewText.Bounded(preparation?.Problem ?? EffectReviewPolicy.CommandLineWithPack));
        }
        if (!CanRepairEffectRequest(model, state) || OutwardRequestOperator(model) is not { } addressed) return (null, null);
        RecordEnvelope? request = VerifiedCurrentEffectRequest(model, state.Stop);
        bool readdresses = request is not null && CanReaddressEffectRequest(model, request, by);
        if (!readdresses && OperatorRequestType.StopRequestRoots(model, state.Stop).Any()) return (null, null);
        if (RequiresSignedEffectRequestRecovery(state.Stop, by, request is not null, readdresses)
            && (addressed != by || !VerifiedEffectProvenance(model, state)))
            return (null, null);
        return CanRecoverEffect(model, by, prospective: true) ? (command, null) : (null, EffectRecoverySigner);
    }

    private static string BasicHeldEffectReason(RecordEnvelope operation, EffectDisposition state, string? details = null, string? packReason = null)
    {
        JsonElement exposure = RunExposure.Child(operation.Body, "exposure");
        string? signedStop = StopCode(exposure) is { } code ? $"Recorded stop {code}." : null;
        return string.Join(' ', new[] { details ?? state.Reason, packReason, signedStop, EffectReviewPolicy.PreparationRefusal(operation) }
            .OfType<string>().Select(EffectReviewText.Bounded));
    }

    private (OperatorHeldItem Item, CutRendering? Rendering) InspectHeldEffect(EstateModel model, string by, HeldEffectRequest stop,
        EffectReviewStop disposition, bool complete = false, EffectDisposition? state = null)
    {
        (RecordEnvelope request, RecordEnvelope operation, IEffectReviewProvider? provider) = stop;
        state ??= DispositionOf(model, operation);
        if (UnclassifiedEffectStop(operation))
            return (OperationOnlyHeldEffect(model, by, operation, state), null);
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
        if (canInspect && !approved && provider is not null && (disposition.PreviewWhileHeld || actionable))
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
        const string completeRead = "The complete rendering exceeds Workbench's preview limit. Use the command line on the runtime's desktop to read it.";
        if (disposition.Reconcile is { } reconcile)
        {
            reason = disposition.ReviewProblem ?? "The original effect may have taken effect. Reconcile its outcome by observation.";
            status = OperatorHeldItem.EffectReconcile;
            if (disposition.PreviewWhileHeld && rendering is not null) previewAvailable = !desktopOverflow;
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
                : desktopOverflow ? completeRead : "The exact recorded material is available on the runtime's desktop.";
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
                : completeRead;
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

        string? reviewCommand = null;
        if (rendering is not null && (state.State == EffectState.Active || CanPreviewReservedEffect(model, state)))
        {
            if (CompleteEffectReviewDevice(model, by) is { } device)
                reviewCommand = CompleteEffectReviewCommand(request, by, device);
            else if (PresenceProfile == EmbeddedProfile)
                reason += " Reading the complete rendering requires a signed local daemon connection. Use a running local daemon and refresh the listing.";
        }

        (string? recover, string? recoveryGuidance) = HeldEffectRecovery(model, by, state, disposition);
        if (recoveryGuidance is not null) reason += " " + recoveryGuidance;
        return (new("request:" + request.Id, OperatorHeldItem.EffectStop, null, disposition.Title, request.Type,
            new(request.Id, request.ComputedHash), status, EffectHoldDetail(operation, reason), next, [])
        {
            LocalPreviewAvailable = previewAvailable, NextStepKind = nextKind,
            CompleteReviewCommand = reviewCommand,
            RecoveryCommand = recover,
            Availability = invalidated ? "invalidated" : state.Reconciliation ? "reconciliation"
                : read?.Code ?? (EffectReviewPolicy.PreparationRefusal(operation) is null ? null : "preparation-unavailable"),
        }, rendering);

        (string Next, string? Kind) Cancellation()
        {
            (string? cancel, string? wait) = HeldEffectCancellation(model, operation, by, state, disposition.Cancel);
            if (cancel is not null) return (cancel, "command");
            if (wait is not null) return (wait, "guidance");
            if (EffectReviewPolicy.PreparationRefusal(operation) is { } preparation)
                return (EffectReviewText.Bounded(preparation), "guidance");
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

    private static string CompleteEffectReviewCommand(RecordEnvelope request, string by, string device) =>
        $"vericairn operator act --review-request {request.Id} --device {device} --by {by}";

    private string? CompleteEffectReviewDevice(EstateModel model, string by)
    {
        if (!LocalHeldReviewAudience(model, by)
            || requestDevice.Value is { Closed: false } && HoldReviewAudienceProblem(model, by) is not null)
            return null;

        // The command starts a new request, so its device and current key must be available on this machine.
        return LocalHeldEffectSigner(model, by) is { } device && HeldReviewDeviceEligible(model, by, device) ? device : null;
    }

    private bool LocalHeldReviewAudience(EstateModel model, string by) =>
        PresenceProfile == LocalSocketProfile && !McpActive && !RunEnvironment.IsRunProcess
        && runMcpTicket.Value is null && ActorRefusal(model, by) is null;

    private static bool HeldReviewDeviceEligible(EstateModel model, string by, string device) =>
        Standing(model, device) is { Admission: "admitted" } standing && standing.Principal == by
        && !standing.Profiles.Contains("token", StringComparer.Ordinal);

    private Problem? HoldReviewAudienceProblem(EstateModel model, string by) =>
        LocalHeldReviewAudience(model, by) && requestDevice.Value is { Closed: false } device
        && RequestDeviceRefusal(model) is null && HeldReviewDeviceEligible(model, by, device.Device)
            ? null
            : new("denied", "Open the exact effect rendering with the addressed operator's admitted device on the runtime's desktop.", []);

    private OperatorActListResponse OpenHeldEffectReview(EstateModel model, string by, string reviewRequest, bool complete)
    {
        if (CloseModelProblem(model) is { } invalid) return new(by, [], invalid);
        if (!model.ById.TryGetValue(reviewRequest, out RecordEnvelope? request)
            || EstateModel.BodyString(request, "to") != by || HeldEffectFor(model, request) is not { } stop
            || VerifiedCurrentEffectRequest(model, stop.Operation)?.Reference != request.Reference)
            return new(by, [], new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []));
        EffectDisposition state = DispositionOf(model, stop.Operation);
        if (DescribeHeldEffect(model, by, stop, state) is not { } disposition)
            return new(by, [], new("refused", state.Reason, []));

        (OperatorHeldItem item, CutRendering? rendering) = InspectHeldEffect(model, by, stop, disposition, complete, state);
        EstateModel current = session.Read();
        if (HoldReviewAudienceProblem(current, by) is { } denied) return new(by, [], denied);
        if (CloseModelProblem(current) is { } currentInvalid) return new(by, [], currentInvalid);
        if (!current.ById.TryGetValue(request.Id, out RecordEnvelope? currentRequest) || currentRequest.Reference != request.Reference
            || EstateModel.BodyString(currentRequest, "to") != by
            || VerifiedCurrentEffectRequest(current, stop.Operation)?.Reference != request.Reference)
            return new(by, [], new("refused", "The exact request is unavailable or no longer current for the addressed operator.", []));
        EffectDisposition latest = DispositionOf(current, stop.Operation);
        if (latest.State != EffectState.Active && !CanPreviewReservedEffect(current, latest))
            return new(by, [], new("refused", latest.Reason, []));
        if (!complete && rendering is not null && item.LocalPreviewAvailable == false)
            return new(by, [], new("refused", item.Reason + (item.CompleteReviewCommand is { } command
                ? $" Run {command} on the runtime's desktop to read the complete rendering."
                : " Use the addressed operator's admitted device on the runtime's desktop to read the complete rendering."), []));
        if (rendering is null || !complete && item.LocalPreviewAvailable != true)
            return new(by, [], new("refused", item.Reason + (item.Clears.Length == 0 ? "" : "\n" + item.Clears), []));
        return new(by, [])
        {
            ExactReview = new(new(request.Id, request.ComputedHash), new(stop.Operation.Id, stop.Operation.ComputedHash),
                rendering.Hash, rendering.Document),
        };
    }
}
