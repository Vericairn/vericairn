// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitPushAdapter
{
    /// <inheritdoc />
    string IPushGuardAdapter.GuardRemote(string directory, string expectedRemote, string hookAddress)
    {
        // Compare the full local path when the selected provider uses a local repository, as in headless tests.
        if (Path.IsPathFullyQualified(expectedRemote) && RepositoryAddress.IsLocal(expectedRemote)
            && RepositoryAddress.IsLocal(hookAddress))
        {
            try
            {
                string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(hookAddress, directory));
                if (path == Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedRemote))) return path;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
            {
                throw WrongGuardRemote();
            }
        }

        // A repository can be recorded by an HTTPS URL that is not a GitHub owner/name.
        const string httpsPrefix = "https://";
        if (expectedRemote == hookAddress && expectedRemote.StartsWith(httpsPrefix, StringComparison.OrdinalIgnoreCase)
            && RepositoryAddress.IsNetwork(expectedRemote))
            return httpsPrefix + expectedRemote[httpsPrefix.Length..];

        // Avoid URI path normalization: an escaped separator, dot component or extra path component does not identify
        // the provider's repository. A GitHub HTTPS and SSH address may differ in scheme or letter case.
        if (GuardLocation(expectedRemote, httpsPrefix, '/') is { } expected
            && string.Equals(expected.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            var https = GuardLocation(hookAddress, httpsPrefix, '/');
            if (https is { } candidate && SameGuardLocation(candidate, expected))
                return httpsPrefix + expectedRemote[httpsPrefix.Length..];
            var ssh = GuardLocation(hookAddress, "ssh://git@", '/') ?? GuardLocation(hookAddress, "git@", ':');
            if (ssh is { } secure && SameGuardLocation(secure, expected))
                return hookAddress.StartsWith("git@", StringComparison.OrdinalIgnoreCase)
                    ? "git@" + secure.Host + ":" + secure.Repository
                    : "ssh://git@" + secure.Host + "/" + secure.Repository;
        }
        throw WrongGuardRemote();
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

    private static GuardRefusedException WrongGuardRemote() =>
        new("guard.remote", "The push address does not name the registered repository. Push to its declared remote.");

    /// <inheritdoc />
    string IPushGuardAdapter.ObserveDefaultBranch(string directory, string remote)
    {
        ProcessResult result = Remote(remote, null, ["ls-remote", "--symref", "--", remote, "HEAD"], allowSsh: true);
        string[] lines = result.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        const string prefix = "ref: refs/heads/";
        const string suffix = "\tHEAD";
        if (result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && lines.Length == 2
            && lines[0].StartsWith(prefix, StringComparison.Ordinal) && lines[0].EndsWith(suffix, StringComparison.Ordinal)
            && lines[0].Length > prefix.Length + suffix.Length && lines[1].EndsWith(suffix, StringComparison.Ordinal)
            && Patterns.Commit.IsMatch(lines[1][..^suffix.Length]))
        {
            string branch = lines[0][prefix.Length..^suffix.Length];
            if (CheckBranch(directory, branch) == true) return branch;
        }
        throw new GuardRefusedException("guard.unavailable", "The remote's default branch could not be observed. Check the remote and try again.");
    }

    /// <inheritdoc />
    PushPlan? IPushGuardAdapter.PrepareGuard(string directory, string remote, GuardRefUpdate update, string target, IReadOnlyList<string> recorded)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(recorded);
        if (update.Branch == target)
            throw new GuardRefusedException("guard.target", "The push guard protects the target branch. Push a topic branch and use checked merge.");
        try
        {
            bool? valid = CheckBranch(directory, update.Branch);
            if (valid is null) throw new ProviderRefusedException("Git could not verify the destination branch.");
            if (valid == false)
                throw new GuardRefusedException("guard.ref", "The destination is not a valid branch. Specify a branch under refs/heads/.");
            string? remoteHead = ObserveReference(remote, update.Reference, allowSsh: true);
            string targetHead = ObserveBranch(directory, remote, target, allowSsh: true)
                ?? throw new ProviderRefusedException("The remote target branch does not exist.");
            if (remoteHead != update.RemoteHead)
                throw new GuardRefusedException("guard.unavailable", "The remote branch moved after Git advertised its head. Fetch and try again.");
            if (update.Head is not { } head) return null;

            RequireCompleteHistory(directory);
            if (Read(directory, "rev-parse", "--verify", head + "^{commit}").Trim() != head)
                throw new ProviderRefusedException("The proposed branch head is not an exact commit in this clone.");
            return PrepareRange(directory, remote, update.Branch, target, head, recorded, remoteHead, targetHead, guarded: true);
        }
        catch (ProviderRefusedException error)
        {
            throw new GuardRefusedException("guard.unavailable", error.Message, error);
        }
    }

    /// <inheritdoc />
    void IPushGuardAdapter.RequireWorktreeGuard(string directory, string estateRoot, string repository) =>
        GitPushGuardHooks.RequirePresent(directory, estateRoot, repository);
}
