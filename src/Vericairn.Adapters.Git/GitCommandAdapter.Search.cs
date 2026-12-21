// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitCommandAdapter
{
    // Bounds on one commit's read: enough for an estate many times today's size, never an unbounded read of history.
    private const int MaximumTreeFiles = 200_000;
    private const long MaximumTreeBytes = 512L * 1024 * 1024;

    /// <inheritdoc />
    public IReadOnlyList<SourceFile>? ReadTreeAtCommit(string root, string commit, IReadOnlyList<string> directories) =>
        ReadTreeAtCommit(root, commit, directories, preserveNames: false);

    IReadOnlyList<SourceFile>? IPreservedSourceTree.ReadPreservedTreeAtCommit(string root, string commit, IReadOnlyList<string> directories) =>
        ReadTreeAtCommit(root, commit, directories, preserveNames: true);

    private static List<SourceFile>? ReadTreeAtCommit(string root, string commit, IReadOnlyList<string> directories, bool preserveNames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(directories);
        if (!Directory.Exists(root) || commit is null || !Patterns.Commit.IsMatch(commit) || directories.Count == 0
            || directories.Any(d => d.Length == 0 || d.Contains('\\', StringComparison.Ordinal) || d.Split('/').Any(s => s.Length == 0 || s is "." or "..")))
            return null;

        // Read only this repository at the exact commit, never a containing repository.
        using GitHardening? hardening = GitFileSource.OpenView(root, out _);
        if (hardening is null || hardening.Acquire(root) is not { Bare: false } view || view.Root != WorkspacePaths.Canonical(root)
            || Line(hardening, root, "rev-parse", "--verify", "--quiet", commit + "^{commit}") != commit)
            return null;
        bool shallow = Line(hardening, root, "rev-parse", "--is-shallow-repository") != "false";
        if (shallow && !preserveNames) return null;

        string[] arguments = ["ls-tree", "-r", "-z", "--full-tree", commit, "--", .. directories.Select(d => ":(literal)" + d)];
        if (GitFileSource.RunIsolated(hardening, root, out byte[] listing, arguments) != 0) return null;
        if (listing.Length == 0) return [];
        if (shallow) throw new ProviderRefusedException("The registered clone is shallow.");
        var entries = new List<(string Path, string Id)>();
        var strict = new UTF8Encoding(false, true);
        foreach (Range part in listing.AsSpan().Split((byte)0))
        {
            if (listing.AsSpan(part).IsEmpty) continue;
            string entry;
            try { entry = strict.GetString(listing.AsSpan(part)); }
            catch (DecoderFallbackException)
            {
                if (preserveNames) throw new ProviderRefusedException("A committed file name cannot be decoded as UTF-8.");
                // A non-UTF-8 name cannot be a record or a pinned document's path.
                continue;
            }
            int tab = entry.IndexOf('\t');
            if (tab < 0 || entries.Count >= MaximumTreeFiles) return null;
            string[] metadata = entry[..tab].Split(' ');
            string path = entry[(tab + 1)..];
            if (metadata.Length != 3) return null;
            if (metadata[0] is not ("100644" or "100755") || metadata[1] != "blob" || (!preserveNames && !DocumentPatterns.IsSafePath(path))) continue;
            entries.Add((path, metadata[2]));
        }

        using GitBlobBatch? batch = GitBlobBatch.Start(root, hardening);
        if (batch is null) return null;
        var files = new List<SourceFile>(entries.Count);
        long total = 0;
        foreach ((string path, string id) in entries.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            byte[]? bytes = batch.Read(id);
            if (bytes is null || (total += bytes.LongLength) > MaximumTreeBytes) return null;
            files.Add(new SourceFile(path, bytes));
        }

        return files;
    }

    private static string? Line(GitHardening hardening, string root, params string[] arguments) =>
        GitFileSource.RunIsolated(hardening, root, out byte[] output, arguments) == 0 ? Encoding.UTF8.GetString(output).Trim() : null;
}
