// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>The local Git hook checks that share a checked push adapter's range and readers.</summary>
internal interface IPushGuardAdapter : IPushAdapter
{
    /// <summary>Confirms the hook address identifies the declared remote and returns the address to observe in isolation.</summary>
    string GuardRemote(string directory, string expectedRemote, string hookAddress);

    /// <summary>Observes the default branch for a guarded repository without a checked-change declaration.</summary>
    string ObserveDefaultBranch(string directory, string remote);

    /// <summary>Verifies the proposed update without requiring its source to be checked out. Null means a permitted deletion.</summary>
    PushPlan? PrepareGuard(string directory, string remote, GuardRefUpdate update, string target, IReadOnlyList<string> recorded);

    /// <summary>Verifies the effective hook covers the worktree for this estate and repository.</summary>
    void RequireWorktreeGuard(string directory, string estateRoot, string repository);
}
