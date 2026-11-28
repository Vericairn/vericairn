// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>Local observations retained by the runtime serving a run's bound MCP requests.</summary>
internal static class ObservedMcpWrites
{
    internal const int MaximumReferences = 1000;
    private const string Writes = "mcp-writes.jsonl";
    private const string Reads = "mcp-outside-read";
    private const string Held = "mcp-private-read";

    internal sealed record Observation(long Count, IReadOnlyList<RecordReference> Records, bool Complete = true);

    internal static void Append(RunDirectory directory, RecordReference record)
    {
        if (!Ulid.IsValid(record.Id) || !ContentHash.IsValid(record.Hash)) throw new IOException("The bound write has no exact identity.");
        RunMcpBinding.KeepWrite(directory, new RecordWritten(string.Empty, record.Id, record.Hash!));
        using var file = Open(directory, Writes, FileMode.Append);
        file.Write(JsonSerializer.SerializeToUtf8Bytes(record, ProtocolJson.Options));
        file.WriteByte((byte)'\n');
        file.Flush(flushToDisk: true);
    }

    internal static Observation Read(RunDirectory directory)
    {
        string path = Path.Combine(directory.Path, Writes);
        var file = new FileInfo(path);
        if (file.LinkTarget is not null) throw new IOException("The run's MCP write log is a link.");
        try
        {
            if (file.Length > 64L * 1024 * 1024) throw new IOException("The run's MCP write log exceeds its size limit.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            if (Directory.Exists(path)) throw new IOException("The run's MCP write log is a directory.", exception);
            return new(0, []);
        }

        return ReadVerifiedLines(directory, File.ReadLines(path));
    }

    internal static Observation ReadVerifiedLines(RunDirectory directory, IEnumerable<string> lines)
    {
        long count = 0;
        bool complete = true;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<RecordReference>();
        try
        {
            foreach (string line in lines)
            {
                RecordReference? reference;
                try { reference = JsonSerializer.Deserialize<RecordReference>(line, ProtocolJson.Options); }
                catch (JsonException) { reference = null; }
                if (reference is null || !Ulid.IsValid(reference.Id) || !ContentHash.IsValid(reference.Hash)
                    || RecordTypeRegistry.Find(reference.Type) is null || !RunMcpBinding.OwnWrite(directory, reference.Id, reference.Hash))
                {
                    complete = false;
                    continue;
                }
                if (!ids.Add(reference.Id)) continue;
                count++;
                if (records.Count < MaximumReferences) records.Add(reference);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A read can fail after yielding valid, authenticated entries.
            complete = false;
        }
        return new(count, records, complete);
    }

    // A stand-alone and a daemon-hosted MCP server can observe the same run. The check and marker write
    // must be serialized across both processes so simultaneous private and outside reads cannot pass together.
    internal static FileStream OpenReadAccounting(RunDirectory directory) =>
        Open(directory, "mcp-read-accounting", FileMode.OpenOrCreate, FileShare.None);

    internal static void MarkRead(RunDirectory directory)
    {
        using var file = Open(directory, Reads, FileMode.OpenOrCreate);
        file.Flush(flushToDisk: true);
    }

    internal static bool HasRead(RunDirectory directory) => File.Exists(Path.Combine(directory.Path, Reads));

    internal static bool HasHeld(RunDirectory directory) => File.Exists(Path.Combine(directory.Path, Held));

    internal static void MarkHeld(RunDirectory directory)
    {
        using var file = Open(directory, Held, FileMode.OpenOrCreate);
        file.Flush(flushToDisk: true);
    }

    private static FileStream Open(RunDirectory directory, string name, FileMode mode, FileShare share = FileShare.Read)
    {
        string path = Path.Combine(directory.Path, name);
        if (!directory.Exists || new DirectoryInfo(directory.Path).LinkTarget is not null || new FileInfo(path).LinkTarget is not null)
            throw new IOException("The bound run's observation directory or file is unavailable.");
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = share };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
}
