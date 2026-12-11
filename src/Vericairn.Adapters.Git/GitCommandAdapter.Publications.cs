// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>
/// From 0.9.6 (FIX-208): whether a remote-tracking branch or a tag reaches each commit id a document names, read from one hardened
/// acquisition of the repository holding the path (<see cref="GitHardening"/>), without fetching or changing it. A commit only one
/// machine holds, such as one a rebase left behind, is held but reached by none; an id the clone lacks is absent when its history
/// is complete and unknown when the clone is shallow, since a branch may reach it past the clone's boundary.
/// </summary>
public sealed partial class GitCommandAdapter
{
    // Enough for every commit id a documentation set names many times over, never an unbounded number of git processes.
    private const int MaximumPublicationQueries = 1000;

    /// <inheritdoc />
    public CommitPublications? Publications(string path, IReadOnlyCollection<string> commits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(commits);
        if (!Directory.Exists(path) || commits.Count > MaximumPublicationQueries || commits.Any(c => c is null || !Patterns.Commit.IsMatch(c))) return null;
        try
        {
            using GitHardening hardening = Harden();
            (AcquisitionGitView view, AcquisitionConfiguration settings) = Acquire(hardening, path, null);
            string git = view.Directory;
            if (Git(hardening, git, out string shallowText, "rev-parse", "--is-shallow-repository") != 0) return null;
            bool shallow = shallowText.Trim() == "true";
            var publications = new Dictionary<string, CommitPublication>(StringComparer.Ordinal);
            foreach (string commit in commits.Distinct(StringComparer.Ordinal))
            {
                bool held = Git(hardening, git, out string resolved, "rev-parse", "--verify", "--quiet", commit + "^{commit}") == 0 && resolved.Trim() == commit;
                if (!held)
                {
                    publications[commit] = shallow ? CommitPublication.Unknown : CommitPublication.Absent;
                    continue;
                }

                if (Git(hardening, git, out string reached, "for-each-ref", "--count=1", "--format=%(refname)", "--contains", commit, "refs/remotes", "refs/tags") != 0) return null;
                publications[commit] = reached.Trim().Length > 0 ? CommitPublication.Published : CommitPublication.Unpublished;
            }

            return new CommitPublications(settings.Remote, publications);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException) { return null; }
    }
}
