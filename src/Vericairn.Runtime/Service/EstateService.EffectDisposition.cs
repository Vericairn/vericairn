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
        UnverifiedLineage, UnverifiedEvidence, UnverifiedSettlement, Canceled, Settled, Superseded,
    }

    private sealed record EffectDisposition(EffectState State, RecordEnvelope Current, RecordEnvelope Stop, EffectAttemptState? Evidence = null)
    {
        internal bool Holds => State is not (EffectState.Canceled or EffectState.Settled or EffectState.Superseded);
        internal bool Replaceable => State is EffectState.Active or EffectState.PreparationInterrupted or EffectState.ReplacementInterrupted;
        internal bool Cancellable => State is EffectState.Active or EffectState.PreparationInterrupted;
        internal bool Reconciliation => State is EffectState.ReplacementInterrupted or EffectState.UnverifiedCancellation
            or EffectState.PossibleDispatch or EffectState.UnverifiedLineage or EffectState.UnverifiedEvidence or EffectState.UnverifiedSettlement;

        internal string Reason => State switch
        {
            EffectState.PreparationInterrupted => EffectReviewPolicy.InvalidatedMessage,
            EffectState.ReplacementInterrupted => EffectReviewPolicy.InvalidatedMessage
                + " The effect remains held for reconciliation until its replacement is stored.",
            EffectState.UnverifiedCancellation => "A recorded cancellation could not be verified. Reconcile the original operation before proceeding.",
            EffectState.PossibleDispatch => "The original effect may have been handed off. Keep it reserved for reconciliation using verified evidence from the original provider.",
            EffectState.UnverifiedLineage => "The original effect's lineage could not be verified. Reconcile its records before proceeding.",
            EffectState.UnverifiedEvidence => "Non-dispatch could not be verified for the exact original attempt and receiver. Reconcile the original operation before proceeding.",
            EffectState.UnverifiedSettlement => "The recorded outcome could not be verified. Reconcile the effect with evidence from the original provider.",
            EffectState.Canceled => "The stopped intent was canceled and cannot be resumed.",
            EffectState.Settled => "The original effect has a confirmed successful outcome.",
            EffectState.Superseded => $"The effect was replaced. Review the current stop {Stop.Id}.",
            _ => "The effect remains held.",
        };
    }

    private readonly Dictionary<(string Action, string Provider), Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?>> localEffectAttemptEvidence = [];

    // Runtime-owned exits register with their service instance for their exact action and provider. Domain Packs can register
    // through the host's provider registry.
    internal void RegisterEffectAttemptEvidence(string action, string provider, Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?> read) =>
        localEffectAttemptEvidence.Add((action, provider), read);

    // Authority routes by the exact action and provider. Two authorities for one route leave its evidence unavailable, and another
    // provider of the same action keeps the runtime's fenced journal.
    private bool TryAttemptEvidenceReader(string? action, string? provider, out Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?>? read)
    {
        read = null;
        if (action is null || provider is null) return false;
        localEffectAttemptEvidence.TryGetValue((action, provider), out var own);
        var releaseReader = releaseCoordination.AttemptEvidenceReader(action, provider);
        if (own is not null && releaseReader is not null) return true;
        own ??= releaseReader;
        bool local = own is not null;
        bool registered = Providers.TryEffectAttemptEvidence(action, provider, out var pack);
        read = local && registered ? null : own ?? pack;
        return local || registered;
    }

    private sealed record AttemptEvidence(EffectAttemptState? State, bool Authoritative = false);

    private AttemptEvidence AttemptEvidenceFor(EstateModel model, RecordEnvelope attempt, RecordEnvelope current)
    {
        if (TryAttemptEvidenceReader(EstateModel.BodyString(attempt, "action"), EstateModel.BodyString(attempt, "provider"), out var read)
            || EffectReviewPolicy.RequiresAuthoritativeEvidence(attempt))
        {
            try
            {
                EffectAttemptEvidence? proof = read?.Invoke(new(session, Providers, model, attempt, current));
                if (proof is null || proof.Attempt != attempt.Reference) return new(null, Authoritative: true);
                EffectAttemptState? state = proof.State switch
                {
                    EffectAttemptState.NeverDispatched or EffectAttemptState.PossibleDispatch when proof.Outcome is null => proof.State,
                    EffectAttemptState.ObservedSuccess when proof.Outcome == current.Reference => proof.State,
                    _ => null,
                };
                return new(state, Authoritative: true);
            }
            catch (ProviderUncertainException)
            {
                return new(EffectAttemptState.PossibleDispatch, Authoritative: true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // The reader is the exit's own code and may reach its provider. Any ordinary failure, including a timeout, an
                // unreachable provider or a canceled request, leaves the exact attempt in reconciliation. It never claims non-dispatch
                // and never removes the operation from a projection or a locked writer's check.
                return new(null, Authoritative: true);
            }
        }

        var journal = new EffectDispatchJournal(session);
        if (EstateModel.BodyString(current, "status") == "observed-success" && journal.HasObservedSuccess(current))
            return new(EffectAttemptState.ObservedSuccess);
        return journal.Read(attempt) switch
        {
            EffectDispatchEvidence.NeverDispatched => new(EffectAttemptState.NeverDispatched),
            EffectDispatchEvidence.PossibleDispatch => new(EffectAttemptState.PossibleDispatch),
            _ => new(null),
        };
    }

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
        if (revisions.Any(revision => !ownChain.Contains(revision.Id) && EffectStopIdentity.HasDispatchEvidence(revision)))
            return disposition with { State = EffectState.PossibleDispatch };
        EffectState? predecessorProblem = null;
        foreach (RecordEnvelope predecessor in revisions.Where(revision => revision.Supersedes is null && revision.Id != operation.Id))
        {
            RecordEnvelope outcome = model.Latest(predecessor);
            EffectState? problem = PredecessorSettlementProblem(model, predecessor, outcome, AttemptEvidenceFor(model, predecessor, outcome).State);
            if (problem == EffectState.PossibleDispatch) return disposition with { State = EffectState.PossibleDispatch };
            predecessorProblem ??= problem;
        }

        string? status = EstateModel.BodyString(current, "status");
        AttemptEvidence evidence = AttemptEvidenceFor(model, operation, current);
        disposition = disposition with { Evidence = evidence.State };
        bool mayHaveDispatched = revisions.Any(EffectStopIdentity.HasDispatchEvidence)
            || evidence.State is EffectAttemptState.PossibleDispatch or EffectAttemptState.ObservedSuccess;
        if (predecessorProblem is { } unsettled)
            return disposition with { State = mayHaveDispatched ? EffectState.PossibleDispatch : unsettled };
        // The exact review requirement governs approval. The render-only policy governs dispatch and settlement.
        if (status == "observed-success" && !RenderOnlyEffect(operation))
            return disposition with
            {
                State = HasExactEffectWriteReceipt(operation, current)
                    && (ReviewedEffectLifecycle(operation) ? VerifiedEffectSettlement(model, operation, current, evidence)
                        : evidence.State == EffectAttemptState.ObservedSuccess)
                    ? EffectState.Settled : EffectState.UnverifiedSettlement,
            };
        if (mayHaveDispatched)
            return disposition with { State = EffectState.PossibleDispatch };
        if (status == "canceled")
            return disposition with
            {
                State = ObservedEffectCancellation(model, current, evidence.State)
                    ? EffectState.Canceled : EffectState.UnverifiedCancellation,
            };
        if (status == "known-failure" && !VerifiedEffectFailure(model, operation, current, evidence.State))
            return disposition with { State = EffectState.UnverifiedSettlement };

        if ((EffectRequestDestination(operation) is not null || evidence.Authoritative)
            && evidence.State != EffectAttemptState.NeverDispatched)
            return disposition with { State = EffectState.UnverifiedEvidence };

        RecordEnvelope latest = LatestEffectStop(model, operation);
        if (latest.Reference != operation.Reference) return disposition with { State = EffectState.Superseded, Stop = latest };
        if (EffectReviewPolicy.ApprovalInvalidated(current)) return disposition with { State = EffectState.ReplacementInterrupted };
        if (HasEffectInvalidationMarker(operation)) return disposition with { State = EffectState.PreparationInterrupted };
        return status is "not-started" or "known-failure" ? disposition : disposition with { State = EffectState.UnverifiedLineage };
    }

    private EffectState? PredecessorSettlementProblem(EstateModel model, RecordEnvelope predecessor, RecordEnvelope settlement,
        EffectAttemptState? evidence) =>
        evidence is EffectAttemptState.PossibleDispatch or EffectAttemptState.ObservedSuccess ? EffectState.PossibleDispatch :
        EstateModel.BodyString(settlement, "status") switch
        {
            "known-failure" when VerifiedEffectFailure(model, predecessor, settlement, evidence) => null,
            "canceled" when ObservedPredecessorCancellation(model, predecessor, settlement, evidence) => null,
            "canceled" => EffectState.UnverifiedCancellation,
            _ => EffectState.UnverifiedSettlement,
        };

    private EffectState? AttemptSettlementProblem(EstateModel model, RecordEnvelope root, RecordEnvelope settlement) =>
        EffectStopIdentity.MayHaveDispatched(model, settlement) ? EffectState.PossibleDispatch
            : PredecessorSettlementProblem(model, root, settlement, AttemptEvidenceFor(model, root, settlement).State);

    internal bool CurrentUndispatchedEffect(EstateModel model, RecordEnvelope operation) =>
        DispositionOf(model, operation).State == EffectState.Active;

    private bool EffectRenderingInvalidated(EstateModel model, RecordEnvelope operation) =>
        DispositionOf(model, operation).State is EffectState.PreparationInterrupted or EffectState.ReplacementInterrupted
            or EffectState.Superseded;
}
