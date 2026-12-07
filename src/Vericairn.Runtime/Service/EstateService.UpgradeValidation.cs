// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static AuthoredRecord[] PreviewCheckedChangePinMove(EstateModel model, UpgradePlan plan, UpgradeRequest request, AuthoredRecord? dependency)
    {
        string[] changes = [.. CheckedChangeUpgrade.MigrationProductPins(model, plan.FromPin, plan.ToPin)];
        AuthoredRecord migration = RecordAuthor.Create(new RecordDraft("migration", request.By ?? model.RootOperator!,
            JsonSerializer.SerializeToElement(EstateUpgrade.MigrationBody(plan, changes)),
            Subject: VericairnReleaseObservation.Is(plan.Release) ? plan.Release.Reference : null,
            Format: Math.Min(plan.ToFormat, RecordFormats.Current)));
        return dependency is null ? [migration] : [dependency, migration];
    }

    private Problem? CheckFutureUpgradePin(EstateModel model, UpgradePlan plan, IReadOnlyList<AuthoredRecord> records, bool preview = false)
    {
        List<RecordFile> files = [.. session.ReadFiles(), .. records.Select(record => new RecordFile(record.RelativePath, record.Bytes))];
        byte[] manifest = EstateUpgrade.ManifestAfter(model.Manifest!, plan);
        // A preview cannot ask for keys or sign records. Judge its exact proposed records as if signing had succeeded.
        // Apply judges the actual signed batch, or the already recorded migration when finishing a stopped upgrade.
        EstateModel projected = session.LoadFiles(files, manifest,
            preview ? records.FirstOrDefault(record => record.Envelope.Type == "migration")?.Envelope.Reference : null,
            preview ? records.FirstOrDefault(record => record.Envelope.Type == "observation")?.Envelope.Reference : null);
        if (CheckedChangeUpgrade.OriginalInventoryMigration(model) is { } original
            && CheckedChangeUpgrade.OriginalInventoryMigration(projected)?.Reference != original.Reference
            && !projected.Findings.HasErrors)
            projected.Findings.Error(CheckedChangeUpgrade.RefusalCode, original.ExpectedPath,
                "The target pin cannot read the migration that enabled checked-change lists.");
        return projected.Findings.HasErrors
            ? new Problem("invalid", "Moving the pin would leave the estate invalid. Nothing changed.", ToFindings(projected.Findings, "not upgraded").Findings)
            : null;
    }
}
