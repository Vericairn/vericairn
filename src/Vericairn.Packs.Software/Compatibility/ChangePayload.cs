// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

/// <summary>Exact change review bytes, kept outside the synced estate and indexed by their digest.</summary>
internal static class ChangePayload
{
    internal static string PutOpening(string home, string estate, byte[] bytes) =>
        Put(home, estate, "change-opening-payloads", bytes);

    internal static byte[]? ReadOpening(string home, string estate, string hash,
        int maximumBytes = EffectReviewMaterialPins.MaximumCustodyBytes) =>
        Read(home, estate, "change-opening-payloads", hash, maximumBytes);

    internal static EffectReviewMaterial? ReadHistoricalEffect(string home, string estate, RecordEnvelope operation, int maximumBytes)
    {
        if (EstateModel.BodyString(operation, "action") != "change-open") return null;
        if (RunExposure.Text(RunExposure.Child(operation.Body, "target"), "contentHash") is not { } hash)
            return EffectReviewMaterial.Empty;
        return ContentHash.IsValid(hash) && ReadOpening(home, estate, hash, maximumBytes) is { } bytes
            ? new([], [new("Outward payload", hash, bytes)])
            : new([], [], "The exact opening payload is unavailable.");
    }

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

    private static byte[]? Read(string home, string estate, string kind, string hash, int maximumBytes)
    {
        using var store = new FileObjectStore(DirectoryAt(home, estate, kind));
        return store.Read(hash, maximumBytes);
    }

    private static string DirectoryAt(string home, string estate, string kind) =>
        Path.Combine(home, "estates", estate, kind);
}
