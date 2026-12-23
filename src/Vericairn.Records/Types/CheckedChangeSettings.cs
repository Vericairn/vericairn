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

    internal static CheckedChangeSettings Default { get; } = new();

    internal string? BlockedTerms { get; init; }
    internal string? Trailer { get; init; }
    internal bool HasExactTrailer => Trailer is not null and not "none";
    internal CheckedChangeDomainSettings Domain { get; init; } = CheckedChangeDomainSettings.Default;
    internal ImmutableArray<CheckedChangeRelaxation> Relaxations { get; init; } = [];

    // A context-free declaration reader can verify the shape of a possible approval. Only an estate snapshot can
    // decide whether a repository warning or trailer override is looser than its inherited default.
    internal bool IsLooser(string setting, CommitMessages.Settings? estate) => setting switch
    {
        BlockedTermsSetting => BlockedTerms == CommitMessages.Warn && estate?.Level != CommitMessages.Warn,
        TrailerSetting => Trailer is { } line && (estate is null
            || (line == "none" ? estate.RequiresTrailers : !estate.AcceptsSoleTrailer(line))),
        _ => Domain.LooserSettings.Contains(setting, StringComparer.Ordinal),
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
