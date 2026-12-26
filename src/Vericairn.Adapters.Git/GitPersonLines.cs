// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;

namespace Vericairn.Adapters.Git;

/// <summary>
/// The lines of a commit's or a tag's text that name a person, once more in parts for the secret scanner: what stands before, between and
/// after the brackets, and what stands around each at sign.
/// </summary>
/// <remarks>
/// Most rules accept a credential only before a quote, a space, a semicolon or the end of its line. Git closes an address with a bracket, so
/// a credential that stands as an address, or before its at sign, would pass. The parts follow the unchanged text, each on a line of its own
/// below a separator that no rule reads across. A finding in a part is led back to its line and column in the text, which name its place.
/// </remarks>
internal sealed class GitPersonLines
{
    private readonly int textLines;
    private readonly (int Line, int Start)[] origins;

    private GitPersonLines(int textLines, (int Line, int Start)[] origins) => (this.textLines, this.origins) = (textLines, origins);

    /// <summary>Reads a header or a message by its bytes. Null when no line names a person. Otherwise the scanner reads the text and then
    /// <paramref name="parts"/>.</summary>
    internal static GitPersonLines? Read(ReadOnlySpan<byte> text, out byte[] parts)
    {
        parts = [];
        if (!text.Contains((byte)'<')) return null;
        var written = new List<byte>();
        var origins = new List<(int Line, int Start)>();
        int number = 0;
        for (ReadOnlySpan<byte> rest = text; !rest.IsEmpty;)
        {
            int end = rest.IndexOf((byte)'\n');
            ReadOnlySpan<byte> line = end < 0 ? rest : rest[..end];
            rest = end < 0 ? [] : rest[(end + 1)..];
            number++;
            if (PersonStart(line) is not { } start) continue;
            for (int from = start; from <= line.Length;)
            {
                int to = End(line, from, "<>"u8);
                Add(line, from, to);
                if (line[from..to].Contains((byte)'@'))
                    for (int piece = from; piece <= to; piece = End(line[..to], piece, "@"u8) + 1) Add(line, piece, End(line[..to], piece, "@"u8));
                from = to + 1;
            }
        }
        if (origins.Count == 0) return null;
        parts = text[^1] == (byte)'\n' ? [.. written] : [(byte)'\n', .. written];
        return new(number, [.. origins]);

        static int End(ReadOnlySpan<byte> line, int from, ReadOnlySpan<byte> marks) =>
            line[from..].IndexOfAny(marks) is >= 0 and var length ? from + length : line.Length;

        void Add(ReadOnlySpan<byte> line, int from, int to)
        {
            while (from < to && line[from] is (byte)' ' or (byte)'\t') from++;
            ReadOnlySpan<byte> part = line[from..to].TrimEnd(" \t\r"u8);
            if (part.IsEmpty) return;
            written.AddRange("#\n"u8);
            written.AddRange(part);
            written.Add((byte)'\n');
            origins.Add((number, from));
        }
    }

    /// <summary>The place in the text itself of a finding in a part, or null for a finding in the text.</summary>
    internal (int Line, int FirstColumn, int LastColumn)? Origin(int line, int firstColumn, int lastColumn)
    {
        // A separator stands above each part.
        int below = line - textLines - 2;
        if (below < 0 || below % 2 != 0 || below / 2 >= origins.Length) return null;
        (int own, int start) = origins[below / 2];
        return (own, start + firstColumn, start + lastColumn);
    }

    // Where the person begins in a line that names one: an author, committer or tagger line, also of a tag that a merge embeds with a space
    // before each line, or a trailer whose key says that it names a person, such as Co-authored-by and Signed-off-by.
    private static int? PersonStart(ReadOnlySpan<byte> line)
    {
        if (!line.Contains((byte)'<')) return null;
        int indent = line.Length - line.TrimStart(" \t"u8).Length;
        ReadOnlySpan<byte> named = line[indent..];
        if (named.StartsWith("author "u8)) return indent + "author ".Length;
        if (named.StartsWith("committer "u8)) return indent + "committer ".Length;
        if (named.StartsWith("tagger "u8)) return indent + "tagger ".Length;
        int colon = named.IndexOf((byte)':');
        if (colon <= 0) return null;
        ReadOnlySpan<byte> key = named[..colon].TrimEnd(" \t"u8);
        foreach (byte character in key)
            if (!char.IsAsciiLetterOrDigit((char)character) && character != (byte)'-') return null;
        return Ascii.EqualsIgnoreCase(key, "Cc"u8) || key.Length > "-by".Length && Ascii.EqualsIgnoreCase(key[^3..], "-by"u8)
            ? indent + colon + 1 : null;
    }
}
