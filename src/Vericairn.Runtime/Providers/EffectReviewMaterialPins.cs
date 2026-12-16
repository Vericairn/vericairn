// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Providers;

internal static class EffectReviewMaterialPins
{
    internal const int MaximumCustodyBytes = EffectReviewPolicy.MaximumCustodyBytes;

    internal static bool Pin(JsonObject target, EffectReviewInventory material)
    {
        if (material.Files.Any(file => string.IsNullOrWhiteSpace(file.Name)
                || file.Name.Length > 500 || !ContentHash.IsValid(file.Hash) || file.Bytes < 0)
            || material.Records.Any(record => !ContentHash.IsValid(record.Hash)))
            return false;

        target[EffectReviewPolicy.MaterialHashField] = Hash(material);
        target[EffectReviewPolicy.MaterialBytesField] = material.Files.Sum(file => (long)file.Bytes).ToString(CultureInfo.InvariantCulture);
        return true;
    }

    internal static bool TryRead(JsonElement target, out string? hash, out long? bytes)
    {
        JsonElement pinnedHash = CutRendering.Property(target, EffectReviewPolicy.MaterialHashField);
        JsonElement pinnedBytes = CutRendering.Property(target, EffectReviewPolicy.MaterialBytesField);
        hash = null;
        bytes = null;
        // Renderings originating before the common inventory keep their pack's original custody validation.
        if (pinnedHash.ValueKind == JsonValueKind.Undefined && pinnedBytes.ValueKind == JsonValueKind.Undefined)
            return true;
        if (pinnedHash.ValueKind != JsonValueKind.String || !ContentHash.IsValid(pinnedHash.GetString())
            || pinnedBytes.ValueKind != JsonValueKind.String
            || !long.TryParse(pinnedBytes.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long count))
            return false;
        hash = pinnedHash.GetString();
        bytes = count;
        return true;
    }

    internal static bool Matches(string hash, EffectReviewMaterial material) =>
        hash == Hash(new(material.Records, material.Files.Select(file => new EffectReviewFilePin(file.Name, file.Hash, file.Bytes.Length)).ToArray()));

    private static string Hash(EffectReviewInventory material) => ContentHash.Sha256(CanonicalJson.SerializeUtf8(
        JsonSerializer.SerializeToElement(new
        {
            records = material.Records.OrderBy(record => record.Type, StringComparer.Ordinal)
                .ThenBy(record => record.Id, StringComparer.Ordinal).ThenBy(record => record.Hash, StringComparer.Ordinal),
            files = material.Files.OrderBy(file => file.Name, StringComparer.Ordinal)
                .ThenBy(file => file.Hash, StringComparer.Ordinal).ThenBy(file => file.Bytes),
        })));
}
