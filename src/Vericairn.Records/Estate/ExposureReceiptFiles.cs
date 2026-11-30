// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Estate;

internal static class ExposureReceiptFiles
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string DirectoryFor(string home, string estate) => Path.Combine(home, "estates", estate, "exposure-writes");

    internal static string? PathFor(string home, string estate, RecordEnvelope record)
    {
        if (!Ulid.IsValid(estate) || !Ulid.IsValid(record.Id) || !ContentHash.IsValid(record.ComputedHash)) return null;
        // The envelope hash covers content, not its signatures. The receipt also pins the signing devices.
        string signatures = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(record.Signatures, Json));
        return Path.Combine(DirectoryFor(home, estate), record.Id[..2], record.Id,
            record.ComputedHash["sha256:".Length..] + "-" + signatures["sha256:".Length..]);
    }

    internal static T? Read<T>(string home, string estate, RecordEnvelope record) where T : class
    {
        if (PathFor(home, estate, record) is not string path) return null;
        try
        {
            if (!File.Exists(path) || OwnerOnlyState.IsOwnRegularFile(path) == false
                || !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != OwnerOnlyState.FileMode) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
