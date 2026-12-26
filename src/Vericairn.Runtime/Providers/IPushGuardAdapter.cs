// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>The checks that share a checked push adapter's range and readers.</summary>
internal interface IPushGuardAdapter : IPushAdapter
{
    /// <summary>Observes the default protected destination when there is no checked-change declaration.</summary>
    string ObserveDefaultTarget(string directory, string remote);

    /// <summary>Refuses update types that the adapter cannot judge under the selected settings.</summary>
    void RequireSupportedUpdates(IReadOnlyList<GuardUpdate> updates, GuardRules rules) { }

    /// <summary>Refuses a push that names the protected destination, before anything about the repository is judged.</summary>
    void RequireTargetUntouched(IReadOnlyList<GuardUpdate> updates, string target) { }

    /// <summary>Verifies the exact range, consulting recorded coverage only when it applies. A null range means a permitted deletion.</summary>
    GuardPreparation PrepareGuard(string directory, string remote, GuardUpdate update, string target,
        Func<IReadOnlyList<string>> recorded, GuardRules rules);

    /// <summary>Verifies the selected checkout shares the registered source's local guard.</summary>
    void RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository);

    /// <summary>Prepares the isolated worktree push and calls the handoff after its final checks, immediately before starting transport.</summary>
    void PushWithGuardHandoff(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded,
        string worktree, Action handoff);
}
