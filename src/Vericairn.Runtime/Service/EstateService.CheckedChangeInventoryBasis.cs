// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // The migration already signs the restore inventory and, for a clean clone, the exact tree from before the pin moved.
    // Read that basis without restoring the estate or accepting any of the current record files in its place.
    private IReadOnlyList<RecordFile>? CheckedChangeInventoryBasis(RecordEnvelope migration)
    {
        const string prefix = "restore point ";
        const string commitPrefix = "estate commit ";
        const string cleanSuffix = " and this machine's local state";
        string[] lines = [.. EstateServiceValues.Strings(migration.Body, "changes").Where(change => change.StartsWith(prefix, StringComparison.Ordinal)).Take(2)];
        if (lines is not [string line]) return null;
        string[] parts = line[prefix.Length..].Split([": ", ", inventory ", ", kept on the machine that applied the upgrade; readability by "], 4, StringSplitOptions.None);
        if (parts is not [string id, string source, string inventory, _] || !Ulid.IsValid(id) || !ContentHash.IsValid(inventory)) return null;

        try
        {
            if (session.Profile == "repository-synced" && source.StartsWith(commitPrefix, StringComparison.Ordinal) && source.EndsWith(cleanSuffix, StringComparison.Ordinal))
            {
                string commit = source[commitPrefix.Length..^cleanSuffix.Length];
                if (Patterns.Commit.IsMatch(commit)
                    && Providers.Source("git")?.ReadTreeAtCommit(session.Root, commit, [EstateLayout.RecordsDirectory]) is { } files)
                    return files.Where(file => file.Path.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal) && file.Path.EndsWith(".json", StringComparison.Ordinal))
                        .Select(file => new RecordFile(file.Path, file.Bytes)).ToList();
            }

            return ReadCheckedChangeRestoreExport(migration, id, inventory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CanonicalJsonException or InvalidOperationException or ProviderRefusedException)
        {
            return null;
        }
    }

    private IReadOnlyList<RecordFile>? ReadCheckedChangeRestoreExport(RecordEnvelope migration, string id, string inventory)
    {
        string cloneState = Path.GetDirectoryName(session.Live.Path)!;
        string point = $"{UpgradeReturns.RestorePointsDirectory}/{id}";
        using FileStream? description = EstateFiles.TryOpen(cloneState, point + "/restore-point.json", exactCase: true, singleLink: true);
        if (description is null || description.Length > EstateLayout.MaxFileBytes) return null;

        using JsonDocument document = CanonicalJson.Parse(EstateFiles.ReadAllBytes(description));
        JsonElement root = document.RootElement;
        if (Text(root, "format") != UpgradeReturns.RestorePointFormat || Text(root, "id") != id
            || Text(root, "estate") != session.Manifest.Estate || Text(root, "stateHash") != inventory
            || Text(root, "fromPin") != EstateModel.BodyString(migration, "fromPin")
            || Text(root, "toPin") != EstateModel.BodyString(migration, "toPin")
            || !root.TryGetProperty("state", out JsonElement state) || state.ValueKind != JsonValueKind.Array
            || ContentHash.Sha256(CanonicalJson.SerializeUtf8(state)) != inventory)
            return null;

        string name = Path.GetFileName(session.Live.Path);
        JsonElement[] entries = [.. state.EnumerateArray().Where(entry => Text(entry, "name") == name).Take(2)];
        if (entries is not [JsonElement entry] || !entry.TryGetProperty("bytes", out JsonElement size) || size.ValueKind != JsonValueKind.Number
            || !size.TryGetInt64(out long length) || length < 0 || Text(entry, "sha256") is not string digest
            || !ContentHash.IsValid(ContentHash.Prefix + digest))
            return null;

        using FileStream? export = EstateFiles.TryOpen(cloneState, $"{point}/state/{name}", exactCase: true, singleLink: true);
        return export is null ? null : LiveStore.ReadVerifiedExport(export, length, ContentHash.Prefix + digest);

        static string? Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
