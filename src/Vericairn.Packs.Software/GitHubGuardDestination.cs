// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal sealed class GitHubGuardDestination : IGuardDestinationProvider
{
    public string Provider => "github-pull-requests";

    public bool UsesHostVisibility => true;

    public GuardDestination? Resolve(JsonElement location)
    {
        if (SoftwareGuardDestinations.Text(location, "github") is { } name && ValidRepository(name))
            return new("https://github.com/" + name + ".git", name);
        return SoftwareGuardDestinations.Text(location, "url") is { } address && RepositoryName(address) is { } repository
            ? new(address, null) { VisibilityKey = repository } : null;
    }

    public bool LocationsMatch(JsonElement first, JsonElement second) =>
        Resolve(first) is { } left && Resolve(second) is { } right
            ? MatchGuardAddress(left.Address, right.Address) is not null
            : SoftwareGuardDestinations.SameRecordedSource(first, second);

    public bool MatchesSource(JsonElement location, string identity, string? address)
    {
        if (Resolve(location) is not { } expected) return false;
        if (SoftwareGuardDestinations.Text(location, "rootCommit") is { } root) return root == identity;
        if (SoftwareGuardDestinations.Text(location, "github") is not null)
            return address is not null && string.Equals(SourceAdoption.GitHubRepository(address), expected.DeclarationKey, StringComparison.OrdinalIgnoreCase);
        return address == expected.Address && SoftwareGuardDestinations.IsHttps(address);
    }

    public string? MatchGuardAddress(string expectedAddress, string suppliedAddress)
    {
        const string httpsPrefix = "https://";
        // Avoid URI path normalization: an escaped separator, dot component or extra path component does not identify
        // the provider's repository. A GitHub HTTPS and SSH address may differ in scheme or letter case.
        if (GuardLocation(expectedAddress, httpsPrefix, '/') is { } expected
            && string.Equals(expected.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            var https = GuardLocation(suppliedAddress, httpsPrefix, '/');
            if (https is { } candidate && SameGuardLocation(candidate, expected))
                return httpsPrefix + expectedAddress[httpsPrefix.Length..];
            var ssh = GuardLocation(suppliedAddress, "ssh://git@", '/') ?? GuardLocation(suppliedAddress, "git@", ':');
            if (ssh is { } secure && SameGuardLocation(secure, expected))
                return suppliedAddress.StartsWith("git@", StringComparison.OrdinalIgnoreCase)
                    ? "git@" + secure.Host + ":" + secure.Repository
                    : "ssh://git@" + secure.Host + "/" + secure.Repository;
        }
        return null;
    }

    private static (string Host, string Repository)? GuardLocation(string address, string prefix, char separator)
    {
        if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        int split = address.IndexOf(separator, prefix.Length);
        if (split < 0) return null;
        string host = address[prefix.Length..split];
        string repository = address[(split + 1)..];
        if (separator == '/' && repository.EndsWith('/')) repository = repository[..^1];
        if (host.Length == 0 || !host.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-')
            || !ValidRepository(repository))
            return null;
        return (host, repository);
    }

    private static bool ValidRepository(string repository) => Patterns.GitHubRepository.IsMatch(repository)
        && !repository.EndsWith("/.", StringComparison.Ordinal) && !repository.EndsWith("/..", StringComparison.Ordinal);

    internal static string? RepositoryName(string address) => GuardLocation(address, "https://", '/') is { } location
        && string.Equals(location.Host, "github.com", StringComparison.OrdinalIgnoreCase) ? WithoutGitSuffix(location.Repository) : null;

    private static bool SameGuardLocation((string Host, string Repository) address, (string Host, string Repository) expected) =>
        string.Equals(address.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
        && string.Equals(WithoutGitSuffix(address.Repository), WithoutGitSuffix(expected.Repository), StringComparison.OrdinalIgnoreCase);

    private static string WithoutGitSuffix(string repository) =>
        repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? repository[..^4] : repository;
}
