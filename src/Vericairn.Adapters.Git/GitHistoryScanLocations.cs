// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using Vericairn.Protocol;

namespace Vericairn.Adapters.Git;

internal sealed record GitHistorySource(string ObjectId, string Kind, GitIdentityLocation? Author = null,
    GitIdentityLocation? Committer = null)
{
    /// <summary>The parts of the text's person lines, which follow the text in the scanned file.</summary>
    internal GitPersonLines? People { get; init; }
}

/// <summary>One row of the scanner's report: safe coordinates and the rule, never the text.</summary>
internal readonly record struct GitScanRow(string Commit, string Path, string Rule, int Line, int FirstColumn, int LastColumn);

/// <summary>Maps scanner coordinates back to repository objects without using a repository file path.</summary>
internal sealed record GitHistoryScanLocations(string? MetadataCommit, IReadOnlyList<GitHistorySource> Metadata,
    IReadOnlySet<string> Commits, IReadOnlyDictionary<string, string> StandaloneTrees)
{
    private const int MetadataFilesPerFolder = 1000;

    internal static string MetadataPath(int index) =>
        "metadata/" + (index / MetadataFilesPerFolder).ToString(CultureInfo.InvariantCulture)
            + "/" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>The finding of each row, or null when a row names no place of this scan.</summary>
    /// <remarks>A credential in a person's line can be found in the line and again in its parts. It is one finding, at its place in the line.</remarks>
    internal IReadOnlyList<HistoryScanFinding>? Resolve(IReadOnlyList<GitScanRow> rows)
    {
        var findings = new List<HistoryScanFinding>();
        var parts = new List<(int Index, GitScanRow Place)>();
        var reported = new Dictionary<(int Index, string Rule, int Line), List<GitScanRow>>();
        foreach (GitScanRow row in rows)
        {
            if (row.Commit != MetadataCommit)
            {
                if (row.Path.Length != 0) return null;
                if (StandaloneTrees.TryGetValue(row.Commit, out string? tree)) findings.Add(new(tree, "content", row.Rule));
                else if (Commits.Contains(row.Commit)) findings.Add(new(row.Commit, "content", row.Rule));
                else return null;
                continue;
            }

            int slash = row.Path.LastIndexOf('/');
            if (slash < 0 || !int.TryParse(row.Path.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                || index >= Metadata.Count || MetadataPath(index) != row.Path)
                return null;
            if (Metadata[index].People?.Origin(row.Line, row.FirstColumn, row.LastColumn) is { } origin)
                parts.Add((index, row with { Line = origin.Line, FirstColumn = origin.FirstColumn, LastColumn = origin.LastColumn }));
            else Report(index, row);
        }

        foreach ((int index, GitScanRow place) in parts)
            if (!reported.TryGetValue((index, place.Rule, place.Line), out List<GitScanRow>? same)
                || !same.Exists(other => other.FirstColumn <= place.LastColumn && place.FirstColumn <= other.LastColumn))
                Report(index, place);
        return findings;

        void Report(int index, GitScanRow place)
        {
            GitHistorySource source = Metadata[index];
            string kind = source.Author?.Overlaps(place.Line, place.FirstColumn, place.LastColumn) == true
                || source.Committer?.Overlaps(place.Line, place.FirstColumn, place.LastColumn) == true ? "author" : source.Kind;
            findings.Add(new(source.ObjectId, kind, place.Rule));
            if (source.People is null) return;
            if (!reported.TryGetValue((index, place.Rule, place.Line), out List<GitScanRow>? same)) reported.Add((index, place.Rule, place.Line), same = []);
            same.Add(place);
        }
    }
}
