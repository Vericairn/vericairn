// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Objects;

namespace Vericairn.Packs.Software;

internal static class PushReviewCustody
{
    internal static string Put(string home, string estate, byte[] bytes)
    {
        string hash = ContentHash.Sha256(bytes);
        string directory = OwnerOnlyState.CreateDirectory(DirectoryAt(home, estate), home);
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

    internal static byte[]? Read(string home, string estate, string hash, int maximumBytes)
    {
        using var custody = new FileObjectStore(DirectoryAt(home, estate));
        return custody.Read(hash, maximumBytes);
    }

    private static string DirectoryAt(string home, string estate) =>
        Path.Combine(home, "estates", estate, "change-push-payloads");
}
