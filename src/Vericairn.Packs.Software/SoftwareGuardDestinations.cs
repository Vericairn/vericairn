// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>Registration entry point for the Software Domain Pack's guarded repository destinations.</summary>
public static class SoftwareGuardDestinations
{
    /// <summary>Installs the pack's destination providers unless the host already serves their ids.</summary>
    public static void Register(ProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.RegisterIfAbsent(new GitHubGuardDestination());
        registry.RegisterIfAbsent(new DirectGitGuardDestination());
    }

    internal static string? Text(JsonElement location, string property) => location.ValueKind == JsonValueKind.Object
        && location.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // An exact schema identity still applies a declaration when its provider cannot resolve the location.
    internal static bool SameRecordedSource(JsonElement first, JsonElement second) => first.ValueKind == JsonValueKind.Object
        && second.ValueKind == JsonValueKind.Object
        && ResourceType.CheckedRepositoryLocationKeys(first).Intersect(ResourceType.CheckedRepositoryLocationKeys(second)).Any();

    internal static bool IsHttps(string? address) => address is not null && address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        && address == address.Trim() && !address.Any(char.IsControl) && !address.Contains("::", StringComparison.Ordinal)
        && Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0 && uri.Query.Length == 0
        && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

    private sealed class DirectGitGuardDestination : IGuardDestinationProvider
    {
        public string Provider => "git";

        public GuardDestination? Resolve(JsonElement location) => Text(location, "github") is null
            && Text(location, "url") is { } address && IsHttps(address) && GitHubGuardDestination.RepositoryName(address) is null
                ? new(address, null) : null;

        public bool LocationsMatch(JsonElement first, JsonElement second) => SameRecordedSource(first, second);

        public bool MatchesSource(JsonElement location, string identity, string? address) => Text(location, "github") is null
            && (Text(location, "rootCommit") is { } root ? root == identity : address is not null && Resolve(location)?.Address == address);

        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) => expectedAddress == suppliedAddress && IsHttps(expectedAddress)
            ? "https://" + expectedAddress["https://".Length..] : null;
    }
}
