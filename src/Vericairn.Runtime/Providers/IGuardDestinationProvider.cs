// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;

namespace Vericairn.Runtime.Providers;

/// <summary>The provider's canonical repository identity and address for observation.</summary>
internal sealed record GuardRepositoryLocation(string Identity, string Address);

/// <summary>Optional destination resolution supplied by a checked-change provider.</summary>
internal interface IGuardDestinationProvider
{
    /// <summary>Resolves a recorded resource location, or returns null when this provider does not serve it.</summary>
    GuardRepositoryLocation? GuardDestination(JsonElement location);

    /// <summary>Returns a verified equivalent address for observation, or null when the addresses differ.</summary>
    string? MatchGuardAddress(string expectedAddress, string suppliedAddress);
}
