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
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <summary>Records a held intent and its exact review pins from the registered Domain Pack producer.</summary>
    /// <remarks>The intent must name the action and a stopping exposure verdict. A replacement must pin the original held operation.</remarks>
    public (RecordEnvelope? Operation, Problem Problem) RecordHeldEffect<TRequest>(string by, RecordReference? subject,
        JsonObject intent, string destination, TRequest request, RecordEnvelope? replacing = null)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (session.Manifest.RecordFormat < 3)
            return (null, new("refused", "Upgrade the estate to record the held intent and its request.", []));
        JsonObject draft = intent.DeepClone().AsObject();
        JsonElement body = EstateServiceValues.Element(draft);
        string? action = RunExposure.Text(body, "action");
        if (action is null || Providers.EffectReview(action) is not { } policy || policy is not IEffectReviewPreparer<TRequest> producer)
            return (null, new("refused", "Install the Domain Pack producer for this effect before recording the hold.", []));
        if (policy.ValidateIntent(body) is { } invalid) return (null, invalid);
        bool renderOnly = policy.IsRenderOnly(body);
        string? reviewedExit = renderOnly ? null : policy.ReviewedExit(body);
        if (reviewedExit is not null && (string.IsNullOrWhiteSpace(reviewedExit) || reviewedExit != EffectReviewText.Bounded(reviewedExit)))
            return (null, new("refused", "The Domain Pack's reviewed exit declaration is invalid.", []));
        return RecordHeldEffectCore(by, subject, draft, destination,
            () => producer.Prepare(session.Home, session.Manifest.Estate, request), replacing, renderOnly: renderOnly,
            initialHold: policy.RequiresHold(body), reviewedExit: reviewedExit);
    }

    private const string PendingEffectRequestMessage =
        "The effect is held while its operator request is pending. Retry the original preparation or recover the exact hold as a current operator.";

    private static string? EffectRequestDestination(RecordEnvelope operation) =>
        RunExposure.Text(RunExposure.Child(operation.Body, "target"), EffectReviewPolicy.RequestDestinationField);

    private static bool HasEffectRequest(EstateModel model, RecordEnvelope operation) =>
        OperatorRequestType.StopRequestRoots(model, operation).Any(request => EffectStopIdentity.Verified(model, request));

    /// <summary>Completes or readdresses the current exact hold's request for the successor operator under the writer lock.</summary>
    /// <remarks>The original operation and its evidence remain pinned. The former request and any closure remain part of the record history.</remarks>
    public Problem RecoverHeldEffectRequest(RecordReference operation, string by)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (gate)
        {
            return UnderWriteLock(() =>
            {
                EstateModel model = session.Load();
                if (!model.ById.TryGetValue(operation.Id, out RecordEnvelope? exact) || exact.Reference != operation)
                    return new("conflict", "Name the exact held operation to recover.", []);
                if (!CanRecoverEffect(model, by))
                    return new("refused", EffectRecoverySigner, []);
                return RepairExactEffectRequestLocked(model, exact, by, validate: null);
            }, problem => problem);
        }
    }

    private (RecordEnvelope? Operation, Problem Problem)? RepairPendingEffectRequest(EstateModel model, string by,
        RecordReference? subject, JsonObject intent, RecordEnvelope? replacing, RecordEnvelope? settledAttempt,
        bool exactRecovery, Action<EstateModel>? validateRecovery)
    {
        if (exactRecovery && replacing is not null && DispositionOf(model, replacing) is { State: EffectState.Superseded } successor)
            return (successor.Stop, RepairExactEffectRequestLocked(model, successor.Stop, by, validateRecovery));
        string identity = intent["identity"]!.GetValue<string>();
        if (replacing is not null) identity = EffectStopIdentity.Replacement(identity, replacing.Id);
        else if (settledAttempt is not null) identity = EffectStopIdentity.Replacement(identity, model.Chain(settledAttempt)[0]);

        RecordEnvelope? operation = model.OfType("operation").FirstOrDefault(candidate =>
            candidate.Supersedes is null && EstateModel.BodyString(candidate, "identity") == identity
            && EstateModel.BodyString(candidate, "provider") == intent["provider"]!.GetValue<string>()
            && EstateModel.BodyString(candidate, "action") == intent["action"]!.GetValue<string>()
            && candidate.Subject == (replacing is null ? subject : replacing.Subject)
            && EffectRequestDestination(candidate) is not null);
        if (operation is null || HasEffectRequest(model, operation) || !CanRepairEffectRequest(model, DispositionOf(model, operation)))
            return null;

        return (operation, RepairExactEffectRequestLocked(model, operation, by, validateRecovery));
    }

    // A retry can find the replacement itself rather than the predecessor that prepared it. The working-tree
    // lock keeps request repair, cancellation, and replacement from consuming the same stopped intent.
    private Problem RepairExactCurrentEffectRequest(RecordEnvelope operation, string by, Action<EstateModel> validate) =>
        UnderWriteLock(() => RepairExactEffectRequestLocked(session.Load(), operation, by, validate), problem => problem);

    private Problem RepairExactEffectRequestLocked(EstateModel model, RecordEnvelope operation, string by, Action<EstateModel>? validate)
    {
        if (RequestDeviceRefusal(model) is { } denied) return denied;
        if (!model.ById.TryGetValue(operation.Id, out RecordEnvelope? exact) || exact.Reference != operation.Reference)
            return new("conflict", "The exact held effect changed before its request could be recorded.", []);
        EffectDisposition state = DispositionOf(model, exact);
        if (state.State == EffectState.Superseded) state = DispositionOf(model, state.Stop);
        if (!CanRepairEffectRequest(model, state) || EffectRequestDestination(state.Stop) is null
            || session.IsReadOnly || CurrentDeviceSigning is not null)
            return new("refused", state.Reason, []);
        if (EffectDeclarationProblem(state.Stop) is { } declaration) return new("refused", declaration, []);

        validate?.Invoke(model);
        bool hasRequest = HasEffectRequest(model, state.Stop);
        RecordEnvelope? former = VerifiedCurrentEffectRequest(model, state.Stop);
        bool readdresses = former is not null && CanReaddressEffectRequest(model, former, by);
        if (RequiresSignedEffectRequestRecovery(state.Stop, by, hasRequest, readdresses)
            && (!VerifiedEffectProvenance(model, state) || OutwardRequestOperator(model) != by || !CanRecoverEffect(model, by)))
            return new("refused", EffectRecoverySigner, []);
        return CompleteHeldEffectRequest(model, state.Stop, recoveredBy: state.Stop.By == by && !readdresses ? null : by,
            former: readdresses ? former : null);
    }

    private static bool RequiresSignedEffectRequestRecovery(RecordEnvelope stop, string by, bool hasRequest, bool readdresses) =>
        readdresses || stop.By != by && !hasRequest;

    // A successor's signed recovery rests on the held record's own provenance. A signed hold carries its author's signature. A counted
    // unsigned hold in a signatures-optional estate stays unsigned: the successor's signed record pins it exactly, and the runtime's
    // independent evidence for that exact record (its fenced journal entry or the route's authoritative reader) must establish that
    // it was never dispatched. A copied or imported unsigned record without that evidence cannot be recovered by anyone else.
    private static bool VerifiedEffectProvenance(EstateModel model, EffectDisposition state, bool current = false)
    {
        RecordEnvelope record = current ? state.Current : state.Stop;
        return SignatureChecks.IsAuthentic(model, record)
            || record.Signatures.Count == 0 && model.Counts(record) && model.Counts(state.Stop)
                && state.Evidence == EffectAttemptState.NeverDispatched;
    }

    private static bool CanReaddressEffectRequest(EstateModel model, RecordEnvelope former, string by) =>
        OutwardRequestOperator(model) == by && OperatorRequestType.FormerEffectAudience(model, former, by);

    // A signed, unchanged render-only intent can be addressed even when its clone lacks predecessor evidence.
    // Repair preserves reconciliation and cannot authorize an exit.
    private bool CanRepairEffectRequest(EstateModel model, EffectDisposition state) =>
        state.State == EffectState.Active || state.State == EffectState.UnverifiedEvidence
            && state.Current.Reference == state.Stop.Reference && EstateModel.BodyString(state.Stop, "status") == "not-started"
            && EffectReviewPolicy.IsRenderOnly(state.Stop) && SignatureChecks.IsAuthentic(model, state.Stop)
            && !HasEffectInvalidationMarker(state.Stop) && LatestEffectStop(model, state.Stop).Reference == state.Stop.Reference;

    private Problem CompleteHeldEffectRequest(EstateModel model, RecordEnvelope operation, string? recoveredBy = null, RecordEnvelope? former = null)
    {
        if (!model.ById.TryGetValue(operation.Id, out RecordEnvelope? recorded) || recorded.Reference != operation.Reference
            || EffectRequestDestination(recorded) is not { } destination)
            return new("conflict", "The exact held effect changed before its request could be recorded.", []);
        EffectDisposition disposition = DispositionOf(model, recorded);
        if (!CanRepairEffectRequest(model, disposition)) return new("conflict", disposition.Reason, []);
        if (OperatorRequestType.StopRequestRoots(model, recorded).Any() && VerifiedCurrentEffectRequest(model, recorded) is null)
            return new("conflict", "The exact request lineage could not be verified.", []);
        return WriteOutwardExposureRequest(recorded, destination, recoveredBy, former);
    }

    internal static void PinEffectReview(JsonObject target, EffectReviewPreparation preparation, bool renderOnly = false,
        bool initialHold = false, string? reviewedExit = null)
    {
        target[EffectReviewPolicy.RequiredField] = "required";
        if (renderOnly) target[EffectReviewPolicy.RenderOnlyField] = "true";
        else target.Remove(EffectReviewPolicy.RenderOnlyField);
        if (initialHold) target[EffectReviewPolicy.InitialHoldField] = "true";
        else target.Remove(EffectReviewPolicy.InitialHoldField);
        if (!renderOnly && reviewedExit is not null) target[EffectReviewPolicy.ReviewedExitField] = reviewedExit;
        else target.Remove(EffectReviewPolicy.ReviewedExitField);
        var accepted = new JsonObject();
        if (preparation.Pins is { } pins)
            foreach (var pin in pins)
            {
                if (target.ContainsKey(pin.Key) || ReservedEffectPin(pin.Key)) continue;
                accepted.Add(pin.Key, pin.Value?.DeepClone());
            }
        if (preparation.Problem is not null || accepted.Count == 0 || !EffectReviewMaterialPins.Pin(target, preparation.Material))
        {
            target[EffectReviewPolicy.UnavailableField] = "true";
            if (preparation.Problem is { } reason) target[EffectReviewPolicy.PreparationProblemField] = EffectReviewText.Bounded(reason);
            return;
        }
        foreach (var pin in accepted) target.Add(pin.Key, pin.Value?.DeepClone());
        target[EffectReviewPolicy.PreparationHashField] = EffectPinsHash(accepted);
    }

    private static bool ReservedEffectPin(string field) =>
        field.StartsWith("effectReview", StringComparison.OrdinalIgnoreCase)
        || field is EffectReviewPolicy.PreparationHashField or EffectReviewPolicy.PredecessorField or EffectReviewPolicy.PredecessorHashField
            or EffectReviewPolicy.RequestDestinationField or EffectStopIdentity.LineageField or EffectStopIdentity.BaseIdentityField
        || field.StartsWith("operator", StringComparison.OrdinalIgnoreCase)
        || field is "identity" or "provider" or "action" or "intent" or "status" or "exposure" or "evidence"
            or "requiredChecks" or "dispatchedAt" or "observed" or "reconciliation";

    private static string EffectPinsHash(JsonObject pins) =>
        ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(pins)));

    private (RecordEnvelope? Operation, Problem Problem) RecordHeldEffectCore(string by, RecordReference? subject, JsonObject intent,
        string destination, Func<EffectReviewPreparation> prepare, RecordEnvelope? replacing = null, Action<EstateModel>? validate = null,
        RecordEnvelope? settledAttempt = null, bool renderOnly = false, bool exactRecovery = false,
        Action<EstateModel>? validateRecovery = null, bool initialHold = false, string? reviewedExit = null)
    {
        if (replacing is not null && settledAttempt is not null)
            throw new ArgumentException("A held effect either replaces an earlier hold or follows a settled attempt.", nameof(settledAttempt));
        if (StopCode(EstateServiceValues.Element(intent["exposure"]!.AsObject())) is null)
            throw new InvalidOperationException("A held effect must record a stopping verdict.");

        // Records publish individually. The signed operation pins the request destination for repair.
        var operationDraft = new RecordDraft("operation", by, EstateServiceValues.Element(intent), subject);
        lock (gate)
        {
            var preliminary = UnderWriteLock<(bool Proceed, RecordEnvelope? Operation, Problem? Problem)>(() =>
            {
                EstateModel model = session.Load();
                if (RequestDeviceRefusal(model) is { } denied) return (false, null, denied);
                if (session.IsReadOnly) return (false, null, new("refused", "This runtime is read-only.", []));
                if (CurrentDeviceSigning is not null)
                    return (false, null, new("refused", "Recording a held effect and its request needs the runtime's producer signing route.", []));
                if (RepairPendingEffectRequest(model, by, subject, intent, replacing, settledAttempt, exactRecovery, validateRecovery) is { } repaired)
                    return (false, repaired.Operation, repaired.Problem);
                validate?.Invoke(model);
                if (replacing is null) return (true, null, null);
                if (EffectDeclarationProblem(replacing) is { } declaration) return (false, null, new("refused", declaration, []));
                if (HeldEffectReplacementProblem(model, replacing, by, subject, intent) is { } stale) return (false, null, stale);
                if (RunMcpWriteProblem(model, operationDraft, out _) is { } scope) return (false, null, scope);
                if (ActingRefusal.BeforeSigning(model, "replacing the held effect") is { } unread) return (false, null, unread);
                string? refusal = ResolveSigner(model, operationDraft, out IRecordSigner? signer, out Problem? presenceRefusal);
                if (refusal is not null || presenceRefusal is not null)
                    return (false, null, presenceRefusal ?? new("refused", refusal!, []));
                if (signer is null && replacing.Signatures.Count > 0)
                    return (false, null, new("refused", "Use an eligible signing session to replace the signed held intent.", []));

                MarkEffectInvalidation(replacing);
                return (true, null, null);
            }, problem => (false, null, problem));
            if (!preliminary.Proceed) return (preliminary.Operation, preliminary.Problem!);
        }

        EffectReviewPreparation preparation;
        try { preparation = prepare(); }
        catch (Exception)
        {
            preparation = new(null, "The Domain Pack could not prepare the exact effect material.");
        }
        JsonObject target = intent["target"]!.AsObject();
        if (preparation.LocalSourceRequired || replacing is not null && EffectReviewPolicy.RequiresLocalSource(replacing))
            target[EffectReviewPolicy.LocalSourceField] = "true";
        PinEffectReview(target, preparation, renderOnly || replacing is not null && RenderOnlyEffect(replacing), initialHold, reviewedExit);
        target[EffectReviewPolicy.RequestDestinationField] = destination;

        lock (gate)
        {
            return UnderWriteLock<(RecordEnvelope? Operation, Problem Problem)>(() =>
            {
                EstateModel model = session.Load();
                if (RepairPendingEffectRequest(model, by, subject, intent, replacing, settledAttempt, exactRecovery, validateRecovery) is { } repaired)
                    return repaired;
                validate?.Invoke(model);
                JsonElement earlier = EstateServiceValues.Element(intent["exposure"]!.AsObject());
                if (preparation.Exposure is { } verified)
                {
                    Problem? exposure = SetPreparedOutwardExposure(model, by, intent, subject, prior: null,
                        inputs: null, verified);
                    if (exposure is not null && exposure.Code is not ("operation.exposure" or "operation.exposure-unknown" or "operation.range-review"))
                        return (null, exposure);
                    RetainOutwardExposure(earlier, intent["exposure"]!.AsObject());
                }
                if (replacing is not null)
                {
                    if (HeldEffectReplacementProblem(model, replacing, by, subject, intent) is { } problem) return (null, problem);
                    RecordEnvelope current = model.Latest(replacing);
                    if (!EffectReviewPolicy.ApprovalInvalidated(current)
                        && WriteEffectInvalidation(model, current, by).Problem is { } refused) return (null, refused);

                    EffectStopIdentity.PinReplacement(intent, replacing, EffectBaseIdentity(model, replacing));
                    intent["evidence"]!.AsArray().Add(new JsonObject
                    {
                        ["summary"] = "A newly prepared effect replaces this exact held intent.",
                        ["hash"] = replacing.ComputedHash, ["location"] = replacing.ExpectedPath,
                    });
                    subject = replacing.Subject;
                    model = session.Load();
                }
                else if (settledAttempt is not null)
                {
                    if (!EffectStopIdentity.CanFollowSettlement(model, settledAttempt, subject, intent,
                        first => AttemptSettlementProblem(model, first, settledAttempt) is null))
                        return (null, new("conflict", "The earlier attempt changed before recording the new hold. Reconcile the original operation.", []));
                    EffectStopIdentity.PinAfterSettlement(intent, model, settledAttempt);
                }
                else EffectStopIdentity.PinOriginal(target);

                bool authoritative = TryAttemptEvidenceReader(intent["action"]!.GetValue<string>(), intent["provider"]!.GetValue<string>(), out _);
                if (authoritative) target[EffectReviewPolicy.EvidenceRequiredField] = "true";
                else target.Remove(EffectReviewPolicy.EvidenceRequiredField);
                WriteOutcome write = WriteLocked(new RecordDraft("operation", by, EstateServiceValues.Element(intent), subject), model,
                    fenceHeldIntent: !authoritative);
                if (write.Written is not { } written) return (null, write.Problem!);
                EstateModel stored = session.Load();
                RecordEnvelope operation = stored.ById[written.Id];
                return (operation, CompleteHeldEffectRequest(stored, operation));
            }, problem => (null, problem));
        }
    }

    private Problem? HeldEffectReplacementProblem(EstateModel model, RecordEnvelope replacing, string by,
        RecordReference? subject, JsonObject intent)
    {
        if (!model.ById.TryGetValue(replacing.Id, out RecordEnvelope? original) || original.Reference != replacing.Reference
            || !OutwardExposure.IsStop(original)
            || replacing.Subject?.Type != subject?.Type || replacing.Subject?.Id != subject?.Id
            || EffectBaseIdentity(model, replacing) != intent["identity"]!.GetValue<string>()
            || EstateModel.BodyString(replacing, "provider") != intent["provider"]!.GetValue<string>()
            || EstateModel.BodyString(replacing, "action") != intent["action"]!.GetValue<string>())
            return new("conflict", "The exact held effect changed before replacement. Refresh the held items.", []);
        EffectDisposition disposition = DispositionOf(model, original);
        if (!disposition.Replaceable) return new("conflict", disposition.Reason, []);
        if (disposition.Evidence != EffectAttemptState.NeverDispatched)
            return new("conflict", (disposition with { State = EffectState.UnverifiedEvidence }).Reason, []);
        if (CanRecoverInterruptedEffect(model, by, disposition)) return null;
        if (ReplacementWasInterrupted(disposition) && replacing.By != by)
            return new("refused", "Recover the exact interrupted replacement from a current human operator's admitted signing session.", []);
        if (EffectRequestDestination(original) is not null && !HasEffectRequest(model, original))
            return new("refused", PendingEffectRequestMessage, []);
        return replacing.By == by || model.HasRole(by, Roles.Operator) && GoalRules.IsPerson(model, by)
            ? null : new("refused", "Only the effect's author or an operator can replace the held intent.", []);
    }

    private static bool ReplacementWasInterrupted(EffectDisposition disposition) =>
        disposition.State is EffectState.PreparationInterrupted or EffectState.ReplacementInterrupted;

    private bool CanRecoverInterruptedEffect(EstateModel model, string by, EffectDisposition disposition) =>
        ReplacementWasInterrupted(disposition) && VerifiedEffectProvenance(model, disposition, current: true)
        && CanRecoverEffect(model, by);

    private const string EffectRecoverySigner = "Recover the exact held effect from a current human operator's admitted signing session.";

    private bool CanRecoverEffect(EstateModel model, string by, bool prospective = false)
    {
        if (ActorRefusal(model, by) is not null || McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null
            || session.IsReadOnly && !(prospective && PresenceProfile == EmbeddedProfile)
            || CurrentDeviceSigning is not null || RequestDeviceRefusal(model) is not null)
            return false;
        RequestDeviceScope? request = requestDevice.Value is { Closed: false } device ? device : null;
        if (request is not null && (PresenceProfile != LocalSocketProfile
            || Standing(model, request.Device) is not { Admission: "admitted" } standing || standing.Principal != by
            || standing.Profiles.Contains("token", StringComparer.Ordinal)))
            return false;
        return LocalHeldEffectSigner(model, by) is { } signer
            && runAdmission.Origins(model).AtWrite(by, request is null ? [signer] : [request.Device, signer]).Count == 0;
    }

    private string? HeldEffectRequestRecoveryProblem(EstateModel model, RecordEnvelope request, IReadOnlyList<ExposureOrigins.Evidence> exposure)
    {
        if (request is not { Type: "operator-request", Supersedes: null, Subject: { Type: "operation" } pin }
            || !model.ById.TryGetValue(pin.Id, out RecordEnvelope? operation))
            return null;

        RecordEnvelope? former = VerifiedCurrentEffectRequest(model, operation);
        bool readdressed = EstateModel.BodyString(request, "readdresses") is not null;
        if (!readdressed && operation.By == request.By) return null;
        return exposure.Count == 0 && CanRecoverEffect(model, request.By) && CanRepairEffectRequest(model, DispositionOf(model, operation))
            && OutwardRequestOperator(model) == request.By
            && OperatorRequestType.AttributesStopRequest(model, operation, request)
            && (readdressed
                ? former is not null && CanReaddressEffectRequest(model, former, request.By)
                    && OperatorRequestType.ReaddressedStopRequest(model, operation, request)?.Reference == former.Reference
                : !OperatorRequestType.StopRequestRoots(model, operation).Any())
            ? null : EffectRecoverySigner;
    }

    private WriteOutcome WriteEffectInvalidation(EstateModel model, RecordEnvelope current, string by)
    {
        JsonObject body = JsonNode.Parse(current.Body.GetRawText())!.AsObject();
        body["target"]![EffectReviewPolicy.InvalidatedField] = "true";
        body["status"] = "known-failure";
        body["observed"] = new JsonObject { ["summary"] = EffectReviewPolicy.InvalidatedMessage, ["at"] = Now() };
        return WriteLocked(new("operation", by, EstateServiceValues.Element(body), current.Subject, current.Id), model);
    }

    private string EffectInvalidationPath(RecordEnvelope stopped) =>
        Path.Combine(WorkingTreeLock.DirectoryFor(session.Root, session.Profile, session.Live.Path),
            "held-effect-invalidations", stopped.ComputedHash["sha256:".Length..]);

    private string PreviousEffectInvalidationPath(RecordEnvelope stopped) =>
        Path.Combine(session.Home, "estates", session.Manifest.Estate, "held-effect-invalidations", stopped.ComputedHash["sha256:".Length..]);

    private void MarkEffectInvalidation(RecordEnvelope stopped)
    {
        string path = EffectInvalidationPath(stopped);
        OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, session.Home);
        if (File.Exists(path)) return;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, Options = FileOptions.WriteThrough,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
        FileStream marker;
        try { marker = new FileStream(path, options); }
        catch (IOException) when (File.Exists(path)) { return; }
        using (marker)
        {
            marker.WriteByte(1);
            marker.Flush(flushToDisk: true);
        }
    }

    private bool HasEffectInvalidationMarker(RecordEnvelope stopped) =>
        HasMarker(EffectInvalidationPath(stopped)) || HasMarker(PreviousEffectInvalidationPath(stopped));

    private static bool HasMarker(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unreadable invalidation boundary cannot establish that the old rendering is still current.
            return true;
        }
    }
}
