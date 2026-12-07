// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>
/// An upgrade writes its migration record before it replaces the manifest. Between the two, the newest migration record
/// starts from the manifest's pin and names another; only the upgrade to that release finishes it.
/// </summary>
public static class UpgradeProgress
{
    /// <summary>The newest migration record when it starts from the manifest's current pin and moves to another, else null.</summary>
    public static RecordEnvelope? Pending(EstateManifest manifest, IEnumerable<RecordEnvelope> records)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(records);
        RecordEnvelope? newest = records.Where(r => r.Type == "migration")
            .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
        if (newest is null) return null;
        string current = manifest.Describe();
        string exact = manifest.Mode == "source" ? $"source {manifest.Repository}@{manifest.Commit}" + EstateManifest.FollowingSuffix(manifest.Line, manifest.Channel) : current;
        string? from = EstateModel.BodyString(newest, "fromPin");
        return (from == current || from == exact) && EstateModel.BodyString(newest, "toPin") is { } to && to != current && to != exact
            ? newest
            : null;
    }

    internal static RecordEnvelope? Pending(EstateModel model)
    {
        if (model.Manifest is not { } manifest) return null;
        if (!CheckedChangeUpgrade.ReadsList(manifest.Describe()) && CheckedChangeUpgrade.OriginalInventoryMigration(model) is { } original)
            return original;
        return Pending(manifest, model.Records.Where(record => record.Type != "migration" || !CheckedChangeUpgrade.IsInventoryMigrationDraft(record.Body)));
    }

    /// <summary>Whether a record ahead of the manifest's format is the pending migration that moves the estate to exactly that format.</summary>
    public static bool MovesToItsOwnFormat(EstateManifest manifest, RecordEnvelope pending) =>
        pending.Format > manifest.RecordFormat
        && Number(pending, "fromFormat") == manifest.RecordFormat
        && Number(pending, "toFormat") == pending.Format;

    private static long? Number(RecordEnvelope record, string field) =>
        record.Body.TryGetProperty(field, out System.Text.Json.JsonElement value) && value.TryGetInt64(out long number) ? number : null;
}
