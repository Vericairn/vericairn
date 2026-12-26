// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;

namespace Vericairn.Adapters.Git;

/// <summary>Commit text from Git's raw object, including every header line.</summary>
internal sealed record GitCommitText(string Tree, ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Message, Encoding MessageEncoding,
    GitIdentityLocation Author, GitIdentityLocation Committer)
{
    /// <summary>
    /// The header without the tree and parent ids that it begins with and without the line that names the object of a merged signed tag:
    /// the author, the committer and every other line. No person writes those ids, and one token rule finds any bare commit id beside its
    /// keyword, which an author's or a tagger's name can hold (FIX-168, FIX-250).
    /// </summary>
    internal ReadOnlyMemory<byte> HeaderWithoutIds
    {
        get
        {
            // Read has established the tree line. Only an exact parent line is passed over, so any other line is kept.
            ReadOnlyMemory<byte> rest = Header[(Header.Span.IndexOf((byte)'\n') + 1)..];
            while (rest.Span.IndexOf((byte)'\n') is >= 0 and var end && HoldsOnlyId(rest.Span[..end], "parent "u8)) rest = rest[(end + 1)..];
            if (rest.Span.IndexOf(MergedTag) < 0) return rest;

            var kept = new MemoryStream(rest.Length);
            while (!rest.IsEmpty)
            {
                int length = rest.Span.IndexOf((byte)'\n') is >= 0 and var end ? end + 1 : rest.Length;
                if (!HoldsOnlyId(rest.Span[..length].TrimEnd((byte)'\n'), MergedTag)) kept.Write(rest.Span[..length]);
                rest = rest[length..];
            }
            return kept.ToArray();
        }
    }

    // How the header line begins under which git embeds a merged signed tag. The tag's own first line names its object.
    private static ReadOnlySpan<byte> MergedTag => "mergetag object "u8;

    private static bool HoldsOnlyId(ReadOnlySpan<byte> line, ReadOnlySpan<byte> name) =>
        line.StartsWith(name) && GitBlobBatch.IsObjectId(Encoding.ASCII.GetString(line[name.Length..]));

    internal static GitCommitText? Read(GitBlobBatch source, string commit)
    {
        if (source.ReadCommit(commit) is not { } raw || raw.AsSpan().Contains((byte)0)) return null;
        ReadOnlyMemory<byte> remaining = raw;
        int treeEnd = remaining.Span.IndexOf((byte)'\n');
        if (treeEnd <= "tree ".Length || !remaining.Span.StartsWith("tree "u8)) return null;
        string tree = Encoding.ASCII.GetString(remaining.Span["tree ".Length..treeEnd]);
        if (!GitBlobBatch.IsObjectId(tree)) return null;

        GitIdentityLocation? author = null, committer = null;
        Encoding encoding = Encoding.UTF8;
        int lineNumber = 0;
        while (true)
        {
            int end = remaining.Span.IndexOf((byte)'\n');
            if (end <= 0) break;
            ReadOnlyMemory<byte> line = remaining[..end];
            remaining = remaining[(end + 1)..];
            lineNumber++;
            if (line.Span.StartsWith("author "u8))
            {
                if (author is not null || (author = GitIdentityLocation.Read(line.Span, "author ".Length, lineNumber)) is null) return null;
            }
            else if (line.Span.StartsWith("committer "u8))
            {
                if (committer is not null || (committer = GitIdentityLocation.Read(line.Span, "committer ".Length, lineNumber)) is null) return null;
            }
            else if (line.Span.StartsWith("encoding "u8))
            {
                encoding = ReadEncoding(line.Span["encoding ".Length..]);
            }
        }

        if (remaining.IsEmpty || remaining.Span[0] != (byte)'\n' || author is not { } a || committer is not { } c) return null;
        return new(tree, raw.AsMemory(0, raw.Length - remaining.Length), remaining[1..], encoding, a, c);
    }

    private static Encoding ReadEncoding(ReadOnlySpan<byte> bytes)
    {
        // Only the message delivered to the blocked-term and hold rules needs decoding. The secret scanner reads the source bytes.
        string name = Encoding.ASCII.GetString(bytes);
        try { return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return Encoding.UTF8; }
    }
}

/// <summary>The location of a name and address in a raw header, without the text.</summary>
internal readonly record struct GitIdentityLocation(int Line, int Start, int End)
{
    internal static GitIdentityLocation? Read(ReadOnlySpan<byte> line, int prefixLength, int lineNumber)
    {
        int open = line[prefixLength..].IndexOf((byte)'<');
        int close = line[prefixLength..].IndexOf((byte)'>');
        return open >= 0 && close > open ? new(lineNumber, prefixLength + 1, prefixLength + close) : null;
    }

    internal bool Overlaps(int line, int firstColumn, int lastColumn) =>
        Line == line && firstColumn <= End && lastColumn >= Start;
}
