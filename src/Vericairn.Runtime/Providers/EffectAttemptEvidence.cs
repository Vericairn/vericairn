// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Providers;

/// <summary>An outcome established by the route responsible for the original attempt.</summary>
public enum EffectAttemptState
{
    /// <summary>A fenced journal or the original provider proves there was no handoff.</summary>
    NeverDispatched,
    /// <summary>A claim, an incomplete handoff, or inconclusive provider evidence requires reconciliation.</summary>
    PossibleDispatch,
    /// <summary>The original provider's successful outcome was verified against the exact outcome record.</summary>
    ObservedSuccess,
}

/// <summary>Authoritative evidence bound to the original attempt, whose record hash includes the provider and receiver.</summary>
/// <param name="Attempt">The exact original attempt, including its hash.</param>
/// <param name="State">The outcome established by the authoritative source.</param>
/// <param name="Outcome">The exact success record when <paramref name="State"/> is <see cref="EffectAttemptState.ObservedSuccess"/>.</param>
public sealed record EffectAttemptEvidence(RecordReference Attempt, EffectAttemptState State, RecordReference? Outcome = null);

/// <summary>The original attempt and current record being checked by the locked writer or a reader.</summary>
/// <remarks>Evidence readers use bounded local observations from a fenced journal or reconciliation by the original provider.
/// They verify the recorded provider, receiver and attempt before returning a proof, and leave absent or mismatched evidence unavailable.
/// A reader serves only its registered action and provider. Any ordinary reader failure, such as a timeout or an unreachable provider,
/// leaves the attempt in reconciliation: it never establishes non-dispatch and never removes the operation from a listing.
/// A cancellation record written in the current clone does not prove non-dispatch.</remarks>
public sealed class EffectAttemptEvidenceContext
{
    internal EffectAttemptEvidenceContext(EstateSession session, ProviderRegistry providers, EstateModel model,
        RecordEnvelope attempt, RecordEnvelope current)
    {
        Session = session;
        Providers = providers;
        Model = model;
        Attempt = attempt;
        Current = current;
    }

    internal EstateSession Session { get; }
    internal ProviderRegistry Providers { get; }

    /// <summary>The machine-local authority's state directory.</summary>
    public string Home => Session.Home;

    /// <summary>The local estate root for evidence scoped to this working tree.</summary>
    public string Root => Session.Root;

    /// <summary>The estate identity for the evidence lookup.</summary>
    public string Estate => Session.Manifest.Estate;

    /// <summary>The estate snapshot used for this check.</summary>
    public EstateModel Model { get; }

    /// <summary>The exact original record containing the provider and receiver pins.</summary>
    public RecordEnvelope Attempt { get; }

    /// <summary>The current record, which may be the original attempt or a proposed or stored outcome.</summary>
    public RecordEnvelope Current { get; }
}
