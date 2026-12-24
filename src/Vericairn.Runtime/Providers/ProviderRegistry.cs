// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Providers;

/// <summary>
/// The implementations a host makes available, by the provider or adapter they serve. The runtime registers none: a host (the
/// command line, which also hosts the daemon) registers what its distribution ships, and an operation resolves the provider its
/// records or its request name. A name with no registered implementation is refused; nothing ever selects another.
/// </summary>
public sealed class ProviderRegistry
{
    /// <summary>The installed foundation and pack prompt definitions, independently of estate preferences.</summary>
    public Service.PromptCatalog Prompts { get; } = new();

    /// <summary>The anonymous source used to verify a published Vericairn dependency; hosts select it explicitly.</summary>
    public Vericairn.Records.Updates.IReleaseSource? VericairnReleases { get; set; }

    private readonly object gate = new();
    private readonly Dictionary<string, IReleaseProvider> releases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Release.IReleaseAdmissionCheck> releaseAdmission = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPullRequestProvider> pullRequests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPackageRegistryProvider> packages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ISecurityAdvisoryReader> advisories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IProgressTargetAdapter> progressTargets = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Func<RecordEnvelope, JsonElement, EvidenceConfirmation, EvidenceMatch>> evidenceMatchers = new(StringComparer.Ordinal);

    internal void RegisterEvidenceMatcher(string name, Func<RecordEnvelope, JsonElement, EvidenceConfirmation, EvidenceMatch> match)
    {
        lock (gate) evidenceMatchers.TryAdd(name, match);
    }

    internal EvidenceMatch MatchExternalEvidence(string name, RecordEnvelope record, JsonElement criteria, EvidenceConfirmation reads)
    {
        Func<RecordEnvelope, JsonElement, EvidenceConfirmation, EvidenceMatch>? match;
        lock (gate) match = evidenceMatchers.GetValueOrDefault(name);
        return match is null ? new(null, "This runtime has no implementation to confirm the declared source.") : match(record, criteria, reads);
    }

    private readonly Dictionary<string, IEffectReviewProvider> effectReviews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IEffectReviewProvider> historicalEffectReviews = new(StringComparer.Ordinal);
    private readonly HashSet<string> conflictingHistoricalEffectReviews = new(StringComparer.Ordinal);
    private readonly HashSet<string> effectReviewHolds = new(StringComparer.Ordinal);
    private readonly HashSet<string> conflictingEffectReviews = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Action, string Provider), Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?>> effectAttemptEvidence = [];
    private readonly HashSet<(string Action, string Provider)> conflictingEffectAttemptEvidence = [];

    internal CheckedChangeFacade? CheckedChanges { get; set; }

    private IReadOnlyList<RecordWriteRequirement> runtimeWrites = [];
    private IReadOnlyList<RecordWriteJudgment> writeJudgments = [];

    internal IReadOnlyList<RecordWriteRequirement> RuntimeWrites
    {
        get { lock (gate) return runtimeWrites; }
    }

    internal IReadOnlyList<RecordWriteJudgment> WriteJudgments
    {
        get { lock (gate) return writeJudgments; }
    }

    internal RepositoryHistoryPolicy? RepositoryHistory { get; private set; }

    internal void RegisterRepositoryHistory(RepositoryHistoryPolicy policy, RecordWriteRequirement scan,
        RecordWriteRequirement dispatch, RecordWriteJudgment judgment)
    {
        lock (gate)
        {
            if (RepositoryHistory is not null) return;
            runtimeWrites = [.. runtimeWrites, scan, dispatch];
            writeJudgments = [.. writeJudgments, judgment];
            RepositoryHistory = policy;
        }
    }

    internal Func<ProviderDescriptor, Release.IReleaseAdmissionCheck?>? ReleaseSource { get; set; }

    internal Func<CheckedChangeSettings, GuardRules>? CheckedChangeGuardRules { get; set; }

    /// <summary>Registers the installed Domain Pack's review provider if the action does not already have one.</summary>
    public bool RegisterIfAbsent(IEffectReviewProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Action);
        lock (gate)
        {
            if (effectReviews.TryAdd(provider.Action, provider)) return true;
            if (!ReferenceEquals(effectReviews[provider.Action], provider))
                conflictingEffectReviews.Add(provider.Action);
            return false;
        }
    }

    /// <summary>Installs the mandatory initial hold policy for this pack action.</summary>
    public void RegisterEffectHold(IEffectReviewProvider provider)
    {
        lock (gate)
        {
            RegisterIfAbsent(provider);
            effectReviewHolds.Add(provider.Action);
        }
    }

    internal IEffectReviewProvider? EffectHold(string action)
    {
        lock (gate)
            return effectReviewHolds.Contains(action) && !conflictingEffectReviews.Contains(action)
                ? effectReviews.GetValueOrDefault(action) : null;
    }

    /// <summary>Registers the authoritative evidence reader for the exact action and recorded provider, including its receiver.</summary>
    /// <remarks>Use this when the exit owns its own journal or verified provider reconciliation. Authority routes by the exact action
    /// and provider: another provider of the same action keeps the runtime's fenced journal. With multiple distinct registrations for
    /// one action and provider, its evidence is unavailable. A registered reader takes precedence over the runtime's fenced journal for
    /// its own route, and a hold admitted under it pins that authority.</remarks>
    public void RegisterEffectAttemptEvidence(string action, string provider, Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(read);
        lock (gate)
        {
            var key = (action, provider);
            if (!effectAttemptEvidence.TryAdd(key, read) && !effectAttemptEvidence[key].Equals(read))
                conflictingEffectAttemptEvidence.Add(key);
        }
    }

    // Whether the exact action and provider has registered authority, and its reader unless registrations conflict.
    internal bool TryEffectAttemptEvidence(string action, string? provider,
        out Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?>? read)
    {
        lock (gate)
        {
            read = null;
            if (provider is null || !effectAttemptEvidence.TryGetValue((action, provider), out var registered)) return false;
            if (!conflictingEffectAttemptEvidence.Contains((action, provider))) read = registered;
            return true;
        }
    }

    /// <summary>Registers a pack's historical review declaration for its exact action, without enabling preparation.</summary>
    /// <remarks>Two distinct declarations for an action make historical review unavailable.</remarks>
    public void RegisterHistoricalEffectReview(IEffectReviewProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Action);
        lock (gate)
        {
            if (!historicalEffectReviews.TryAdd(provider.Action, provider)
                && !ReferenceEquals(historicalEffectReviews[provider.Action], provider))
                conflictingHistoricalEffectReviews.Add(provider.Action);
        }
    }

    internal bool HasEffectReviewConflict(RecordEnvelope operation)
    {
        if (operation.Type != "operation" || EstateModel.BodyString(operation, "action") is not { } action) return false;
        lock (gate) return conflictingEffectReviews.Contains(action) || conflictingHistoricalEffectReviews.Contains(action);
    }

    internal bool RequiresEffectHold(RecordEnvelope operation)
    {
        if (!OutwardExposure.IsStop(operation) || EstateModel.BodyString(operation, "action") is not { } action) return false;
        IEffectReviewProvider? provider;
        lock (gate)
        {
            if (conflictingHistoricalEffectReviews.Contains(action)) return true;
            provider = conflictingEffectReviews.Contains(action) ? null : effectReviews.GetValueOrDefault(action);
        }
        return provider?.RequiresHold(operation.Body) == true || HistoricalEffectReview(operation)?.RequiresHold(operation.Body) == true;
    }

    internal bool DeclaresRenderOnlyEffect(RecordEnvelope operation) =>
        (EstateModel.BodyString(operation, "action") is { } action && EffectReview(action)?.IsRenderOnly(operation.Body) == true)
        || HistoricalEffectReview(operation)?.IsRenderOnly(operation.Body) == true;

    // A signed hold or review requirement carries its declaration dependency across hosts.
    internal bool UnclassifiedEffectStop(RecordEnvelope operation) =>
        OutwardExposure.IsStop(operation) && (EffectReviewPolicy.IsRequired(operation) || EffectReviewPolicy.IsRenderOnly(operation))
        && !HasEffectReviewConflict(operation) && DeclaredEffectReview(operation) is null;

    /// <summary>Returns the review provider for exactly the action named by the operation.</summary>
    public IEffectReviewProvider? EffectReview(RecordEnvelope operation)
    {
        if (operation.Type != "operation" || EstateModel.BodyString(operation, "action") is not { } action) return null;
        lock (gate)
        {
            if (conflictingEffectReviews.Contains(action)) return null;
            if (OutwardExposure.IsStop(operation) && HistoricalEffectReview(action)?.RequiresHold(operation.Body) == true)
                return EffectHold(action);
            return effectReviews.GetValueOrDefault(action)
                ?? (EffectReviewPolicy.IsRequired(operation) ? null : HistoricalEffectReview(action));
        }
    }

    // Disposition can interpret historical evidence even when the exact rendering provider is unavailable.
    internal IEffectReviewProvider? DeclaredEffectReview(RecordEnvelope operation) =>
        EffectReview(operation) ?? HistoricalEffectReview(operation);

    internal EffectReviewRequest? DescribeEffectRequest(RecordEnvelope operation) =>
        EffectReview(operation)?.DescribeRequest(operation) ?? HistoricalEffectReview(operation)?.DescribeRequest(operation);

    internal RecordEnvelope? HistoricalEffectPredecessor(EstateModel model, RecordEnvelope operation) =>
        EffectReview(operation)?.FindHistoricalPredecessor(model, operation)
        ?? HistoricalEffectReview(operation)?.FindHistoricalPredecessor(model, operation);

    private IEffectReviewProvider? HistoricalEffectReview(RecordEnvelope operation)
    {
        if (operation.Type != "operation" || EstateModel.BodyString(operation, "action") is not { } action) return null;
        lock (gate) return HistoricalEffectReview(action);
    }

    // Caller holds the registry gate.
    private IEffectReviewProvider? HistoricalEffectReview(string action) =>
        conflictingHistoricalEffectReviews.Contains(action) ? null : historicalEffectReviews.GetValueOrDefault(action);

    internal IEffectReviewProvider? EffectReview(string action)
    {
        lock (gate) return conflictingEffectReviews.Contains(action) ? null : effectReviews.GetValueOrDefault(action);
    }

    /// <summary>From 0.9.4 (WATCH-06): registers a progress-target adapter and returns its predecessor.</summary>
    public IProgressTargetAdapter? Register(IProgressTargetAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        lock (gate)
        {
            IProgressTargetAdapter? previous = progressTargets.GetValueOrDefault(adapter.Adapter);
            progressTargets[adapter.Adapter] = adapter;
            return previous;
        }
    }

    /// <summary>From 0.9.4 (WATCH-06): registers a progress-target adapter unless its id is already served.</summary>
    public bool RegisterIfAbsent(IProgressTargetAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        lock (gate) return progressTargets.TryAdd(adapter.Adapter, adapter);
    }

    /// <summary>From 0.9.4 (WATCH-06): the adapter registered for exactly this id, or null; no other adapter is ever selected.</summary>
    public IProgressTargetAdapter? ProgressTarget(string adapter)
    {
        lock (gate) return progressTargets.GetValueOrDefault(adapter);
    }

    /// <summary>From 0.9.4 (WATCH-06): the registered progress-target adapters, ordered by id.</summary>
    public IReadOnlyList<IProgressTargetAdapter> ProgressTargetAdapters
    {
        get { lock (gate) return progressTargets.Values.OrderBy(a => a.Adapter, StringComparer.Ordinal).ToArray(); }
    }

    /// <summary>Registers a security advisory reader and returns its predecessor.</summary>
    public ISecurityAdvisoryReader? Register(ISecurityAdvisoryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        lock (gate)
        {
            ISecurityAdvisoryReader? previous = advisories.GetValueOrDefault(reader.Provider);
            advisories[reader.Provider] = reader;
            return previous;
        }
    }

    /// <summary>Registers a security advisory reader unless its id is already served.</summary>
    public bool RegisterIfAbsent(ISecurityAdvisoryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        lock (gate) return advisories.TryAdd(reader.Provider, reader);
    }

    /// <summary>The reader registered for exactly this provider id, or null; no other reader is ever selected.</summary>
    public ISecurityAdvisoryReader? SecurityAdvisories(string provider)
    {
        lock (gate) return advisories.GetValueOrDefault(provider);
    }

    /// <summary>The registered security advisory readers, ordered by id.</summary>
    public IReadOnlyList<ISecurityAdvisoryReader> SecurityAdvisoryReaders
    {
        get { lock (gate) return advisories.Values.OrderBy(r => r.Provider, StringComparer.Ordinal).ToArray(); }
    }

    /// <summary>Registers an anonymous package registry provider and returns its predecessor.</summary>
    public IPackageRegistryProvider? Register(IPackageRegistryProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate)
        {
            IPackageRegistryProvider? previous = packages.GetValueOrDefault(provider.Provider);
            packages[provider.Provider] = provider;
            return previous;
        }
    }

    /// <summary>Registers a package registry provider unless its id is already served.</summary>
    public bool RegisterIfAbsent(IPackageRegistryProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate) return packages.TryAdd(provider.Provider, provider);
    }

    /// <summary>The implementation registered for exactly this package registry provider.</summary>
    public IPackageRegistryProvider? PackageRegistry(string provider)
    {
        lock (gate) return packages.GetValueOrDefault(provider);
    }

    /// <summary>The registered package registry providers, ordered by id.</summary>
    public IReadOnlyList<IPackageRegistryProvider> PackageRegistries
    {
        get { lock (gate) return packages.Values.OrderBy(p => p.Provider, StringComparer.Ordinal).ToArray(); }
    }
    private readonly Dictionary<string, ISourceAdapter> sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAgentLauncher> launchers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IWorkspaceProvider> workspaces = new(StringComparer.Ordinal);

    /// <summary>The host's adapter for checked pushes. No implementation is selected implicitly by the runtime.</summary>
    public IPushAdapter? PushAdapter { get; set; }

    /// <summary>The host's scanner for exactly the commits being pushed.</summary>
    public ISecretScanner? SecretScanner { get; set; }

    /// <summary>The host's adapter for an operator's isolated local record commit.</summary>
    public IRecordCommitAdapter? RecordCommitAdapter { get; set; }

    /// <summary>Registers a pull-request provider and returns the previous implementation.</summary>
    public IPullRequestProvider? Register(IPullRequestProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate)
        {
            IPullRequestProvider? previous = pullRequests.GetValueOrDefault(provider.Provider);
            pullRequests[provider.Provider] = provider;
            return previous;
        }
    }

    /// <summary>Registers a pull-request provider only when no implementation is already registered.</summary>
    public bool RegisterIfAbsent(IPullRequestProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate) return pullRequests.TryAdd(provider.Provider, provider);
    }

    /// <summary>The implementation serving exactly the recorded provider, or null.</summary>
    public IPullRequestProvider? PullRequests(string provider)
    {
        lock (gate) return pullRequests.GetValueOrDefault(provider);
    }

    private readonly Dictionary<string, IGuardDestinationProvider> guardDestinations = new(StringComparer.Ordinal);

    /// <summary>Installs a Domain Pack's destination capability unless the host already serves that provider id.</summary>
    public bool RegisterIfAbsent(IGuardDestinationProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate) return guardDestinations.TryAdd(provider.Provider, provider);
    }

    /// <summary>The destination capability serving exactly this provider id, or null.</summary>
    public IGuardDestinationProvider? GuardDestination(string provider)
    {
        lock (gate) return guardDestinations.GetValueOrDefault(provider);
    }

    /// <summary>The registered destination capabilities, ordered by provider id.</summary>
    public IReadOnlyList<IGuardDestinationProvider> GuardDestinationProviders
    {
        get { lock (gate) return guardDestinations.Values.OrderBy(provider => provider.Provider, StringComparer.Ordinal).ToArray(); }
    }

    /// <summary>The registry of this process, which the host fills before any operation runs.</summary>
    public static ProviderRegistry Current { get; } = new();

    /// <summary>The release providers available, ordered by provider.</summary>
    public IReadOnlyList<IReleaseProvider> ReleaseProviders
    {
        get
        {
            lock (gate)
            {
                return releases.Values.OrderBy(p => p.Provider, StringComparer.Ordinal).ToList();
            }
        }
    }

    /// <summary>The source adapters available, ordered by kind.</summary>
    public IReadOnlyList<ISourceAdapter> SourceAdapters
    {
        get
        {
            lock (gate)
            {
                return sources.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Value).ToList();
            }
        }
    }

    /// <summary>The coding-agent launchers available, ordered by launcher.</summary>
    public IReadOnlyList<IAgentLauncher> Launchers
    {
        get
        {
            lock (gate)
            {
                return launchers.Values.OrderBy(l => l.Launcher, StringComparer.Ordinal).ToList();
            }
        }
    }

    /// <summary>The workspace providers available, ordered by kind.</summary>
    public IReadOnlyList<IWorkspaceProvider> Workspaces
    {
        get
        {
            lock (gate)
            {
                return sources.Keys.Union(workspaces.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Select(Workspace).OfType<IWorkspaceProvider>().ToList();
            }
        }
    }

    /// <summary>Makes a launcher available for its launcher, replacing the one registered before; returns that one, or null.</summary>
    public IAgentLauncher? Register(IAgentLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        lock (gate)
        {
            launchers.TryGetValue(launcher.Launcher, out IAgentLauncher? previous);
            launchers[launcher.Launcher] = launcher;
            return previous;
        }
    }

    /// <summary>Makes a launcher available unless one already serves its launcher; true when it was registered.</summary>
    public bool RegisterIfAbsent(IAgentLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        lock (gate)
        {
            return launchers.TryAdd(launcher.Launcher, launcher);
        }
    }

    /// <summary>Makes a workspace provider available for its kind, replacing the one registered before; returns that one, or null.</summary>
    public IWorkspaceProvider? Register(IWorkspaceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate)
        {
            workspaces.TryGetValue(provider.Kind, out IWorkspaceProvider? previous);
            workspaces[provider.Kind] = provider;
            return previous;
        }
    }

    /// <summary>Makes a workspace provider available unless one already serves its kind; true when it was registered.</summary>
    public bool RegisterIfAbsent(IWorkspaceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate)
        {
            return workspaces.TryAdd(provider.Kind, provider);
        }
    }

    /// <summary>The launcher registered for a launcher id, or null.</summary>
    public IAgentLauncher? Launcher(string launcher)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcher);
        lock (gate)
        {
            return launchers.GetValueOrDefault(launcher);
        }
    }

    /// <summary>Removes the launcher of a launcher id; returns it, or null.</summary>
    public IAgentLauncher? RemoveLauncher(string launcher)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcher);
        lock (gate)
        {
            return launchers.Remove(launcher, out IAgentLauncher? removed) ? removed : null;
        }
    }

    /// <summary>The explicit workspace provider, or the registered source adapter's workspace operations for that kind.</summary>
    public IWorkspaceProvider? Workspace(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        lock (gate)
        {
            return workspaces.GetValueOrDefault(kind) ?? sources.GetValueOrDefault(kind)?.Workspaces;
        }
    }

    /// <summary>Makes a release provider available for its provider, replacing the one registered before; returns that one, or null.</summary>
    public IReleaseProvider? Register(IReleaseProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate)
        {
            releases.TryGetValue(provider.Provider, out IReleaseProvider? previous);
            releases[provider.Provider] = provider;
            return previous;
        }
    }

    /// <summary>Makes a release provider available unless one already serves its provider; true when it was registered.</summary>
    public bool RegisterIfAbsent(IReleaseProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (gate)
        {
            return releases.TryAdd(provider.Provider, provider);
        }
    }

    internal void RegisterReleaseAdmissionIfAbsent(string provider, Release.IReleaseAdmissionCheck check)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(check);
        lock (gate) releaseAdmission.TryAdd(provider, check);
    }

    internal Release.IReleaseAdmissionCheck? ReleaseAdmission(string provider)
    {
        lock (gate) return releaseAdmission.GetValueOrDefault(provider);
    }

    /// <summary>Makes a source adapter available for its kind, replacing the one registered before; returns that one, or null.</summary>
    public ISourceAdapter? Register(ISourceAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        lock (gate)
        {
            sources.TryGetValue(adapter.Kind, out ISourceAdapter? previous);
            sources[adapter.Kind] = adapter;
            return previous;
        }
    }

    /// <summary>Makes a source adapter available unless one already serves its kind; true when it was registered.</summary>
    public bool RegisterIfAbsent(ISourceAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        lock (gate)
        {
            return sources.TryAdd(adapter.Kind, adapter);
        }
    }

    /// <summary>Removes the release provider of a provider; returns it, or null.</summary>
    public IReleaseProvider? RemoveRelease(string provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        lock (gate)
        {
            return releases.Remove(provider, out IReleaseProvider? removed) ? removed : null;
        }
    }

    /// <summary>Removes the source adapter of a kind; returns it, or null.</summary>
    public ISourceAdapter? RemoveSource(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        lock (gate)
        {
            return sources.Remove(kind, out ISourceAdapter? removed) ? removed : null;
        }
    }

    /// <summary>The release provider registered for a provider, or null.</summary>
    public IReleaseProvider? Release(string provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        lock (gate)
        {
            return releases.GetValueOrDefault(provider);
        }
    }

    /// <summary>The release provider that serves a resource location key, or null when none or more than one does.</summary>
    public IReleaseProvider? ReleaseForLocation(string locationKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locationKey);
        lock (gate)
        {
            List<IReleaseProvider> serving = releases.Values.Where(p => p.Descriptor.ServedLocations.Contains(locationKey, StringComparer.Ordinal)).ToList();
            return serving.Count == 1 ? serving[0] : null;
        }
    }

    /// <summary>The source adapter registered for a kind, or null.</summary>
    public ISourceAdapter? Source(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        lock (gate)
        {
            return sources.GetValueOrDefault(kind);
        }
    }
}
