// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using Vericairn.Protocol;

namespace Vericairn.Adapters.Git;

internal sealed record GitHistorySource(string ObjectId, string Kind, GitIdentityLocation? Author = null,
    GitIdentityLocation? Committer = null);

/// <summary>Maps scanner coordinates back to repository objects without using a repository file path.</summary>
internal sealed record GitHistoryScanLocations(string? MetadataCommit, IReadOnlyList<GitHistorySource> Metadata,
    IReadOnlySet<string> Commits, IReadOnlyDictionary<string, string> StandaloneTrees)
{
    private const int MetadataFilesPerFolder = 1000;

    internal static string MetadataPath(int index) =>
        "metadata/" + (index / MetadataFilesPerFolder).ToString(CultureInfo.InvariantCulture)
            + "/" + index.ToString(CultureInfo.InvariantCulture);

    internal HistoryScanFinding? Resolve(string commit, string path, string rule, int line, int firstColumn, int lastColumn)
    {
        if (commit != MetadataCommit)
        {
            if (path.Length != 0) return null;
            if (StandaloneTrees.TryGetValue(commit, out string? tree)) return new(tree, "content", rule);
            return Commits.Contains(commit) ? new(commit, "content", rule) : null;
        }

        int slash = path.LastIndexOf('/');
        if (slash < 0 || !int.TryParse(path.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            || index >= Metadata.Count || MetadataPath(index) != path)
            return null;
        GitHistorySource source = Metadata[index];
        string kind = source.Author?.Overlaps(line, firstColumn, lastColumn) == true
            || source.Committer?.Overlaps(line, firstColumn, lastColumn) == true ? "author" : source.Kind;
        return new(source.ObjectId, kind, rule);
    }
}
