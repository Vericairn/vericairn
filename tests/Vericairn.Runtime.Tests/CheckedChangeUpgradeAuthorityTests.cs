// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class CheckedChangeUpgradeAuthorityTests
{
    [Fact]
    public void ThePinMoveThatEnablesListsRequiresTheRootOperator()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner engineer = AuthorizeEngineer(f);
        f.Publish("0.9.6");

        using EstateService service = EstateService.Open(f.Estate.Root);
        var apply = new UpgradeRequest("0.9.6", f.Estate.BuilderId, false);
        Assert.Equal(CheckedChangeUpgrade.RefusalCode, service.Upgrade(apply with { Check = true }).Problem?.Code);
        Assert.Equal(CheckedChangeUpgrade.RefusalCode, service.Upgrade(apply).Problem?.Code);
        EstateModel held = service.Session.Load();
        Assert.Equal("0.9.5", held.Manifest!.Version);
        Assert.Empty(held.OfType("migration"));

        Assert.Null(service.Upgrade(apply with { By = null, Check = true }).Problem);
        var (response, problem) = service.Upgrade(apply with { By = f.Estate.OperatorId });
        Assert.Null(problem);
        Assert.True(response!.Applied);
        EstateModel upgraded = service.Session.Load();
        RecordEnvelope migration = Assert.Single(upgraded.OfType("migration"));
        Assert.Equal(f.Estate.OperatorId, migration.By);
        Assert.True(SignatureChecks.IsAuthentic(upgraded, migration));

        AuthoredRecord copy = RecordAuthor.Create(new RecordDraft("migration", f.Estate.BuilderId, migration.Body,
            migration.Subject, At: migration.AtTime.AddSeconds(-1), Format: migration.Format), [engineer]);
        RecordAuthor.Write(f.Estate.Root, copy);
        EstateModel competing = service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(competing, copy.Envelope));
        Finding error = Assert.Single(competing.Findings, finding => finding.Severity == Severity.Error);
        Assert.Equal(CheckedChangeUpgrade.RefusalCode, error.Code);
        Assert.Equal(copy.RelativePath, error.Location);
        Assert.False(competing.Counts(copy.Envelope));
        Assert.Equal(migration.Reference, CheckedChangeUpgrade.OriginalInventoryMigration(competing)?.Reference);
    }

    [Fact]
    public void TheRootOperatorCanWitnessAnExisting095EngineeringPinMove()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner engineer = AuthorizeEngineer(f);
        f.Publish("0.9.6");
        EstateModel originalEstate = f.Estate.Load();
        UpgradePlan prior = EstateUpgrade.Plan(originalEstate, "0.9.6");
        RecordEnvelope original = f.Estate.Add("migration", f.Estate.BuilderId,
            EstateUpgrade.MigrationBody(prior, []).ToJsonString(), signer: engineer);
        File.WriteAllBytes(f.ManifestPath, EstateUpgrade.ManifestAfter(originalEstate.Manifest!, prior));

        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        var apply = new UpgradeRequest("0.9.6", f.Estate.OperatorId, false);
        Assert.Null(CheckedChangeUpgrade.OriginalInventoryMigration(service.Session.Load()));
        var (preview, refusal) = service.Upgrade(apply with { Check = true });
        Assert.Null(refusal);
        string confirmation = preview!.CheckedChangeRecovery!.Confirmation;
        Assert.NotNull(service.Upgrade(apply with { ConfirmCheckedChangeInventory = original.ComputedHash }).Problem);
        Assert.Single(service.Session.Load().Records, record => record.Type == "migration");
        Assert.Null(service.Upgrade(apply with { ConfirmCheckedChangeInventory = confirmation }).Problem);

        EstateModel recovered = service.Session.Load();
        Assert.False(recovered.Findings.HasErrors, string.Join('\n', recovered.Findings));
        Assert.Equal(original.Reference, CheckedChangeUpgrade.OriginalInventoryMigration(recovered)?.Reference);
        RecordEnvelope witness = Assert.Single(recovered.OfType("migration"), migration => migration.Id != original.Id);
        Assert.Equal(f.Estate.OperatorId, witness.By);
        Assert.Equal(witness.Reference, CheckedChangeUpgrade.InventoryMigration(recovered)?.Reference);
    }

    internal static StoreSigner AuthorizeEngineer(EstateLineFixture f, StoreSigner? operatorSigner = null)
    {
        operatorSigner ??= f.Estate.AdmitFileSigner();
        StoreSigner engineer = f.Estate.AdmitFileSigner(f.Estate.BuilderId, operatorSigner);
        RecordEnvelope decision = f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Local engineering","statement":"Grant local engineering.","summary":"Test grant.","synthesis":"A bounded grant.","effects":["Engineer locally."],"affects":[],"decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """);
        f.Estate.Add("authority", f.Estate.OperatorId, $$"""
            {"grantee":"{{f.Estate.BuilderId}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{decision.Id}}"}
            """, signer: operatorSigner);
        return engineer;
    }
}
