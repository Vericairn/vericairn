// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

public sealed partial class CheckedChangeUpgradeTests
{
    [Fact]
    public void UpgradeKeeps095OperationsOnAPreviouslyWithdrawnForkValid()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        RecordEnvelope previous = Declare(f, out RecordEnvelope repository);
        RecordEnvelope withdrawn = LegacyProductEdit(f, previous, signer, "Work on the branch later withdrawn.");
        RecordEnvelope[] operations = LegacyChangeOperationFixture.RecordOpening(f.Estate, withdrawn, repository, signer);
        RecordEnvelope kept = LegacyProductEdit(f, previous, signer, "Keep this product branch.");
        f.Publish("0.9.7");

        using EstateService service = EstateService.Open(f.Estate.Root);
        WriteOutcome reconciled = ReconcileStray(service, f, previous, kept, withdrawn);
        Assert.True(reconciled.Ok, WriteRefusal(reconciled));
        EstateModel before = service.Session.Load();
        Assert.False(before.Findings.HasErrors, string.Join('\n', before.Findings));
        Assert.True(before.Counts(withdrawn));
        Assert.False(before.IsCurrent(withdrawn));

        Assert.Null(service.Upgrade(new("0.9.7", null, true)).Problem);
        Assert.Equal("0.9.5", service.Session.Load().Manifest!.Version);
        (UpgradeResponse? applied, Problem? refusal) = service.Upgrade(new("0.9.7", f.Estate.OperatorId, false));
        Assert.True(refusal is null, refusal?.Message);
        Assert.True(applied!.Applied);

        EstateModel after = service.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        Assert.True(after.Counts(withdrawn));
        Assert.False(after.IsCurrent(withdrawn));
        Assert.Equal(kept.Id, Assert.Single(CheckedChangeUpgrade.PendingConversions(after)).Id);
        Assert.Equal(operations[^1].Id, Assert.Single(after.Current("operation")).Id);
        Assert.All(operations, record =>
        {
            Assert.Equal(new RecordReference("product", withdrawn.Id, null), after.ById[record.Id].Subject);
            Assert.True(SignatureChecks.IsAuthentic(after, record));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpgradeCheckAndApplyRefuseAnInterruptedMoveThatWouldInvalidateTheEstate(bool check)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        RecordEnvelope pinned = Declare(f, out _);
        f.Publish("0.9.7");
        EstateModel initial = f.Estate.Load();
        UpgradePlan plan = EstateUpgrade.Plan(initial, "0.9.7");
        string[] pins = [.. CheckedChangeUpgrade.MigrationProductPins(initial, plan.FromPin, plan.ToPin)];
        RecordEnvelope pending = f.Estate.Add("migration", f.Estate.OperatorId, EstateUpgrade.MigrationBody(plan, pins).ToJsonString(), signer: signer);
        RecordEnvelope edit = LegacyProductEdit(f, pinned, signer, "An edit arrived while the estate still held the old pin.");

        using EstateService service = EstateService.Open(f.Estate.Root);
        EstateModel before = service.Session.Load();
        Assert.False(before.Findings.HasErrors, string.Join('\n', before.Findings));
        Assert.Contains(before.Findings, finding => finding.Code == "upgrade.incomplete" && finding.Location == pending.ExpectedPath);

        (UpgradeResponse? response, Problem? refusal) = service.Upgrade(new("0.9.7", check ? null : f.Estate.OperatorId, check));
        Assert.Null(response);
        Assert.NotNull(refusal);
        Assert.Equal("invalid", refusal.Code);
        Assert.Contains(refusal.Findings, finding => finding.Code == CheckedChangeUpgrade.RefusalCode && finding.Location == edit.ExpectedPath);

        EstateModel after = service.Session.Load();
        Assert.Equal("0.9.5", after.Manifest!.Version);
        Assert.Equal(pending.Id, Assert.Single(after.OfType("migration")).Id);
        Assert.Empty(after.OfType("operator-request"));
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
    }

    private static RecordEnvelope LegacyProductEdit(EstateLineFixture fixture, RecordEnvelope previous, StoreSigner signer, string summary)
    {
        JsonObject body = JsonNode.Parse(previous.Body.GetRawText())!.AsObject();
        body["summary"] = summary;
        return fixture.Estate.Add("product", fixture.Estate.OperatorId, body.ToJsonString(), supersedes: previous.Id, signer: signer);
    }
}
