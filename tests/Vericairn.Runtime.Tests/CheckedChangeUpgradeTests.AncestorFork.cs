// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class CheckedChangeUpgradeTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void TheRootOperatorRepairsAStrayForkingThePinnedHeadsPredecessor(bool waitingForRecovery, bool engineeringMigration)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        var signer = f.Estate.AdmitFileSigner();
        var builderSigner = engineeringMigration ? CheckedChangeUpgradeAuthorityTests.AuthorizeEngineer(f, signer)
            : f.Estate.AdmitFileSigner(f.Estate.BuilderId, signer);
        RecordEnvelope predecessor = Declare(f, out _);
        JsonObject edited = JsonNode.Parse(predecessor.Body.GetRawText())!.AsObject();
        edited["changes"]!["requiredChecks"] = new JsonArray("check", "security");
        RecordEnvelope legacy = f.Releases.ReviseProduct(edited);
        f.Publish("0.9.7");

        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        RecordEnvelope migration;
        if (waitingForRecovery)
        {
            (migration, _) = MovePinAs095(f, engineeringMigration ? builderSigner : signer, commit: null, clean: false,
                by: engineeringMigration ? f.Estate.BuilderId : null);
        }
        else
        {
            using EstateService upgrade = EstateService.Open(f.Estate.Root);
            Assert.Null(upgrade.Upgrade(apply).Problem);
            migration = Assert.Single(upgrade.Session.Load().OfType("migration"));
        }

        AuthoredRecord stray = StrayRevision(f, predecessor, builderSigner, migration.AtTime.AddSeconds(1));
        RecordAuthor.Write(f.Estate.Root, stray);
        using EstateService service = EstateService.Open(f.Estate.Root);
        EstateModel divergent = service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(divergent, stray.Envelope));
        Assert.Contains(divergent.Findings, finding => finding.Code == "reconcile.successors" && finding.Location == predecessor.ExpectedPath);

        if (waitingForRecovery)
        {
            CheckedChangeRecoveryPlan preview = RecoveryPreview(service, apply).CheckedChangeRecovery!;
            Assert.Contains(preview.Products, product => product.Revision == legacy.Id && product.Disposition == "keep");
            Assert.Contains(preview.Products, product => product.Revision == stray.Envelope.Id && product.Disposition == "after-pin");
            Assert.Contains("inventory", ReconcileStray(service, f, predecessor, legacy, stray.Envelope).Problem!.Message,
                StringComparison.OrdinalIgnoreCase);
            Assert.Null(service.Upgrade(apply with { ConfirmCheckedChangeInventory = preview.Confirmation }).Problem);
        }

        RecordEnvelope request = Assert.Single(service.Session.Load().Current("operator-request"));
        Assert.Contains(legacy.ComputedHash, request.Body.GetRawText(), StringComparison.Ordinal);
        WriteOutcome signed = service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(Converted(legacy)),
            Supersedes: legacy.Id));
        Assert.True(signed.Ok, WriteRefusal(signed));

        // The reconciliation's kept revision is the direct child on the pin's line. Its current head stays the conversion.
        WriteOutcome reconciled = ReconcileStray(service, f, predecessor, legacy, stray.Envelope);
        Assert.True(reconciled.Ok, WriteRefusal(reconciled));
        EstateModel repaired = service.Session.Load();
        Assert.False(repaired.Findings.HasErrors, string.Join('\n', repaired.Findings));
        Assert.True(SignatureChecks.IsAuthentic(repaired, repaired.ById[reconciled.Written!.Id]));
        RecordEnvelope kept = Assert.Single(repaired.Current("product"));
        Assert.Equal(signed.Written!.Id, kept.Id);
        Assert.Equal(["check", "security"], kept.Body.GetProperty("changes").GetProperty("repositories")[0]
            .GetProperty("requiredChecks").EnumerateArray().Select(check => check.GetString()));
        Assert.False(repaired.IsCurrent(stray.Envelope));
    }
}
