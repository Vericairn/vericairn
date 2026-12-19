// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Serialization;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

/// <summary>A workspace a run works in: a directory on this machine, on a work branch of a repository, and never the shared clone itself.</summary>
/// <param name="Path">The workspace's directory on this machine; never recorded.</param>
/// <param name="Branch">The work branch it is on.</param>
/// <param name="Commit">The commit it was at once prepared.</param>
/// <param name="Reused">True when an earlier run's workspace on the same branch was taken up again, whether or not the contents were replaced by a clean checkout.</param>
public sealed record PreparedWorkspace(string Path, string Branch, string Commit, bool Reused);

/// <summary>The read-only Git history of the exact head a new run would start from.</summary>
public sealed record WorkspaceHistory(string? Head, IReadOnlyList<string> Commits, IReadOnlyList<string> Roots, string? Problem)
{
    /// <summary>The checkout's local refusal detail for launch or a check.</summary>
    public string? CheckoutProblem { get; init; }

    internal bool MissingCheckHistory { get; init; }

    /// <summary>The actual parent edges for each inventoried commit.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Parents { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>The registered clone's origin, when configured. Machine-only and never recorded in exposure.</summary>
    public string? Remote { get; init; }

    /// <summary>Renders a range of inventoried commits in the workspace's isolated Git view, when implemented.</summary>
    public Func<string, string, string?>? RenderRange { get; init; }

    /// <summary>Reads the exact bytes of instruction files in an inventoried commit.</summary>
    public Func<string, WorkspaceInstructions>? ReadInstructionFiles { get; init; }
}

/// <summary>Regular instruction files and any reason the committed inventory is incomplete.</summary>
public sealed record WorkspaceInstructions(IReadOnlyDictionary<string, byte[]> Files, string? Problem);

/// <summary>The commits the worker could personally observe at settlement.</summary>
public sealed record WorkspaceCommits(string Base, string Head);

/// <summary>A local inventory of workspace files; fingerprints and local configuration never enter a record.</summary>
/// <param name="Files">Repository-relative names and content or link fingerprints.</param>
/// <param name="Problem">Why the inventory is incomplete, when it is.</param>
/// <param name="Identity">An opaque local fingerprint of the physical workspace directory, when supplied by the provider.</param>
/// <param name="GitDirectory">The original Git object and reference directory, local only, pinned before launch.</param>
/// <param name="CommittedPaths">Paths changed in the run branch's head or any commit since its baseline.</param>
public sealed record WorkspaceSnapshot(IReadOnlyDictionary<string, string> Files, string? Problem = null, string? Identity = null, string? GitDirectory = null, IReadOnlyList<string>? CommittedPaths = null)
{
    [JsonInclude]
    internal string? InstructionProblem { get; init; }

    /// <summary>Opaque provider fields retained in the local snapshot under their original wire names.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ProviderMetadata { get; init; }

    /// <summary>The exact run-branch head inspected by the committed scope audit, local only.</summary>
    public string? Head { get; init; }

    /// <summary>Worker exports omitted from settlement changes, retained locally for unused-workspace cleanup.</summary>
    public IReadOnlyDictionary<string, string>? RunFiles { get; init; }

    /// <summary>Before a run, the hash of the repository's info/exclude, so settlement applies it only when the run left it unchanged.</summary>
    public string? ExcludeHash { get; init; }

    /// <summary>At settlement, the ignore files that differ from the run's starting rules; settlement never applies them.</summary>
    public IReadOnlyList<string>? IgnoreChanges { get; init; }
}

/// <summary>The exact repository configuration bytes a person's signed review covers.</summary>
public sealed record RepositoryConfigurationReview(string Config, string? WorktreeConfig);

/// <summary>
/// The workspace operations exposed by a source adapter: an isolated working tree on a work branch, made from this
/// machine's registered clone of it and never the clone's own working tree. The workspace stays after the run, for review.
/// </summary>
public interface IWorkspaceProvider
{
    /// <summary>The current contract, which prepares a clean checkout for launches.</summary>
    const string Contract = "vericairn.workspace/2";

    /// <summary>The original preparation contract, still usable to prepare a workspace without launching a harness.</summary>
    const string LegacyContract = "vericairn.workspace/1";

    /// <summary>The kind of repository it prepares workspaces of, which the registry keys it by: git.</summary>
    string Kind => "git";

    /// <summary>What this implementation is.</summary>
    ProviderDescriptor Descriptor { get; }

    /// <summary>
    /// Prepares the workspace of a work branch at a directory from a clone, the branch made from a base reference (the clone's HEAD
    /// when null) when it does not exist yet, or takes up again the workspace already there on that branch. Throws
    /// <see cref="ProviderRefusedException"/> with the reason when it cannot.
    /// </summary>
    PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory);

    /// <summary>Prepares at the requested directory, or reuses this branch's existing workspace only within the selected workspace root.</summary>
    PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory, string workspaceRoot) => Prepare(clone, branch, baseReference, directory);

    /// <summary>Prepares a workspace with the supplied signed reviews of its source configuration.</summary>
    PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory, string workspaceRoot,
        IReadOnlyList<RepositoryConfigurationReview> configurationReviews) => Prepare(clone, branch, baseReference, directory, workspaceRoot);

    /// <summary>Prepares only the exact branch head's committed history, without earlier workspace residue.</summary>
    PreparedWorkspace PrepareClean(string clone, string branch, string? baseReference, string directory, string workspaceRoot) =>
        throw new ProviderRefusedException("This workspace provider does not implement clean checkout preparation. Upgrade it to vericairn.workspace/2 with PrepareClean, or select the built-in Git workspace provider.");

    /// <summary>Prepares a clean checkout with the supplied signed reviews of its source configuration.</summary>
    PreparedWorkspace PrepareClean(string clone, string branch, string? baseReference, string directory, string workspaceRoot,
        IReadOnlyList<RepositoryConfigurationReview> configurationReviews) => PrepareClean(clone, branch, baseReference, directory, workspaceRoot);

    /// <summary>Reads the exact history a clean preparation would use, without making or updating a workspace.</summary>
    WorkspaceHistory CheckHistory(string clone, string branch, string? baseReference, string directory, string workspaceRoot) =>
        new(null, [], [], "This workspace provider does not implement CheckHistory for a clean checkout.") { MissingCheckHistory = true };

    /// <summary>Reads the exact history using the same source configuration reviews as clean preparation.</summary>
    WorkspaceHistory CheckHistory(string clone, string branch, string? baseReference, string directory, string workspaceRoot,
        IReadOnlyList<RepositoryConfigurationReview> configurationReviews) => CheckHistory(clone, branch, baseReference, directory, workspaceRoot);

    /// <summary>Reads commit history through the source's object store, without inspecting the working tree.</summary>
    WorkspaceHistory CheckCommitHistory(string clone, string head) =>
        new(null, [], [], "This workspace provider cannot verify the exact commits of a repository review.");

    /// <summary>Reads the registered clone's committed head for the upgrade instruction review request.</summary>
    WorkspaceHistory CheckCloneHistory(string clone) =>
        new(null, [], [], "This workspace provider cannot verify the clone's committed head.");

    /// <summary>Refuses a prepared checkout no longer matching its isolated Git history.</summary>
    void CheckPreparedHistory(PreparedWorkspace workspace) { }

    /// <summary>Verifies the prepared checkout still contains exactly the instruction files whose bytes were admitted.</summary>
    string? CheckPreparedInstructions(PreparedWorkspace workspace, IReadOnlyDictionary<string, string> instructions) =>
        "This workspace provider cannot verify the prepared instruction files.";

    /// <summary>The exact base and head of a completed workspace audit. Absence establishes no commit coverage.</summary>
    WorkspaceCommits? SettlementCommits(PreparedWorkspace workspace) => null;

    /// <summary>Creates one commit from audited changes in an eligible clean run. Returns only the commit this worker created.</summary>
    string? CommitCleanChanges(PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted, IReadOnlyList<string> excluded) => null;

    /// <summary>Captures tracked and non-ignored workspace files before launch for the settlement's scope audit.</summary>
    WorkspaceSnapshot Capture(PreparedWorkspace workspace) => new(new Dictionary<string, string>(StringComparer.Ordinal), "This workspace provider supplies no file inventory.");

    /// <summary>
    /// After a refusal before dispatch, removes only a workspace this preparation created and can prove still unused, allowing
    /// only the worker's exported brief. Reused workspaces always stay. Returns null when removed, otherwise preservation guidance.
    /// </summary>
    string? DiscardUnused(PreparedWorkspace workspace, WorkspaceSnapshot? exported, string brief) => "This workspace provider cannot prove the workspace is unused.";

    /// <summary>Compares changes since launch with the assignment's permitted repository-relative paths.</summary>
    RunScope CheckScope(PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted) => new(0, 0, [], "This workspace provider cannot verify assignment scope.");

    /// <summary>
    /// From 0.9.4 (CODE-73): compares changes since launch with the assignment's permitted paths less its exclusions, counting a changed
    /// path that matches an exclusion as outside. An implementation that cannot apply exclusions reports its audit incomplete whenever the
    /// brief names one.
    /// </summary>
    RunScope CheckScope(PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted, IReadOnlyList<string> excluded)
    {
        ArgumentNullException.ThrowIfNull(excluded);
        RunScope scope = CheckScope(workspace, baseline, permitted);
        return excluded.Count == 0 ? scope : scope with { Problem = scope.Problem ?? "This workspace provider cannot apply the brief's exclusions; assignment scope is unverified." };
    }

    /// <summary>Reports provider-specific workspace audit findings after the final scope check.</summary>
    IReadOnlyList<RunSignal> SettlementSignals(PreparedWorkspace workspace, DateTimeOffset observedAt) => [];

    /// <summary>After settlement, retains the audited branch in the registered clone for review. Returns a path-free refusal, or null.</summary>
    string? RetainForReview(PreparedWorkspace workspace) => null;
}
