// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitWorktreeWorkspaces
{
    /// <inheritdoc />
    public WorkspaceHistory CheckCloneHistory(string clone)
    {
        try
        {
            using GitHardening scope = GitHardening.Create();
            (AcquisitionGitView view, AcquisitionConfiguration settings) = new GitCommandAdapter().Acquire(scope, clone, null);
            if (Git(view.Directory, out string resolved, "rev-parse", "--verify", "HEAD^{commit}") == 0
                && WorkspaceGitScope.ObjectId(resolved.Trim()))
                return ReadHistory(view.Directory, clone, resolved.Trim(), settings.Remote);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable clone cannot provide an upgrade inventory.
        }
        return new(null, [], [], "The registered clone's exact head could not be verified.");
    }

    private static WorkspaceInstructions ReadInstructions(string repository, string commit)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var error = new WorkspaceInstructions(files, "The commit's instruction files could not be completely inspected.");
        try
        {
            if (!Patterns.GitObjectId.IsMatch(commit)) return error;
            using GitHardening view = GitHardening.Create();
            var clock = Stopwatch.StartNew();
            if (GitFileSource.RunIsolated(view, repository, out byte[] tree, "ls-tree", "-r", "-t", "-z", "--full-tree", commit) != 0)
                return error;
            string[] entries = new UTF8Encoding(false, true).GetString(tree).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (entries.Length > 100000) return error;
            var objectsByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in entries)
            {
                int tab = entry.IndexOf('\t', StringComparison.Ordinal);
                if (tab <= 0) return error;
                string path = entry[(tab + 1)..];
                if (!RepositoryInstructionReview.IsInstruction(path)) continue;
                string[] metadata = entry[..tab].Split(' ');
                if (!RepositoryInstructionReview.ValidPath(path) || metadata.Length != 3
                    || metadata[0] is not ("100644" or "100755") || metadata[1] != "blob"
                    || !Patterns.GitObjectId.IsMatch(metadata[2]) || !objectsByPath.TryAdd(path, metadata[2])
                    || objectsByPath.Count > RepositoryInstructionReview.MaximumFiles)
                    return new(files, "An instruction file is ambiguous, exceeds the inventory limit, or is not a regular committed file.");
            }
            if (objectsByPath.Count == 0) return new(files, null);

            using GitBlobBatch? reader = GitBlobBatch.Start(repository, view);
            if (reader is null) return error;
            long remaining = 8 * 1024 * 1024;
            foreach ((string path, string id) in objectsByPath.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                TimeSpan time = TimeSpan.FromSeconds(30) - clock.Elapsed;
                if (time <= TimeSpan.Zero || reader.Read(id, Math.Min(1048576, remaining), time) is not byte[] bytes)
                    return error;
                remaining -= bytes.Length;
                files.Add(path, bytes);
            }
            return new(files, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or ProviderRefusedException)
        {
            return error;
        }
    }

    private static string? PreparedInstructionProblem(WorkspaceSnapshot snapshot, IReadOnlyDictionary<string, string> expected)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string path, string fingerprint) in snapshot.Files)
        {
            if (path.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) || !RepositoryInstructionReview.IsInstruction(path)) continue;
            // The inventory marks directories and supplies link fingerprints without following them.
            int delimiter = fingerprint.IndexOf(':', StringComparison.Ordinal);
            if (delimiter < 0 || fingerprint.StartsWith("link:", StringComparison.Ordinal)
                || !expected.TryGetValue(path, out string? hash) || !hash.Equals("sha256:" + fingerprint[(delimiter + 1)..], StringComparison.OrdinalIgnoreCase))
                return "The prepared workspace's instruction files differ from the reviewed commit. Restore the exact reviewed bytes before starting a run.";
            seen.Add(path);
        }
        return seen.Count == expected.Count ? null : "The prepared workspace is missing instruction files from the reviewed commit.";
    }
}
