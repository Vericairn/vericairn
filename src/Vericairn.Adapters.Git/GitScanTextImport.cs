// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Vericairn.Adapters.Git;

/// <summary>
/// Gives the diff scanner the texts that no patch shows, each as one file of a disposable commit. The scan of a whole history and the
/// scan of an outgoing range (FIX-250) both read a commit's message, author and committer through it.
/// </summary>
/// <remarks>The input file and the repository that receives the commit belong to the scan and are deleted with it.</remarks>
internal sealed class GitScanTextImport(string folder) : IDisposable
{
    internal const string Ref = "refs/vericairn/history-text";

    private readonly FileStream input = new(Path.Combine(folder, "history-text"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
        4096, FileOptions.DeleteOnClose);
    private readonly List<GitHistorySource> fields = [];
    private readonly List<string> marks = [];

    /// <summary>The object and the kind of place of each text, in the order of the disposable commit's files.</summary>
    internal IReadOnlyList<GitHistorySource> Fields => fields;

    /// <summary>Adds one text by its bytes, whatever its encoding, and after it the parts of its lines that name a person.</summary>
    internal void Include(GitHistorySource field, ReadOnlySpan<byte> bytes)
    {
        string mark = ":" + (fields.Count + 1).ToString(CultureInfo.InvariantCulture);
        IncludeBlob(field with { People = GitPersonLines.Read(bytes, out byte[] parts) }, mark);
        Write("blob\nmark " + mark + "\ndata " + (bytes.Length + parts.Length).ToString(CultureInfo.InvariantCulture) + "\n");
        input.Write(bytes);
        input.Write(parts);
        input.WriteByte((byte)'\n');
    }

    /// <summary>Adds a blob that the receiving repository already holds, or that the input names by its mark.</summary>
    internal void IncludeBlob(GitHistorySource field, string blob)
    {
        fields.Add(field);
        marks.Add(blob);
    }

    /// <summary>Writes the disposable commit with <paramref name="fastImport"/> and returns git's exit code.</summary>
    internal int Run(ProcessStartInfo fastImport, out bool timedOut, CancellationToken cancellationToken = default)
    {
        // A disposable root presents each field as an added file to the same diff scanner as repository files.
        // Numeric paths identify the fields without including their text. Sharding keeps the import's directories small.
        Write($"commit {Ref}\ncommitter Vericairn <history@example.invalid> 0 +0000\ndata 0\n\n");
        for (int index = 0; index < marks.Count; index++)
            Write("M 100644 " + marks[index] + " " + GitHistoryScanLocations.MetadataPath(index) + "\n");
        Write("\ndone\n");
        input.Position = 0;
        return GitFileSource.Run(fastImport, out _, input, out timedOut, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => input.Dispose();

    private void Write(string command) => input.Write(Encoding.ASCII.GetBytes(command));
}
