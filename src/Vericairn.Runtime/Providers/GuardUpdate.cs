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
internal sealed record GuardUpdate(string Destination, string? Head, string? RemoteHead);
