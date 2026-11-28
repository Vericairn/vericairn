// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Workers;

/// <summary>Local write evidence outlives the daemon's stream and repository cache rebuilds.</summary>
internal static class ExposureWriteReceipts
{
    internal sealed record Receipt(long Stamp, IReadOnlyList<RecordReference> Settlements, IReadOnlyList<ExposureOrigins.Evidence> Evidence,
        RecordReference? SupervisedExit = null);

    internal sealed class WriteFailure(string id, Exception? cause = null) : IOException(
        $"The exposure write receipt for record {id} could not be prepared. Restore writable, undamaged exposure-writes state in the runtime home before retrying.",
        cause);

    // A clock rollback or equal wall times must not mark a preexisting cut as concurrent with a later local run.
    internal static long? NextStamp(string home, string estate, long utcTicks)
    {
        if (!Ulid.IsValid(estate)) return null;
        string directory = DirectoryFor(home, estate);
        try
        {
            OwnerOnlyState.CreateDirectory(directory, home);
            string path = Path.Combine(directory, "clock");
            using WorkingTreeLock gate = WorkingTreeLock.For(home, "local-only", path, home);
            using WorkingTreeLock.Hold hold = gate.Enter();

            long stamp = utcTicks;
            if (File.Exists(path))
            {
                if (OwnerOnlyState.IsOwnRegularFile(path) == false || !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != OwnerOnlyState.FileMode)
                    return null;
                byte[] previous = File.ReadAllBytes(path);
                if (previous.Length != sizeof(long) || BinaryPrimitives.ReadInt64LittleEndian(previous) is <= 0 or long.MaxValue)
                    return null;
                stamp = Math.Max(stamp, BinaryPrimitives.ReadInt64LittleEndian(previous) + 1);
            }

            Span<byte> bytes = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, stamp);
            Publish(path, bytes, overwrite: true);
            return stamp;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static Receipt? Read(string home, string estate, RecordEnvelope record)
    {
        if (PathFor(home, estate, record) is not string path) return null;
        try
        {
            if (!File.Exists(path) || OwnerOnlyState.IsOwnRegularFile(path) == false
                || !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != OwnerOnlyState.FileMode) return null;
            return JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path), ProtocolJson.Options) is
                { Stamp: > 0, Settlements: not null, Evidence: not null } receipt ? receipt : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Returns the newly published path so a refused record write can discard its observation.
    internal static string? Remember(string home, string estate, RecordEnvelope record, Receipt receipt)
    {
        string path = PathFor(home, estate, record) ?? throw new WriteFailure(record.Id);
        if (File.Exists(path)) return Reuse();
        OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, home);
        try
        {
            Publish(path, JsonSerializer.SerializeToUtf8Bytes(receipt, ProtocolJson.Options), overwrite: false);
            return path;
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another writer already observed these exact signed bytes. Keep the first observation.
            return Reuse();
        }

        string? Reuse() => Read(home, estate, record) is not null ? null : throw new WriteFailure(record.Id);
    }

    private static void Publish(string path, ReadOnlySpan<byte> bytes, bool overwrite)
    {
        string pending = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            OwnerOnlyState.WriteAllBytes(pending, bytes);
            File.Move(pending, path, overwrite);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    private static string DirectoryFor(string home, string estate) => Path.Combine(home, "estates", estate, "exposure-writes");

    private static string? PathFor(string home, string estate, RecordEnvelope record)
    {
        if (!Ulid.IsValid(estate) || !Ulid.IsValid(record.Id) || !ContentHash.IsValid(record.ComputedHash)) return null;
        // The envelope hash covers content, not the signature array. A receipt belongs to the signers too.
        string signatures = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(record.Signatures, ProtocolJson.Options));
        return Path.Combine(DirectoryFor(home, estate), record.Id[..2], record.Id,
            record.ComputedHash["sha256:".Length..] + "-" + signatures["sha256:".Length..]);
    }
}
