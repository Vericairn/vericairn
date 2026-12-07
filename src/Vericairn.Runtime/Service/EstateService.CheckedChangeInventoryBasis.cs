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
    // Old local snapshots are optional comparisons. Only held records go into the signed inventory.
    private List<(string Name, IReadOnlyList<RecordFile> Files)> CheckedChangeInventoryBases(RecordEnvelope migration)
    {
        var comparisons = new List<(string Name, IReadOnlyList<RecordFile> Files)>();
        const string prefix = "restore point ";
        const string commitPrefix = "estate commit ";
        const string cleanSuffix = " and this machine's local state";
        string[] lines = [.. EstateServiceValues.Strings(migration.Body, "changes").Where(change => change.StartsWith(prefix, StringComparison.Ordinal)).Take(2)];
        if (lines is not [string line]) return comparisons;
        string[] parts = line[prefix.Length..].Split([": ", ", inventory ", ", kept on the machine that applied the upgrade; readability by "], 4, StringSplitOptions.None);
        if (parts is not [string id, string source, string inventory, _] || !Ulid.IsValid(id) || !ContentHash.IsValid(inventory)) return comparisons;

        try
        {
            if (session.Profile == "repository-synced" && source.StartsWith(commitPrefix, StringComparison.Ordinal) && source.EndsWith(cleanSuffix, StringComparison.Ordinal))
            {
                string commit = source[commitPrefix.Length..^cleanSuffix.Length];
                if (Patterns.Commit.IsMatch(commit)
                    && Providers.Source("git")?.ReadTreeAtCommit(session.Root, commit, [EstateLayout.RecordsDirectory]) is { } files)
                    comparisons.Add(("clean commit", files.Where(file => file.Path.StartsWith("records/product/", StringComparison.Ordinal))
                        .Select(file => new RecordFile(file.Path, file.Bytes)).ToList()));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CanonicalJsonException or InvalidOperationException or ProviderRefusedException)
        {
            // A clone may be missing the commit or unable to read it.
        }

        try
        {
            if (ReadCheckedChangeRestoreExport(migration, id, inventory) is { } files)
                comparisons.Add(("live-store export", files));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CanonicalJsonException or InvalidOperationException)
        {
            // A different machine may hold the export, or its bytes may be unreadable.
        }

        return comparisons;
    }

    private string[] CheckedChangeBasisDifferences(EstateModel model, RecordEnvelope migration, IReadOnlyList<RecordEnvelope> heldHeads)
    {
        var differences = new List<string>();
        var bases = CheckedChangeInventoryBases(migration);
        if (bases.Count == 0) return ["The pre-upgrade commit and live-store export are unavailable for comparison."];

        foreach (var (name, files) in bases)
        {
            var products = new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
            foreach (RecordFile file in files.Where(file => file.Path.StartsWith("records/product/", StringComparison.Ordinal)))
            {
                var findings = new FindingList();
                RecordEnvelope? product = RecordParser.Parse(file.Bytes, file.Path, findings);
                if (product is not { Type: "product" } || product.ExpectedPath != file.Path || findings.HasErrors || !products.TryAdd(product.Id, product))
                {
                    differences.Add($"A product record in the {name} could not be compared at {file.Path}.");
                    continue;
                }

                if (model.ById.GetValueOrDefault(product.Id) is not { } held)
                    differences.Add($"Product revision {product.Id} from the {name} is missing from the held records.");
                else if (held.ComputedHash != product.ComputedHash)
                    differences.Add($"Product revision {product.Id} differs from the held record (basis {product.ComputedHash}, held {held.ComputedHash}). Source: {name}.");
            }

            var superseded = products.Values.Select(product => product.Supersedes).ToHashSet(StringComparer.Ordinal);
            var heldIds = heldHeads.Select(head => head.Id).ToHashSet(StringComparer.Ordinal);
            foreach (RecordEnvelope head in heldHeads)
            {
                if (!products.ContainsKey(head.Id))
                    differences.Add($"Held head {ProductName(head)} ({head.Id}) is absent from the {name}.");
                else if (superseded.Contains(head.Id))
                    differences.Add($"Held head {ProductName(head)} ({head.Id}) is not a head in the {name}.");
            }

            foreach (RecordEnvelope head in products.Values.Where(product => !superseded.Contains(product.Id) && !heldIds.Contains(product.Id)))
                differences.Add($"Head {ProductName(head)} ({head.Id}) in the {name} is outside the held candidate.");
        }

        return [.. differences];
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
