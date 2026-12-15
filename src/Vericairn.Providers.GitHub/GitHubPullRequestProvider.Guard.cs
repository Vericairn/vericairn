// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubPullRequestProvider
{
    GuardRepositoryLocation? IGuardDestinationProvider.GuardDestination(JsonElement location)
    {
        if (location.ValueKind != JsonValueKind.Object) return null;
        if (location.TryGetProperty("github", out JsonElement named) && named.ValueKind == JsonValueKind.String
            && named.GetString() is { } destination && Patterns.GitHubRepository.IsMatch(destination))
            return new(destination.ToLowerInvariant(), PushRemote(destination));
        if (!location.TryGetProperty("url", out JsonElement recorded) || recorded.ValueKind != JsonValueKind.String
            || recorded.GetString() is not { } address || !Uri.TryCreate(address, UriKind.Absolute, out Uri? url)
            || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort
            || !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || url.UserInfo.Length != 0
            || url.Query.Length != 0 || url.Fragment.Length != 0) return null;
        string repository = WithoutGitSuffix(url.AbsolutePath.Trim('/'));
        return Patterns.GitHubRepository.IsMatch(repository) ? new(repository.ToLowerInvariant(), address) : null;
    }

    string? IGuardDestinationProvider.MatchGuardAddress(string expectedAddress, string suppliedAddress)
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
            || !Patterns.GitHubRepository.IsMatch(repository) || repository.EndsWith("/.", StringComparison.Ordinal)
            || repository.EndsWith("/..", StringComparison.Ordinal))
            return null;
        return (host, repository);
    }

    private static bool SameGuardLocation((string Host, string Repository) address, (string Host, string Repository) expected) =>
        string.Equals(address.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
        && string.Equals(WithoutGitSuffix(address.Repository), WithoutGitSuffix(expected.Repository), StringComparison.OrdinalIgnoreCase);

    private static string WithoutGitSuffix(string repository) =>
        repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? repository[..^4] : repository;
}
