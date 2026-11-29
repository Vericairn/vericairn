// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Text;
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
        const int treeLimit = 100_000;
        const int fileLimit = 1024 * 1024;
        const int totalLimit = 8 * 1024 * 1024;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var error = new WorkspaceInstructions(files, "The commit's instruction files could not be completely inspected. Verify that the registered clone contains the complete commit, or register a complete clone. If the tree listing exceeds the inspection budget, select a commit with a smaller tree.");
        try
        {
            if (!Patterns.GitObjectId.IsMatch(commit)) return error;
            using GitHardening view = GitHardening.Create();
            var clock = Stopwatch.StartNew();
            if (GitFileSource.RunIsolated(view, repository, out byte[] tree, "ls-tree", "-r", "-t", "-z", "--full-tree", commit) != 0)
                return error;
            var objectsByPath = new Dictionary<string, string>(StringComparer.Ordinal);
            var foldedPaths = new HashSet<string>(StringComparer.Ordinal);
            ReadOnlySpan<byte> treeBytes = tree;
            int count = 0;
            foreach (Range record in treeBytes.Split((byte)0))
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(30)) return error;
                ReadOnlySpan<byte> entry = treeBytes[record];
                if (entry.IsEmpty) continue;
                if (++count > treeLimit)
                    return new(files, "The commit exceeds the 100,000-entry tree limit, including directories. Select a workspace base with at most 100,000 tree entries, or commit a smaller tree.");

                int tab = entry.IndexOf((byte)'\t');
                if (tab <= 0) return error;
                ReadOnlySpan<byte> pathBytes = entry[(tab + 1)..];
                // Git paths are bytes. Only an instruction leaf needs a path that can be represented in a review.
                string leaf = Encoding.UTF8.GetString(pathBytes[(pathBytes.LastIndexOf((byte)'/') + 1)..]);
                if (!RepositoryInstructionReview.IsInstruction(leaf)) continue;
                string path = Encoding.UTF8.GetString(pathBytes);
                string quotedPath = JsonSerializer.Serialize(path);
                if (!RepositoryInstructionReview.ValidPath(path))
                    return new(files, $"The committed instruction path {quotedPath} is invalid. Rename it to a valid UTF-8 repository-relative path of at most 400 characters and commit the fix.");

                string[] metadata = Encoding.ASCII.GetString(entry[..tab]).Split(' ');
                if (metadata.Length != 3 || !Patterns.GitObjectId.IsMatch(metadata[2])) return error;
                if (metadata[0] is not ("100644" or "100755") || metadata[1] != "blob")
                    return new(files, $"The committed instruction path {quotedPath} is not a regular file. Replace it with a regular file or remove it, and commit the fix.");
                if (!foldedPaths.Add(RepositoryInstructionReview.FoldedPath(path)))
                    return new(files, $"The committed instruction path {quotedPath} collides with another instruction path when compared without case using Unicode filename folding. Rename or remove a conflicting file and commit the fix.");
                objectsByPath.Add(path, metadata[2]);
                if (objectsByPath.Count > RepositoryInstructionReview.MaximumFiles)
                    return new(files, $"The commit exceeds the {RepositoryInstructionReview.MaximumFiles}-instruction-file limit. Consolidate or remove instruction files and commit the fix.");
            }
            if (objectsByPath.Count == 0) return new(files, null);

            using GitBlobBatch? reader = GitBlobBatch.Start(repository, view);
            if (reader is null) return error;
            long remaining = totalLimit;
            foreach ((string path, string id) in objectsByPath.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                TimeSpan time = TimeSpan.FromSeconds(30) - clock.Elapsed;
                if (time <= TimeSpan.Zero) return error;
                string quotedPath = JsonSerializer.Serialize(path);
                if (reader.Read(id, Math.Min(fileLimit, remaining), time, out bool oversized) is not byte[] bytes)
                    return oversized
                        ? new(files, $"The committed instruction file {quotedPath} exceeds 1 MiB or takes the inventory over 8 MiB. Shorten or remove instruction files and commit the fix.")
                        : error;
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

    internal static string? PreparedInstructionProblem(WorkspaceSnapshot snapshot, IReadOnlyDictionary<string, string> expected)
    {
        if (snapshot.InstructionProblem is string problem) return problem;

        // Some volumes enumerate a canonically decomposed spelling of the checked-out name.
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string path, string hash) in expected)
            if (!normalized.TryAdd(UnicodeFolding.Nfd(path), hash))
                return "The reviewed commit has conflicting Unicode spellings of an instruction path.";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string path, string fingerprint) in snapshot.Files)
        {
            if (path.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) || !RepositoryInstructionReview.IsInstruction(path)) continue;
            // The inventory marks directories and supplies link fingerprints without following them.
            int delimiter = fingerprint.IndexOf(':', StringComparison.Ordinal);
            string name = UnicodeFolding.Nfd(path);
            if (delimiter < 0 || fingerprint.StartsWith("link:", StringComparison.Ordinal)
                || !normalized.TryGetValue(name, out string? hash)
                || !hash.Equals("sha256:" + fingerprint[(delimiter + 1)..], StringComparison.OrdinalIgnoreCase) || !seen.Add(name))
                return $"The prepared workspace's instruction files differ from the reviewed commit at {JsonSerializer.Serialize(path)}. "
                    + "Remove any checkout conversion of that file from .gitattributes and commit the fix. Correct any setup command that changes instruction files, then prepare a fresh checkout.";
        }
        return seen.Count == expected.Count ? null : "The prepared workspace is missing instruction files from the reviewed commit. Correct any setup command that removes them, then prepare a fresh checkout.";
    }
}
