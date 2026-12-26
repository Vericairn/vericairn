// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Changes;

/// <summary>The one comparison that answers whether two recorded locations can name the same repository.</summary>
/// <remarks>
/// A match can refuse a registration or a push. It never allows a move: a revision still compares the destinations its
/// locations resolve to.
/// </remarks>
internal static class RecordedLocations
{
    private const string RootCommit = "rootCommit";

    /// <summary>A field of the first location and the field of the second that names the same repository.</summary>
    internal readonly record struct Match(string First, string Second);

    /// <summary>Compares each field of one location with each field of the other through the installed providers' own comparison.</summary>
    internal static IReadOnlyList<Match> Matches(IReadOnlyList<IGuardDestinationProvider> providers, JsonElement first, JsonElement second)
    {
        // A fork has the root commit of its source, so a root commit says nothing about two records that each have a location.
        // Beside a record that holds nothing else, it cannot be ruled out.
        bool compareRoots = HoldsOnlyRootCommit(first) || HoldsOnlyRootCommit(second);
        (string Name, JsonElement Location)[] left = Fields(first);
        (string Name, JsonElement Location)[] right = Fields(second);
        return [.. from one in left
                   from other in right
                   where (compareRoots || one.Name != RootCommit || other.Name != RootCommit)
                       && providers.Any(provider => provider.LocationsMatch(one.Location, other.Location))
                   select new Match(one.Name, other.Name)];
    }

    /// <summary>Another name or address of the location that is a different repository than this field, or null.</summary>
    internal static string? OtherRepository(IReadOnlyList<IGuardDestinationProvider> providers, JsonElement location, string field)
    {
        JsonElement named = Fields(location).First(entry => entry.Name == field).Location;
        return Places(location).FirstOrDefault(entry => entry.Name != field
            && !providers.Any(provider => provider.LocationsMatch(entry.Location, named))).Name;
    }

    /// <summary>Whether the location records the repository's first commit and no name or address.</summary>
    internal static bool HoldsOnlyRootCommit(JsonElement location) => Fields(location) is [{ Name: RootCommit }];

    /// <summary>The recorded names and addresses, each as a location of its own.</summary>
    internal static IEnumerable<(string Name, JsonElement Location)> Places(JsonElement location) =>
        Fields(location).Where(field => field.Name != RootCommit);

    // Each field stands alone, so that a provider which reads one field first still compares the others.
    private static (string Name, JsonElement Location)[] Fields(JsonElement location) => location.ValueKind != JsonValueKind.Object ? []
        : [.. location.EnumerateObject().Where(field => field.Value.ValueKind == JsonValueKind.String)
            .Select(field => (field.Name, JsonSerializer.SerializeToElement(new Dictionary<string, string?> { [field.Name] = field.Value.GetString() })))];
}
