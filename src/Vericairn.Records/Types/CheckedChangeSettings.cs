// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using Vericairn.Records.Estate;

namespace Vericairn.Records.Types;

/// <summary>Approval for one checked-change setting that weakens its default.</summary>
internal sealed record CheckedChangeRelaxation(string Setting, string Reason, string Decision);

/// <summary>Repository settings and their declared approvals. Message defaults come from the estate's policies.</summary>
internal sealed record CheckedChangeSettings
{
    internal const string BlockedTermsSetting = "messages.blockedTerms";
    internal const string TrailerSetting = "messages.trailer";
    internal const string GuardStateSetting = "guard.state";
    internal const string GuardExemptBranchesSetting = "guard.exemptBranches";
    internal const string GuardTagsSetting = "guard.tags";
    internal const string WorkflowsSetting = "workflows";
    internal const string HostStatusSetting = "hostStatus";

    internal static CheckedChangeSettings Default { get; } = new();

    internal string? BlockedTerms { get; init; }
    internal string? Trailer { get; init; }
    internal bool GuardEnabled { get; init; } = true;
    internal bool GuardTagsAllowed { get; init; }
    internal ImmutableArray<string> GuardExemptBranches { get; init; } = [];
    // The provider supplies its default location when the declaration leaves it unset.
    internal bool WorkflowChecksEnabled { get; init; } = true;
    internal string? WorkflowAllowList { get; init; }
    internal bool HostStatusRequired { get; init; } = true;
    internal ImmutableArray<CheckedChangeRelaxation> Relaxations { get; init; } = [];

    internal bool ExemptsBranch(string branch, string target) => branch != target
        && GuardExemptBranches.Any(pattern => BranchMatches(branch, pattern));

    internal static bool BranchMatches(string branch, string pattern) =>
        pattern.Contains('*', StringComparison.Ordinal) ? PathPatterns.Matches(branch, pattern) : branch == pattern;

    // A context-free declaration reader can verify the shape of a possible approval. Only an estate snapshot can
    // decide whether a repository warning or trailer waiver is looser than its inherited default.
    internal bool IsLooser(string setting, CommitMessages.Settings? estate) => setting switch
    {
        BlockedTermsSetting => BlockedTerms == CommitMessages.Warn && estate?.Level != CommitMessages.Warn,
        TrailerSetting => Trailer == "none" && estate?.RequiresTrailers != false,
        GuardStateSetting => !GuardEnabled,
        GuardExemptBranchesSetting => !GuardExemptBranches.IsEmpty,
        GuardTagsSetting => GuardTagsAllowed,
        WorkflowsSetting => !WorkflowChecksEnabled,
        HostStatusSetting => !HostStatusRequired,
        _ => false,
    };

    internal ImmutableArray<CheckedChangeRelaxation> EffectiveRelaxations(CommitMessages.Settings estate) =>
        [.. Relaxations.Where(relaxation => IsLooser(relaxation.Setting, estate))];

    internal CommitMessages.Settings Messages(CommitMessages.Settings estate, string declaration)
    {
        // A later policy change may turn a value that equaled the estate default into a relaxation.
        // Keep the stronger estate setting until a revised declaration records approval.
        string? level = Allows(BlockedTermsSetting) ? BlockedTerms : null;
        string? trailer = Allows(TrailerSetting) ? Trailer : null;
        return estate.WithRepository(level, trailer, declaration);

        bool Allows(string setting) => !IsLooser(setting, estate) || Relaxations.Any(item => item.Setting == setting);
    }
}
