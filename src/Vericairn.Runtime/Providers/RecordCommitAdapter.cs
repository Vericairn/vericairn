// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>A clean local starting point for a single-record branch.</summary>
public sealed record RecordCommitBasis(string Branch, string Head);

/// <summary>Local repository operations only. Remote effects belong to the existing push adapter and pull-request provider.</summary>
public interface IRecordCommitAdapter
{
    /// <summary>Require the estate itself to be a clean repository root with a named branch and complete history.</summary>
    RecordCommitBasis Prepare(string directory);

    /// <summary>
    /// As <see cref="Prepare(string)"/>, tolerating only the named untracked receipts: those of the earlier action the runtime finished from
    /// its records. An adapter that does not override this tolerates none of them.
    /// </summary>
    RecordCommitBasis Prepare(string directory, IReadOnlySet<string> receipts) => Prepare(directory);

    /// <summary>Create the branch at the pinned base with only the prepared record and members present, or recognize that branch after interruption; never switch away from unrelated work.</summary>
    void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files);

    /// <summary>
    /// As <see cref="Branch(string, RecordCommitBasis, string, IReadOnlyDictionary{string, string})"/>, also tolerating the named untracked
    /// receipts. An adapter that does not override this tolerates none of them.
    /// </summary>
    void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts) =>
        Branch(directory, basis, branch, files);

    /// <summary>Commit exactly the record and generated members named by path and byte hash, or recognize their existing commit after a lost receipt. Other changes refuse.</summary>
    string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts);

    /// <summary>
    /// As <see cref="Commit(string, string, string, IReadOnlyDictionary{string, string}, IReadOnlySet{string})"/>, also committing the
    /// carried records, named by path and byte hash: the settled push and merge trail of earlier actions, still untracked in the
    /// working tree (FIX-126). An adapter that does not override this carries none of them and refuses a non-empty set.
    /// </summary>
    string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts, IReadOnlyDictionary<string, string> carried)
    {
        ArgumentNullException.ThrowIfNull(carried);
        return carried.Count == 0 ? Commit(directory, branch, basis, files, receipts)
            : throw new ProviderRefusedException("This record commit adapter cannot carry an earlier action's trail.");
    }

    /// <summary>
    /// As <see cref="Commit(string, string, string, IReadOnlyDictionary{string, string}, IReadOnlySet{string}, IReadOnlyDictionary{string, string})"/>,
    /// ending the commit's message with a closing paragraph of these exact trailer lines: those the estate requires on every pushed
    /// commit, which the checked push then finds (CODE-81). An adapter that does not override this adds none and refuses a non-empty list.
    /// </summary>
    string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts,
        IReadOnlyDictionary<string, string> carried, IReadOnlyList<string> trailers)
    {
        ArgumentNullException.ThrowIfNull(trailers);
        return trailers.Count == 0 ? Commit(directory, branch, basis, files, receipts, carried)
            : throw new ProviderRefusedException("This record commit adapter cannot end its commit with the trailer lines the estate requires; nothing was committed.");
    }

    /// <summary>
    /// Render the complete message that the trailer-aware <see cref="Commit(string, string, string, IReadOnlyDictionary{string, string}, IReadOnlySet{string}, IReadOnlyDictionary{string, string}, IReadOnlyList{string})"/>
    /// will write for the proposed record path, carried record count and exact trailer lines. This read-only preview may run before
    /// the record exists. Return null if the complete message is unavailable. An active message policy then refuses new work.
    /// </summary>
    string? PrepareCommitMessage(string recordPath, int carriedCount, IReadOnlyList<string> trailers) => null;

    /// <summary>
    /// Read the complete message of the exact commit at <paramref name="head"/> without changing the repository.
    /// Return null if it cannot be read completely. An active message policy then refuses a new push of that commit.
    /// </summary>
    string? ReadCommitMessage(string directory, string head) => null;

    /// <summary>Verify the retained commit contains exactly the original record and members on its pinned base, without changing the working tree.</summary>
    void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files);

    /// <summary>
    /// As <see cref="Verify(string, string, string, IReadOnlyDictionary{string, string})"/>, with the carried records the commit holds
    /// beside them (FIX-126). An adapter that does not override this refuses a non-empty set.
    /// </summary>
    void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> carried)
    {
        ArgumentNullException.ThrowIfNull(carried);
        if (carried.Count != 0) throw new ProviderRefusedException("This record commit adapter cannot verify an earlier action's carried trail.");
        Verify(directory, head, basis, files);
    }

    /// <summary>
    /// Verify a commit already checked by <see cref="Commit(string, string, string, IReadOnlyDictionary{string, string}, IReadOnlySet{string}, IReadOnlyDictionary{string, string}, IReadOnlyList{string})"/>
    /// uses only the runtime's generated message and its own fixed Git identities. Older commits and implementations without this proof use normal range coverage.
    /// </summary>
    bool HasRuntimeCommitMetadata(string directory, string head, string recordPath, int carriedCount, IReadOnlyList<string> trailers) => false;

    /// <summary>Require the exact branch and head with no changes except untracked, recorded receipts belonging to this action.</summary>
    void Check(string directory, string branch, string head, IReadOnlySet<string> receipts);

    /// <summary>
    /// Of the named repository-relative paths, those the working tree holds untracked, read without changing anything (FIX-126). Null
    /// when the adapter cannot say, as for an adapter that does not override this: the runtime then carries no earlier trail.
    /// </summary>
    IReadOnlySet<string>? Untracked(string directory, IReadOnlySet<string> paths) => null;
}
