// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;

namespace Vericairn.Adapters.Git;

/// <summary>Commit text from Git's raw object, with each identity field as its own byte span.</summary>
internal sealed record GitCommitText(ReadOnlyMemory<byte> Message, Encoding MessageEncoding,
    ReadOnlyMemory<byte> AuthorName, ReadOnlyMemory<byte> AuthorAddress, ReadOnlyMemory<byte> CommitterName, ReadOnlyMemory<byte> CommitterAddress)
{
    internal static GitCommitText? Read(GitBlobBatch source, string commit)
    {
        if (source.ReadCommit(commit) is not { } raw || raw.AsSpan().Contains((byte)0)) return null;
        ReadOnlyMemory<byte> remaining = raw;
        (ReadOnlyMemory<byte> Name, ReadOnlyMemory<byte> Address)? author = null, committer = null;
        Encoding encoding = Encoding.UTF8;
        while (true)
        {
            int end = remaining.Span.IndexOf((byte)'\n');
            if (end <= 0) break;
            ReadOnlyMemory<byte> line = remaining[..end];
            remaining = remaining[(end + 1)..];
            if (line.Span.StartsWith("author "u8))
            {
                if (author is not null || (author = Identity(line["author ".Length..])) is null) return null;
            }
            else if (line.Span.StartsWith("committer "u8))
            {
                if (committer is not null || (committer = Identity(line["committer ".Length..])) is null) return null;
            }
            else if (line.Span.StartsWith("encoding "u8))
            {
                encoding = ReadEncoding(line.Span["encoding ".Length..]);
            }
        }

        if (remaining.IsEmpty || remaining.Span[0] != (byte)'\n' || author is not { } a || committer is not { } c) return null;
        return new(remaining[1..], encoding, a.Name, a.Address, c.Name, c.Address);
    }

    private static (ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)? Identity(ReadOnlyMemory<byte> header)
    {
        int open = header.Span.IndexOf((byte)'<');
        int close = header.Span.IndexOf((byte)'>');
        if (open < 0 || close <= open) return null;
        int end = open;
        while (end > 0 && header.Span[end - 1] is (byte)' ' or (byte)'\t') end--;
        return (header[..end], header[(open + 1)..close]);
    }

    private static Encoding ReadEncoding(ReadOnlySpan<byte> bytes)
    {
        // Only the message delivered to the blocked-term and hold rules needs decoding. The secret scanner reads the source bytes.
        string name = Encoding.ASCII.GetString(bytes);
        try { return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return Encoding.UTF8; }
    }
}
