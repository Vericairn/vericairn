// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.RegularExpressions;
using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

internal sealed record SpacingOccurrence(string Token, int Line, int ByteOffset, int ByteLength, Finding Diagnostic);

// A finite line grammar, shared by the existing check and the snapshot evaluator. No Markdown rendering,
// environment, clock or source access occurs here. Offsets always refer to the original UTF-8 text.
internal static partial class WritingScanner
{
    internal const string Contract = "vericairn.writing-spacing/3";
    private static readonly HashSet<string> Allowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        "base", "http", "https", "html", "python", "sqlite", "float", "uint", "utf", "unicode", "windows", "macos", "ipv", "mp", "ecdsa", "sha",
    };

    // Ownership comes from the same current declarations, repository identities and bounded paths
    // as generator verification. A generated file's other content checks still apply.
    internal static IReadOnlyList<SpacingOccurrence> ScanFile(EstateModel model, string? repository, string text, string path)
    {
        RecordEnvelope[] owners = model.Current("living-document").Where(d => DocumentSourceGraph.Repository(model, d) == repository
            && GeneratedDocumentContract.Owns(d, path) && !GeneratedDocumentContract.IsRetired(model, d)).ToArray();
        if (owners.Any(d => EstateModel.BodyString(d, "kind") == "generated")) return [];
        List<(int From, int To)> regions = [];
        foreach (RecordEnvelope owner in owners.Where(d => EstateModel.BodyString(d, "kind") == "authored"))
        foreach (var region in DocumentChecks.Regions(owner))
            if (GeneratedRegions.Find(text, region.Id) is { } bounds) regions.Add(bounds);
        return Scan(text, path, regions);
    }

    // Record fields have no file ownership exclusions.
    internal static IReadOnlyList<SpacingOccurrence> Scan(string text, string location) => Scan(text, location, []);

    private static List<SpacingOccurrence> Scan(string text, string location, IReadOnlyList<(int From, int To)> regions)
    {
        List<SpacingOccurrence> occurrences = [];
        foreach ((string rawLine, int lineNumber, int byteOffset) in LinesOutsideFences(text, regions))
        {
            string line = CodeSpan().Replace(rawLine, m => new string(' ', m.Length));
            foreach (Match match in WordRunIntoNumber().Matches(line))
            {
                if (Allowlist.Contains(match.Groups["word"].Value)) continue;
                occurrences.Add(new(match.Value, lineNumber, byteOffset + Encoding.UTF8.GetByteCount(rawLine.AsSpan(0, match.Index)),
                    Encoding.UTF8.GetByteCount(rawLine.AsSpan(match.Index, match.Length)),
                    new(Severity.Warning, "writing.spacing", location + ":" + lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        SpacingMessage(match.Value))));
            }
        }
        return occurrences;
    }

    internal static string SpacingMessage(string token) =>
        "'" + token + "': put a space between the word and the number, or write an identifier as code.";

    internal static IEnumerable<(string Text, int Line, int ByteOffset)> LinesOutsideFences(string text) => LinesOutsideFences(text, []);

    private static IEnumerable<(string Text, int Line, int ByteOffset)> LinesOutsideFences(string text, IReadOnlyList<(int From, int To)> regions)
    {
        int lineNumber = 0, byteOffset = 0, characterOffset = 0, fenceLength = 0;
        char fence = '\0';
        foreach (string rawLine in text.Split('\n'))
        {
            lineNumber++;
            bool generated = regions.Any(r => characterOffset >= r.From && characterOffset < r.To);
            characterOffset += rawLine.Length + 1;
            // Generated fences cannot change how the surrounding authored lines are parsed.
            // Advance offsets through the original bytes even when a line is excluded.
            if (generated)
            {
                byteOffset += Encoding.UTF8.GetByteCount(rawLine) + 1;
                continue;
            }
            ReadOnlySpan<char> fenceLine = rawLine.AsSpan().TrimEnd('\r');
            int spaces = 0;
            while (spaces < fenceLine.Length && fenceLine[spaces] == ' ') spaces++;
            int run = 0;
            char marker = spaces < fenceLine.Length ? fenceLine[spaces] : '\0';
            if (spaces <= 3 && marker is '`' or '~')
                while (spaces + run < fenceLine.Length && fenceLine[spaces + run] == marker) run++;
            bool skip = fenceLength > 0;
            if (fenceLength > 0)
            {
                if (marker == fence && run >= fenceLength && fenceLine[(spaces + run)..].IndexOfAnyExcept(' ', '\t') < 0) fenceLength = 0;
            }
            else if (run >= 3 && (marker == '~' || !fenceLine[(spaces + run)..].Contains('`')))
            {
                fence = marker; fenceLength = run; skip = true;
            }
            if (!skip) yield return (rawLine, lineNumber, byteOffset);
            byteOffset += Encoding.UTF8.GetByteCount(rawLine) + 1;
        }
    }

    [GeneratedRegex("`[^`]*`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"(?<![A-Za-z0-9_./:\\-])(?<word>[A-Za-z][a-z]{3,})(?<number>[0-9]+)(?![A-Za-z0-9_/:-]|\.[0-9A-Za-z])")]
    private static partial Regex WordRunIntoNumber();
}
