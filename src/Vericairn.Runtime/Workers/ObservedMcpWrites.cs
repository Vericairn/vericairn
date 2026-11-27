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

    internal sealed record Observation(long Count, IReadOnlyList<RecordReference> Records);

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
        if (!File.Exists(path)) return new(0, []);
        if (new FileInfo(path) is { } file && (file.LinkTarget is not null || file.Length > 64L * 1024 * 1024)) throw new IOException("The run's MCP write log is not a regular file.");
        long count = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<RecordReference>();
        foreach (string line in File.ReadLines(path))
        {
            RecordReference? reference;
            try { reference = JsonSerializer.Deserialize<RecordReference>(line, ProtocolJson.Options); }
            catch (JsonException) { continue; }
            if (reference is null || !Ulid.IsValid(reference.Id) || !ContentHash.IsValid(reference.Hash)
                || RecordTypeRegistry.Find(reference.Type) is null || !RunMcpBinding.OwnWrite(directory, reference.Id, reference.Hash)
                || !ids.Add(reference.Id)) continue;
            count++;
            if (records.Count < MaximumReferences) records.Add(reference);
        }
        return new(count, records);
    }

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

    private static FileStream Open(RunDirectory directory, string name, FileMode mode)
    {
        string path = Path.Combine(directory.Path, name);
        if (!directory.Exists || new DirectoryInfo(directory.Path).LinkTarget is not null || new FileInfo(path).LinkTarget is not null)
            throw new IOException("The bound run's observation directory or file is unavailable.");
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
}
