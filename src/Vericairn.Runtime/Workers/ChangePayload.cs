// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Objects;

namespace Vericairn.Runtime.Workers;

/// <summary>Exact change review bytes, kept outside the synced estate and indexed by their digest.</summary>
internal static class ChangePayload
{
    internal static string PutOpening(string home, string estate, byte[] bytes) =>
        Put(home, estate, "change-opening-payloads", bytes);

    internal static byte[]? ReadOpening(string home, string estate, string hash) =>
        Read(home, estate, "change-opening-payloads", hash);

    internal static string PutPush(string home, string estate, byte[] bytes) =>
        Put(home, estate, "change-push-payloads", bytes);

    internal static byte[]? ReadPush(string home, string estate, string hash) =>
        Read(home, estate, "change-push-payloads", hash);

    private static string Put(string home, string estate, string kind, byte[] bytes)
    {
        string hash = ContentHash.Sha256(bytes);
        string directory = OwnerOnlyState.CreateDirectory(DirectoryAt(home, estate, kind), home);
        string path = Path.Combine(directory, hash[ContentHash.Prefix.Length..]);
        string pending = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            OwnerOnlyState.WriteAllBytes(pending, bytes);
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
        return hash;
    }

    private static byte[]? Read(string home, string estate, string kind, string hash)
    {
        using var store = new FileObjectStore(DirectoryAt(home, estate, kind));
        return store.Read(hash);
    }

    private static string DirectoryAt(string home, string estate, string kind) =>
        Path.Combine(home, "estates", estate, kind);
}
