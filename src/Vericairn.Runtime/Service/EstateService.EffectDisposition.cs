// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private enum EffectState
    {
        Active, PreparationInterrupted, ReplacementInterrupted, UnverifiedCancellation, PossibleDispatch,
        UnverifiedLineage, UnverifiedSettlement, Canceled, Settled, Superseded,
    }

    private sealed record EffectDisposition(EffectState State, RecordEnvelope Current, RecordEnvelope Stop)
    {
        internal bool Holds => State is not (EffectState.Canceled or EffectState.Settled or EffectState.Superseded);
        internal bool Replaceable => State is EffectState.Active or EffectState.PreparationInterrupted or EffectState.ReplacementInterrupted;
        internal bool Cancellable => State is EffectState.Active or EffectState.PreparationInterrupted;
        internal bool Reconciliation => State is EffectState.ReplacementInterrupted or EffectState.UnverifiedCancellation
            or EffectState.PossibleDispatch or EffectState.UnverifiedLineage or EffectState.UnverifiedSettlement;

        internal string Reason => State switch
        {
            EffectState.PreparationInterrupted => EffectReviewPolicy.InvalidatedMessage,
            EffectState.ReplacementInterrupted => EffectReviewPolicy.InvalidatedMessage
                + " The effect remains held for reconciliation until its replacement is stored.",
            EffectState.UnverifiedCancellation => "A recorded cancellation could not be verified. Reconcile the original operation before proceeding.",
            EffectState.PossibleDispatch => "The original effect may have been handed off. Keep it reserved for reconciliation using verified evidence from the original provider.",
            EffectState.UnverifiedLineage => "The original effect's lineage could not be verified. Reconcile its records before proceeding.",
            EffectState.UnverifiedSettlement => "The recorded outcome could not be verified. Reconcile the effect with evidence from the original provider.",
            EffectState.Canceled => "The stopped intent was canceled and cannot be resumed.",
            EffectState.Settled => "The original effect has a confirmed successful outcome.",
            EffectState.Superseded => $"The effect was replaced. Review the current stop {Stop.Id}.",
            _ => "The effect remains held.",
        };
    }

    private EffectDispatchEvidence DispatchEvidenceFor(RecordEnvelope attempt) => new EffectDispatchJournal(session).Read(attempt);

    private bool MayHaveDispatched(RecordEnvelope record) => EffectStopIdentity.HasDispatchEvidence(record)
        || record.Supersedes is null && DispatchEvidenceFor(record) == EffectDispatchEvidence.PossibleDispatch;

    private EffectDisposition DispositionOf(EstateModel model, RecordEnvelope operation)
    {
        RecordEnvelope current = model.Latest(operation);
        var disposition = new EffectDisposition(EffectState.Active, current, operation);
        if (!EffectStopIdentity.Verified(model, operation)
            || !EffectStopIdentity.HasValidLineage(model, operation, candidate => LegacyEffectBase(model, candidate)))
            return disposition with { State = EffectState.UnverifiedLineage };

        RecordEnvelope[] revisions = [.. EffectStopIdentity.Revisions(model, operation, candidate => LegacyEffectPredecessor(model, candidate))];
        if (revisions.Any(revision => !EffectStopIdentity.Verified(model, revision)))
            return disposition with { State = EffectState.UnverifiedLineage };

        // A successor can be structurally linked to a predecessor without proof of its outcome.
        // Keep that successor visible but reserved until the runtime can verify the original provider identity.
        IReadOnlyList<string> ownChain = model.Chain(current);
        if (revisions.Any(revision => !ownChain.Contains(revision.Id) && MayHaveDispatched(revision)))
            return disposition with { State = EffectState.PossibleDispatch };
        foreach (RecordEnvelope predecessor in revisions.Where(revision => revision.Supersedes is null && revision.Id != operation.Id))
        {
            if (PredecessorSettlementProblem(model, predecessor, model.Latest(predecessor)) is { } problem)
                return disposition with { State = problem };
        }

        string? status = EstateModel.BodyString(current, "status");
        // The exact review requirement governs approval. The render-only policy governs dispatch and settlement.
        if (status == "observed-success" && !RenderOnlyEffect(operation))
            return disposition with
            {
                State = HasExactEffectWriteReceipt(operation, current)
                    && (ReviewedEffectLifecycle(operation) ? VerifiedEffectSettlement(model, operation, current)
                        : new EffectDispatchJournal(session).HasObservedSuccess(current))
                    ? EffectState.Settled : EffectState.UnverifiedSettlement,
            };
        if (revisions.Any(MayHaveDispatched)) return disposition with { State = EffectState.PossibleDispatch };
        if (status == "canceled")
            return disposition with
            {
                State = ObservedEffectCancellation(model, current)
                    ? EffectState.Canceled : EffectState.UnverifiedCancellation,
            };
        if (status == "known-failure" && !VerifiedEffectFailure(model, operation, current))
            return disposition with { State = EffectState.UnverifiedSettlement };

        RecordEnvelope latest = LatestEffectStop(model, operation);
        if (latest.Reference != operation.Reference) return disposition with { State = EffectState.Superseded, Stop = latest };
        if (EffectReviewPolicy.ApprovalInvalidated(current)) return disposition with { State = EffectState.ReplacementInterrupted };
        if (HasEffectInvalidationMarker(operation)) return disposition with { State = EffectState.PreparationInterrupted };
        return status is "not-started" or "known-failure" ? disposition : disposition with { State = EffectState.UnverifiedLineage };
    }

    private EffectState? PredecessorSettlementProblem(EstateModel model, RecordEnvelope predecessor, RecordEnvelope settlement) =>
        EstateModel.BodyString(settlement, "status") switch
        {
            "known-failure" when VerifiedEffectFailure(model, predecessor, settlement) => null,
            "canceled" when ObservedPredecessorCancellation(model, predecessor, settlement) => null,
            "canceled" => EffectState.UnverifiedCancellation,
            _ => EffectState.UnverifiedSettlement,
        };

    private EffectState? AttemptSettlementProblem(EstateModel model, RecordEnvelope root, RecordEnvelope settlement) =>
        EffectStopIdentity.MayHaveDispatched(model, settlement)
            || DispatchEvidenceFor(root) == EffectDispatchEvidence.PossibleDispatch ? EffectState.PossibleDispatch
            : PredecessorSettlementProblem(model, root, settlement);

    internal bool CurrentUndispatchedEffect(EstateModel model, RecordEnvelope operation) =>
        DispositionOf(model, operation).State == EffectState.Active;

    private bool EffectRenderingInvalidated(EstateModel model, RecordEnvelope operation) =>
        DispositionOf(model, operation).State is EffectState.PreparationInterrupted or EffectState.ReplacementInterrupted
            or EffectState.Superseded;
}
