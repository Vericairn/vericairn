// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;

namespace Vericairn.Runtime.Providers;

/// <summary>A Domain Pack's resolved destination for a guarded effect.</summary>
/// <param name="Address">The provider's address for observation.</param>
/// <param name="DeclarationKey">The destination key used by checked changes, when the location can serve a declaration.</param>
public sealed record GuardDestination(string Address, string? DeclarationKey)
{
    /// <summary>The provider's key for observing visibility, including locations that cannot serve a declaration.</summary>
    public string? VisibilityKey { get; init; } = DeclarationKey;
}

/// <summary>Resolves and verifies destinations for a Domain Pack's local guard.</summary>
public interface IGuardDestinationProvider
{
    /// <summary>The exact provider id served by this capability.</summary>
    string Provider { get; }

    /// <summary>Whether the guard applies host visibility rules even if the observation provider is unavailable.</summary>
    bool UsesHostVisibility => false;

    /// <summary>Resolves a recorded location, or returns null when this capability cannot supply an address.</summary>
    GuardDestination? Resolve(JsonElement location);

    /// <summary>Whether two explicitly recorded locations identify the same destination.</summary>
    bool LocationsMatch(JsonElement first, JsonElement second);

    /// <summary>Whether inspected source identity or address identifies the resource being enrolled.</summary>
    bool MatchesSource(JsonElement location, string identity, string? address);

    /// <summary>Returns the verified address to observe, or null when the supplied address does not identify the destination.</summary>
    string? MatchGuardAddress(string expectedAddress, string suppliedAddress);
}
