// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // The command scope of the calling flow (FIX-152): the command line opens one on its thread before its calls, and every call it makes
    // there, or on a task it starts, reads it; a request a daemon serves has none. It is the flow's, not the runtime's, so ending it waits
    // for nothing (a read stopped at its request limit may still hold the gate), and a call that outlives its command, as such a read
    // does, never reaches the next command's derivation.
    private static readonly AsyncLocal<CommandScope?> CurrentCommand = new();

    /// <summary>
    /// From 0.9.4 (FIX-152; design/performance.md § 3.5): opens the scope of one command, within which human status's calls (status,
    /// communication, attention) and progress share one derivation of the repository checks, the policy sections and the progress
    /// projection for one judged model. The derivation reads the working tree (the repository walk, the writing scan) and the clock, which
    /// no stamp covers, so it is never kept with the model: it ends with the scope, and a call outside any scope, such as each request a
    /// daemon serves, derives its own. Disposing the result ends the scope; a scope opened within this runtime's open scope on the same
    /// flow is that scope.
    /// </summary>
    /// <remarks>
    /// From 0.9.6 (FIX-212) the scope also opens the command's operation reads
    /// (<see cref="Vericairn.Runtime.Providers.OperationReads"/>), so the command reads each pinned commit once, unless
    /// <paramref name="reads"/> is false, as for a command that serves calls until it is stopped, whose reads stay each call's own.
    /// </remarks>
    internal IDisposable Command(bool reads = true, bool deferViewCache = false, bool presentsStatusAttention = false)
    {
        if (ScopeOf(CurrentCommand.Value) is not null) return NestedCommand.Instance;
        var scope = new CommandScope(this, CurrentCommand.Value,
            reads ? Vericairn.Runtime.Providers.OperationReads.Begin() : NestedCommand.Instance, deferViewCache, presentsStatusAttention);
        CurrentCommand.Value = scope;
        return scope;
    }

    // The CLI completes a composite view only after all of its calls and presentation succeed.
    internal void CompleteViewCommand()
    {
        lock (gate) ScopeOf(CurrentCommand.Value)?.PublishViews();
    }

    // A service read may finish after its observer has stopped waiting. Until the observer accepts completion, keep
    // its publications off both the command's pending list and the live store.
    private static readonly AsyncLocal<ViewPublication?> CurrentViewPublication = new();

    Task<StatusResponse> IEstateApi.StatusAsync(CancellationToken cancellationToken) =>
        ReadViewAsync(nameof(Status), Status, cancellationToken);

    Task<StatusResponse> IEstateApi.StatusAsync(bool includeRunHistory, CancellationToken cancellationToken) =>
        ReadViewAsync(nameof(Status), () => Status(includeRunHistory), cancellationToken);

    Task<ProgressResponse> IEstateApi.ProgressAsync(CancellationToken cancellationToken) =>
        ReadViewAsync(nameof(Progress), Progress, cancellationToken);

    Task<AttentionResponse> IEstateApi.AttentionGetAsync(string? principal, CancellationToken cancellationToken) =>
        ReadViewAsync(nameof(AttentionGet), () => AttentionGet(principal), cancellationToken);

    private Task<T> ReadViewAsync<T>(string operation, Func<T> read, CancellationToken cancellationToken) =>
        PublishViewAfterAsync(() => ClientOperation.RunSynchronousAsync(operation, read, false, this, cancellationToken), cancellationToken);

    // The daemon also defers publication until it has written the response and checked RequestAborted.
    internal async Task<T> PublishViewAfterAsync<T>(Func<Task<T>> response, CancellationToken cancellationToken)
    {
        using IDisposable retained = RetainClientOperation();
        ViewPublication? previous = CurrentViewPublication.Value;
        var operation = new ViewPublication(this, previous);
        CurrentViewPublication.Value = operation;
        try
        {
            T result = await response().ConfigureAwait(false);
            // Another request may have entered the gate while this response was being delivered.
            // Publishing an optional cache must not wait behind that request after this read has completed.
            if (operation.Publications.Count != 0 && Monitor.TryEnter(gate))
            {
                try
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        ViewPublication? outer = PublicationOf(previous);
                        CommandScope? command = ScopeOf(CurrentCommand.Value, includeEndedDeferred: true);
                        foreach (Action publish in operation.Publications) PublishView(publish, outer, command);
                    }
                }
                finally { Monitor.Exit(gate); }
            }

            return result;
        }
        finally
        {
            CurrentViewPublication.Value = previous;
        }
    }

    private ViewPublication? PublicationOf(ViewPublication? publication)
    {
        while (publication is not null && !ReferenceEquals(publication.Owner, this)) publication = publication.Outer;
        return publication;
    }

    private sealed record ViewPublication(EstateService Owner, ViewPublication? Outer)
    {
        internal List<Action> Publications { get; } = [];
    }

    private static void PublishView(Action publish, ViewPublication? operation, CommandScope? command)
    {
        if (operation is not null) operation.Publications.Add(publish);
        else if (command?.ViewPublications is { } deferred)
        {
            if (!command.Ended) deferred.Add(publish);
        }
        else publish();
    }

    private ViewRead? activeView;

    // Each service read owns its cache changes until its response has been derived. The gate serializes these scopes.
    private ViewRead BeginView()
    {
        var view = new ViewRead(this, activeView, PublicationOf(CurrentViewPublication.Value), ScopeOf(CurrentCommand.Value, includeEndedDeferred: true));
        activeView = view;
        return view;
    }

    private sealed class ViewRead(EstateService owner, ViewRead? outer, ViewPublication? operation, CommandScope? command) : IDisposable
    {
        private readonly List<Action> publications = [];
        private bool complete;

        internal Dictionary<(EstateModel Model, RecordReference Request), OperatorRequests.Disposition?> HeldRequests { get; } = [];

        internal void Stage(Action publish) => publications.Add(publish);

        internal T Complete<T>(T result)
        {
            foreach (Action publish in publications)
            {
                if (outer is not null) outer.Stage(publish);
                else PublishView(publish, operation, command);
            }
            complete = true;
            return result;
        }

        public void Dispose()
        {
            owner.activeView = outer;
            if (!complete && owner.ScopeOf(CurrentCommand.Value) is { } command) command.Derivation = new();
        }
    }

    // This runtime's open scope among the calling flow's, if it has one; an ended scope shares nothing, so a call that outlives its
    // command derives its own from then on.
    private CommandScope? ScopeOf(CommandScope? scope, bool includeEndedDeferred = false)
    {
        while (scope is not null && (!ReferenceEquals(scope.Owner, this) ||
            (scope.Ended && !(includeEndedDeferred && scope.ViewPublications is not null)))) scope = scope.Outer;
        return scope;
    }

    // The calling flow's derivation for this model: a model judged afresh within the command starts it again. Caller holds the gate, which
    // guards the derivation and its contents.
    private CommandDerivation? DerivationOf(EstateModel model)
    {
        if (ScopeOf(CurrentCommand.Value) is not { } scope) return null;
        if (!ReferenceEquals(scope.Derivation.Model, model)) scope.Derivation = new CommandDerivation { Model = model };
        return scope.Derivation;
    }

    /// <summary>The repository checks for views, run once in an open command and copied to each caller, which may add to them.</summary>
    private FindingList SharedViewRepositoryChecks(EstateModel model, bool trusted = false)
    {
        CommandDerivation? derivation = DerivationOf(model);
        if (derivation is null) return RepositoryChecks(model, forView: true, trusted: trusted);
        if (derivation.Checks is null || trusted && !derivation.TrustedChecks)
        {
            // The recipient's acknowledgment may change in another runtime before status presents attention.
            derivation.StatusAttention = PresentsStatusAttention && !trusted && !session.IsReadOnly
                ? new(session.Live.MetaValues(AttentionMetaPrefix)) : null;
            var replays = derivation.StatusAttention is { Acknowledgments.Count: > 0 } attention ? attention.Replays : null;
            derivation.Checks = RepositoryChecks(model, forView: true, trusted: trusted, replayed: replays);
            derivation.TrustedChecks = trusted;
            derivation.Progress = null;
        }
        var copy = new FindingList();
        foreach (Finding finding in derivation.Checks) copy.Add(finding);
        return copy;
    }

    /// <summary>The policy sections of a judged model, read once in an open command.</summary>
    private PolicySections SharedPolicySections(EstateModel model, Action<string, TimeSpan>? observe = null, EstateModel? judged = null)
    {
        CommandDerivation? derivation = DerivationOf(model);
        if (derivation is null) return ReadPolicySections(model, observe, judged);
        return derivation.Sections ??= ReadPolicySections(model, observe, judged);
    }

    /// <summary>The progress projection over a judged model's repository checks, derived once in an open command.</summary>
    private ProgressResponse SharedProgress(EstateModel model, FindingList? checks = null)
    {
        CommandDerivation? derivation = DerivationOf(model);
        if (derivation is null) return ProgressCore(model, checks ?? SharedViewRepositoryChecks(model));
        return derivation.Progress ??= ProgressCore(model, checks ?? SharedViewRepositoryChecks(model));
    }

    private sealed class CommandDerivation
    {
        internal EstateModel? Model { get; init; }

        internal FindingList? Checks { get; set; }

        internal bool TrustedChecks { get; set; }

        internal StatusAttentionBasis? StatusAttention { get; set; }

        internal PolicySections? Sections { get; set; }

        internal ProgressResponse? Progress { get; set; }
    }

    private sealed record StatusAttentionBasis(Dictionary<string, string> Acknowledgments)
    {
        internal Dictionary<string, EstateSession.ReplayedRecordContent> Replays { get; } = new(StringComparer.Ordinal);
    }

    // From 0.9.6 (FIX-212) a command's scope also holds its operation's shared reads: each exact commit it reads is read once.
    private sealed class CommandScope(EstateService owner, CommandScope? outer, IDisposable reads, bool deferViewCache,
        bool presentsStatusAttention) : IDisposable
    {
        private int ended;

        internal bool Ended => Volatile.Read(ref ended) != 0;

        internal EstateService Owner { get; } = owner;

        internal CommandScope? Outer { get; } = outer;

        internal bool PresentsStatusAttention { get; } = presentsStatusAttention;

        internal CommandDerivation Derivation { get; set; } = new();

        internal List<Action>? ViewPublications { get; } = deferViewCache ? [] : null;

        internal void PublishViews()
        {
            if (ViewPublications is null) return;
            foreach (Action publish in ViewPublications) publish();
            ViewPublications.Clear();
        }

        // Ends the scope on the flow that opened it, restoring the scope it was opened within.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref ended, 1) != 0) return;
            if (ReferenceEquals(CurrentCommand.Value, this)) CurrentCommand.Value = Outer;
            reads.Dispose();
        }
    }

    private sealed class NestedCommand : IDisposable
    {
        internal static readonly NestedCommand Instance = new();

        public void Dispose() { }
    }
}
