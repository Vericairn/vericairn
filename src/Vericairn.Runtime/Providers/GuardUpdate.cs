// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>A guard refusal safe to report without revealing protected contents.</summary>
internal sealed class GuardRefusedException(string code, string message, Exception? cause = null) : Exception(message, cause)
{
    /// <summary>The stable refusal code printed by the guard.</summary>
    public string Code { get; } = code;
}

/// <summary>An intended change to a destination and the revision the caller observed there.</summary>
internal record GuardUpdate(string Destination, string? Head, string? RemoteHead);

/// <summary>An adapter's exact range and the judgment applicable to the proposed update.</summary>
internal sealed record GuardPreparation(PushPlan? Plan, IReadOnlyList<string> AppliedRelaxations, string? PublishedName = null);

/// <summary>A pack's approvals for optional guard rules, using destination kinds supplied by the adapter.</summary>
internal sealed record GuardRules(string? OptionalChecksExemption = null, Func<string, string?>? AllowUpdateKind = null,
    Func<string, string, string?>? ExemptDestination = null)
{
    internal static GuardRules Default { get; } = new();
}
