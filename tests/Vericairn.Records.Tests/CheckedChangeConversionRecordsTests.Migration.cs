// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed partial class CheckedChangeConversionRecordsTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ABackdatedBuilderMigrationCannotReplaceTheRootPinMove(bool originalHasInventory, bool recovered)
    {
        using var f = new ConversionEstate(inventory: originalHasInventory);
        RecordEnvelope accepted = recovered ? f.Recover() : f.Migration;
        RecordEnvelope predecessor = f.Estate.Load().ById[f.Previous.Supersedes!];
        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-7));
        var (by, signer) = f.OtherAuthor("local-engineering");
        JsonObject copy = Copy(f.Migration.Body);
        copy["changes"] = new JsonArray("Checked-change product inventory",
            $"Product before checked-change conversion: product:{predecessor.Id}:{predecessor.ComputedHash}");
        RecordEnvelope competitor = f.Estate.Add("migration", by, copy.ToJsonString(), signer: signer);

        EstateModel model = f.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(model, competitor));
        AssertOnlyError(model, competitor, CheckedChangeUpgrade.RefusalCode);
        Assert.False(model.Counts(competitor));
        Assert.True(model.Counts(f.Migration));
        Assert.Equal(f.Migration.Reference, CheckedChangeUpgrade.OriginalInventoryMigration(model)?.Reference);
        Assert.Equal(accepted.Reference, CheckedChangeUpgrade.InventoryMigration(model)?.Reference);
        Assert.Equal(originalHasInventory || recovered ? null : f.Migration.Reference,
            CheckedChangeUpgrade.MissingInventoryMigration(model)?.Reference);
        Assert.False(CheckedChangeUpgrade.IsPinnedLegacyHead(model, predecessor));
        if (originalHasInventory || recovered)
            Assert.Equal(f.Previous.Reference, Assert.Single(CheckedChangeUpgrade.PendingConversions(model)).Reference);
    }

    [Fact]
    public void OnlyTheRootOperatorsExactRecoveryCanAuthorizeAnOldEngineeringPinMove()
    {
        using var f = new ConversionEstate(inventory: false, legacyEngineeringMigration: true);
        EstateModel held = f.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(held, f.Migration));
        AssertOnlyError(held, f.Migration, CheckedChangeUpgrade.RefusalCode);
        Assert.False(held.Counts(f.Migration));
        Assert.Null(CheckedChangeUpgrade.OriginalInventoryMigration(held));
        Assert.Null(CheckedChangeUpgrade.InventoryMigration(held));
        Assert.Equal(f.Migration.Reference, CheckedChangeUpgrade.InventoryRecoveryCandidate(held)?.Reference);

        RecordEnvelope recovery = f.Recover();
        EstateModel repaired = f.Estate.Load();
        AssertValid(repaired);
        Assert.True(repaired.Counts(f.Migration));
        Assert.Equal(f.Migration.Reference, CheckedChangeUpgrade.OriginalInventoryMigration(repaired)?.Reference);
        Assert.Equal(recovery.Reference, CheckedChangeUpgrade.InventoryMigration(repaired)?.Reference);
        Assert.Equal(f.Previous.Reference, Assert.Single(CheckedChangeUpgrade.PendingConversions(repaired)).Reference);
    }
}
