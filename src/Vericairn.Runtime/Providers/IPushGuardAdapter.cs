// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>The checks that share a checked push adapter's range and readers.</summary>
internal interface IPushGuardAdapter : IPushAdapter
{
    /// <summary>Observes the default branch for a guarded repository without a checked-change declaration.</summary>
    string ObserveDefaultBranch(string directory, string remote);

    /// <summary>Verifies the proposed update without requiring its source to be checked out. Null means a permitted deletion.</summary>
    PushPlan? PrepareGuard(string directory, string remote, GuardUpdate update, string target, IReadOnlyList<string> recorded);

    /// <summary>Verifies the selected checkout shares the registered source's local guard.</summary>
    void RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository);

    /// <summary>Prepares the isolated worktree push and calls the handoff after its final checks, immediately before starting transport.</summary>
    void PushWithGuardHandoff(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded,
        string worktree, Action handoff);
}
