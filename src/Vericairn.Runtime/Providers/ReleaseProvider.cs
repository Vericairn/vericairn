// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>A request to dispatch the build that produces a release.</summary>
/// <param name="Destination">Where the release lands, named by the provider's destination setting (for GitHub, owner/name).</param>
/// <param name="Settings">The provider's settings for this operation, defaults applied (for GitHub: repository, workflow, ref, checksums).</param>
/// <param name="Inputs">The build's inputs (the version).</param>
/// <param name="ExpectedCommit">Exact commit used for admission. A provider must refuse before starting a build if its ref no longer resolves to this commit.</param>
public sealed record DispatchRequest(string Destination, IReadOnlyDictionary<string, string> Settings, IReadOnlyDictionary<string, string> Inputs, string? ExpectedCommit = null)
{
    // Only observation of an authenticated pre-upgrade receipt may take its commit from the hosted run.
    internal bool UseLegacyReceiptCommit { get; init; }

    /// <summary>A setting's value, or the fallback when the request does not carry it.</summary>
    public string Setting(string name, string fallback) => Settings.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
}

/// <summary>A followed provider redirect, with sanitized source and destination authorities.</summary>
/// <param name="From">The source authority.</param>
/// <param name="To">The destination authority.</param>
/// <param name="Status">The redirect status.</param>
public sealed record ProviderRedirect(string From, string To, int Status);

/// <summary>What a dispatch returned: a run id when the run could be identified, otherwise the operation is uncertain.</summary>
/// <param name="RunId">The run, or null.</param>
/// <param name="Url">Where to see it.</param>
/// <param name="Summary">What happened.</param>
/// <param name="At">When.</param>
public sealed record DispatchReceipt(string? RunId, string? Url, string Summary, string At)
{
    /// <summary>The provider redirects followed while preparing this dispatch.</summary>
    public IReadOnlyList<ProviderRedirect> Redirects { get; init; } = [];
}

/// <summary>A build run as observed at its host.</summary>
/// <param name="RunId">Run id.</param>
/// <param name="Status">queued, in_progress or completed.</param>
/// <param name="Conclusion">success, failure, cancelled or another conclusion once completed.</param>
/// <param name="HeadSha">The commit the run built.</param>
/// <param name="Url">Where to see it.</param>
/// <param name="At">When observed.</param>
/// <param name="Method">How the host ran it, for a verification's method (for GitHub, github-actions).</param>
/// <param name="Environment">Facts about where it ran that the host reports, never a path.</param>
public sealed record RunObservation(string RunId, string Status, string? Conclusion, string HeadSha, string Url, string At, string Method = "workflow-run", IReadOnlyDictionary<string, string>? Environment = null)
{
    /// <summary>The provider redirects followed while observing this run.</summary>
    public IReadOnlyList<ProviderRedirect> Redirects { get; init; } = [];
}

/// <summary>One asset of a release as observed, with its hash when the release's checksum file names it.</summary>
/// <param name="Name">File name.</param>
/// <param name="Bytes">Size.</param>
/// <param name="Hash">sha256:hex, or null when no checksum names the asset.</param>
public sealed record ReleaseAsset(string Name, long Bytes, string? Hash);

/// <summary>A release as observed at its destination.</summary>
/// <param name="Tag">Tag.</param>
/// <param name="Draft">Whether it is still a draft.</param>
/// <param name="Url">Where to see it.</param>
/// <param name="TargetCommit">The commit the release was created from, when known.</param>
/// <param name="PublishedAt">When it was published, once it is.</param>
/// <param name="Assets">Assets with hashes.</param>
/// <param name="At">When observed.</param>
public sealed record ReleaseObservation(string Tag, bool Draft, string? Url, string? TargetCommit, string? PublishedAt, IReadOnlyList<ReleaseAsset> Assets, string At)
{
    /// <summary>
    /// From 0.9.4: every file name the release's checksum file lists, in its order, or null when the provider did not read the
    /// checksum file, as one written before 0.9.4 does not. The observer refuses a draft whose checksum file names a file the draft
    /// does not attach (<see cref="Vericairn.Runtime.Release.ReleaseProfile.Unattached"/>).
    /// </summary>
    public IReadOnlyList<string>? ChecksumNames { get; init; }

    /// <summary>Whether the provider's proven draft needs the accepted commit set explicitly at publication.</summary>
    public bool RequiresExplicitPublicationTarget { get; init; }

    /// <summary>The provider redirects followed while observing this release.</summary>
    public IReadOnlyList<ProviderRedirect> Redirects { get; init; } = [];
}

/// <summary>The provider-verified run and exact draft from the same reconciliation.</summary>
public sealed record ReleaseDispatchObservation(RunObservation Run, ReleaseObservation Draft);

/// <summary>Settings that a release provider requires for dispatch beyond its read-only admission checks.</summary>
internal interface IReleaseDispatchSettings
{
    bool IsDispatchOnly(string setting);
}

/// <summary>Provider-specific proof selection and optional proof from a recorded dispatch receipt.</summary>
internal interface IReleaseDispatchProof
{
    string ProofProfile(DispatchRequest request);

    // Null selects the provider's existing reconciliation, including when the receipt lacks a run.
    ReleaseDispatchEvidence? ObserveReceiptProof(DispatchRequest request, string? recordedRunId);

    ReleaseDispatchEvidence ObserveReconciliationProof(DispatchRequest request, string? recordedRunId);
}

// These facts fence provider reads after dispatch. Their names are the same for every provider that declares them, so that a record keeps
// them where that provider is not installed. The provider owns the revision syntax, the list's values and its old built-in list.
internal interface IReleaseDispatchRecordFacts
{
    /// <summary>The target field with the exact revision submitted.</summary>
    const string Commit = "releaseCommit";

    /// <summary>The target field with the list of addresses that the release is read from.</summary>
    const string Authorities = "release-authorities";

    bool ValidCommit(string? declared);

    bool ValidAuthorities(string? declared);

    IReadOnlyDictionary<string, string> WithLegacyAuthorities(IReadOnlyDictionary<string, string> settings);
}

internal enum ReleaseDraftMismatch { Identity, Assets }

/// <summary>Evidence from a receipt, a completed failure, or the reason proof could not be made.</summary>
internal sealed record ReleaseDispatchEvidence(ReleaseDispatchObservation? Proof = null, RunObservation? FailedRun = null,
    string? Pending = null, ReleaseDraftMismatch? Mismatch = null)
{
    public string? RunUrl { get; init; }
}

/// <summary>
/// The release provider contract, version 1: a release is built by a dispatched build on a ref of a destination, observed as a
/// run and as a draft with the checksums of its assets, and published by the operator's own manual step, which the provider
/// names and never performs. Implementations declare their settings and the setting that names the destination; the provider
/// they serve is recorded on every operation, so an operation is always observed through the provider that dispatched it.
/// </summary>
public interface IReleaseProvider
{
    /// <summary>The contract every implementation satisfies.</summary>
    const string Contract = "vericairn.provider.release/1";

    /// <summary>The provider this implementation serves, recorded on operations: for example github-releases.</summary>
    string Provider { get; }

    /// <summary>What this implementation is, with its settings and the location keys it serves.</summary>
    ProviderDescriptor Descriptor { get; }

    /// <summary>
    /// Resolves the build's ref at its destination to an exact commit, without dispatching. Null means this implementation cannot
    /// establish it. Admission uses the caller's prepared exact commit without invoking this method; a provider may use it
    /// inside dispatch to verify ExpectedCommit before an effect. The observed run's commit is checked again.
    /// </summary>
    string? ResolveCommit(string destination, IReadOnlyDictionary<string, string> settings) => null;

    /// <summary>Dispatches the build; throws <see cref="ProviderRefusedException"/> before any effect, or <see cref="ProviderUncertainException"/> when an effect may have happened.</summary>
    DispatchReceipt Dispatch(DispatchRequest request);

    /// <summary>
    /// Dispatches under its authority fence until the provider takes ownership of the effect.
    /// Call the callback on the calling thread once the effect can proceed independently.
    /// A synchronous provider can retain the fence until it returns.
    /// </summary>
    DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
    {
        DispatchReceipt receipt = Dispatch(request);
        handedOff();
        return receipt;
    }

    /// <summary>Reads the pack's current carried provenance for the exact release request, without dispatching or writing.</summary>
    EffectReviewExposure? ReleaseExposure(DispatchRequest request) => null;

    /// <summary>Canonical destination for comparing aliases at the provider's uniqueness boundary.</summary>
    string CanonicalDestination(string destination) => destination;

    /// <summary>
    /// Whether the provider requires its exact reconciliation proof even when the dispatch returned a run ID.
    /// A provider that leaves this false forgoes repeating its original admission proof before publication.
    /// Vericairn compares the recorded run and the draft using the evidence the provider reports.
    /// </summary>
    bool RequiresDraftProof => false;

    /// <summary>Observes a run, or null when no such run exists.</summary>
    RunObservation? ObserveRun(string destination, string runId);

    /// <summary>Observes the run using the originally recorded release settings.</summary>
    RunObservation? ObserveRun(string destination, string runId, IReadOnlyDictionary<string, string> settings)
        => ObserveRun(destination, runId);

    /// <summary>
    /// Finds the run of an exact recorded dispatch using provider evidence for the destination, workflow, ref, commit and inputs.
    /// Absence or ambiguity returns null and never proves non-dispatch. This call performs no provider write.
    /// </summary>
    ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request) => null;

    /// <summary>
    /// Observes a release by tag with the checksums its settings name, or null when none exists. From 0.9.4 an implementation also
    /// reports every name its checksum file lists (<see cref="ReleaseObservation.ChecksumNames"/>), so a listed file the release does
    /// not attach is seen.
    /// </summary>
    ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings);

    /// <summary>
    /// Observes whether the exact release exists independently of whether its assets are readable.
    /// Return null only when the provider can establish absence. Refuse when release presence cannot be read.
    /// </summary>
    ReleaseObservation? ObserveReleasePresence(string destination, string tag, IReadOnlyDictionary<string, string> settings)
        => ObserveRelease(destination, tag, settings);

    /// <summary>The operator's manual publication command for a tag; the provider never runs it.</summary>
    string ManualPublicationCommand(string destination, string tag);

    /// <summary>
    /// The operator's publication command for this channel. Older providers support stable through their original member;
    /// other channels require an implementation and are never silently published as latest.
    /// </summary>
    string ManualPublicationCommand(string destination, string tag, string channel) => channel == "stable"
        ? ManualPublicationCommand(destination, tag)
        : throw new NotSupportedException($"The release provider does not support publication on channel '{channel}'.");

    /// <summary>Renders the manual command for the proven draft and its accepted commit.</summary>
    string ManualPublicationCommand(string destination, string tag, string channel, string acceptedCommit, ReleaseObservation draft)
        => ManualPublicationCommand(destination, tag, channel);

    /// <summary>
    /// Reads one asset of a release by its name; null when the release or the asset does not exist, or when the implementation reads
    /// no assets, as one written before this member was added does not. The observer reads the documentation set a draft carries
    /// this way, for the record formats the release states, and holds what it read to the hash the release's checksum file names.
    /// </summary>
    byte[]? ReadAsset(string destination, string tag, string name) => null;

    /// <summary>Reads an asset with the originally recorded release settings and returns its provider redirect evidence.</summary>
    byte[]? ReadAsset(string destination, string tag, string name, IReadOnlyDictionary<string, string> settings,
        out IReadOnlyList<ProviderRedirect> redirects)
    {
        redirects = [];
        return ReadAsset(destination, tag, name);
    }
}
