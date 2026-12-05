// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Workers;

/// <summary>Local provenance for the exact bytes produced by the release-note renderer.</summary>
internal static class ReleaseNoteExposure
{
    internal sealed record Source(string Path, string Hash, IReadOnlyList<RecordReference>? Records);

    internal static bool IsNotesPath(string path) => path.Split('/') is ["docs", "releases", { Length: > 0 }, "release-notes.md"];

    internal static Source? ReadCommitted(string home, string estate, ISourceAdapter? git, string clone, string commit, string path)
    {
        if (!IsNotesPath(path)) return null;
        byte[]? content;
        try { content = git?.FileAtCommit(clone, commit, path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            return null;
        }
        if (content is null) return null;
        string hash = ContentHash.Sha256(content);
        return new(path, hash, Read(home, estate, hash));
    }

    internal static void Remember(string home, string estate, ReadOnlySpan<byte> content, IEnumerable<RecordReference> records)
    {
        string path = ReceiptPath(home, estate, ContentHash.Sha256(content));
        OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, home);
        using WorkingTreeLock gate = WorkingTreeLock.For(home, "local-only", path, home);
        using WorkingTreeLock.Hold hold = gate.Enter();
        RecordReference[] pins = [.. records.Concat(ReadFile(path) ?? []).Distinct().OrderBy(record => record.Id, StringComparer.Ordinal)];
        string pending = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            OwnerOnlyState.WriteAllBytes(pending, JsonSerializer.SerializeToUtf8Bytes(pins, ProtocolJson.Options));
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    internal static IReadOnlyList<RecordReference>? Read(string home, string estate, string hash) =>
        Ulid.IsValid(estate) && ContentHash.IsValid(hash) ? ReadFile(ReceiptPath(home, estate, hash)) : null;

    private static RecordReference[]? ReadFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 4 * 1024 * 1024 || file.Directory?.LinkTarget is not null
                || OwnerOnlyState.IsOwnRegularFile(path) == false || !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != OwnerOnlyState.FileMode)
                return null;
            RecordReference[]? pins = JsonSerializer.Deserialize<RecordReference[]>(File.ReadAllBytes(path), ProtocolJson.Options);
            return pins is { Length: > 0 } && pins.All(pin => pin is not null && !string.IsNullOrEmpty(pin.Type)
                && Ulid.IsValid(pin.Id) && ContentHash.IsValid(pin.Hash)) ? pins : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static string ReceiptPath(string home, string estate, string hash) =>
        Path.Combine(home, "estates", estate, "release-note-sources", hash["sha256:".Length..]);
}
