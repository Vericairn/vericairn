// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public sealed partial class CheckedChangeConversionRecordsTests
{
    // 0.9.6 is a patch release of 0.9.5 that does not read list-form checked changes (decision of December 12, 2026, which moved
    // CODE-97's release to 0.9.7), so an estate pinned to it is converted on its upgrade to 0.9.7, and a pin of 0.9.6 refuses list form.
    [Theory]
    [InlineData("release 0.9.5", false)]
    [InlineData("release 0.9.6", false)]
    [InlineData("release 0.9.6 abc", false)]
    [InlineData("release 0.9.7", true)]
    [InlineData("release 0.9.7-rc.1", true)]
    [InlineData("release 0.10.0", true)]
    [InlineData("source 0.9.7", false)]
    public void ListFormCheckedChangesAreReadFrom097NotFromThe096Patch(string pin, bool reads)
    {
        Assert.Equal(reads, CheckedChangeUpgrade.ReadsList(pin));
        Assert.Equal("0.9.7", CheckedChangeUpgrade.Version);
    }

    // The upgrade from the 0.9.6 patch to 0.9.7 is the one that enables list form and records the conversion's inventory.
    [Fact]
    public void TheUpgradeFromThe096PatchTo097EnablesListForm()
    {
        static bool Enables(string from, string to) =>
            CheckedChangeUpgrade.IsInventoryMigrationDraft(JsonSerializer.SerializeToElement(new { fromPin = from, toPin = to, changes = Array.Empty<string>() }));
        Assert.True(Enables("release 0.9.6", "release 0.9.7"));
        Assert.True(Enables("release 0.9.5", "release 0.9.7"));
        Assert.False(Enables("release 0.9.5", "release 0.9.6"));
        Assert.False(Enables("release 0.9.7", "release 0.9.8"));
    }

    [Theory]
    [InlineData("builder-edit", false)]
    [InlineData("builder-edit", true)]
    [InlineData("other-key", false)]
    [InlineData("other-key", true)]
    [InlineData("extra-entry", false)]
    [InlineData("extra-entry", true)]
    [InlineData("changed-checks", false)]
    [InlineData("changed-checks", true)]
    [InlineData("unsigned", false)]
    [InlineData("unsigned", true)]
    [InlineData("administrator", false)]
    [InlineData("administrator", true)]
    [InlineData("missing-request", false)]
    [InlineData("missing-request", true)]
    [InlineData("before-request", false)]
    [InlineData("before-request", true)]
    [InlineData("builder-edit-without-request", false)]
    [InlineData("builder-edit-without-request", true)]
    public void EstateCheckRefusesAnInvalidSuccessorEvenIfItClaimsToPredateTheMigration(string kind, bool backdated)
    {
        using var f = new ConversionEstate();
        if (kind is not ("missing-request" or "builder-edit-without-request")) f.Request();
        bool builder = kind is "builder-edit" or "builder-edit-without-request";
        string author = builder ? f.Estate.BuilderId : kind == "administrator" ? f.Administrator.Id : f.Estate.OperatorId;
        StoreSigner? signer = builder ? f.BuilderSigner : kind == "administrator" ? f.AdministratorSigner : f.OperatorSigner;
        JsonObject draft = builder ? Copy(f.Previous.Body) : Converted(f.Previous);
        if (builder) draft["summary"] = "An unrelated product edit.";
        JsonArray? entries = draft["changes"]?["repositories"] as JsonArray;
        switch (kind)
        {
            case "other-key":
                entries![0]!["mergeQueue"] = "required";
                break;
            case "extra-entry":
                JsonObject extra = entries![0]!.DeepClone().AsObject();
                extra["key"] = "tools";
                extra["repository"] = f.Tools.Id;
                entries.Add(extra);
                break;
            case "changed-checks":
                entries![0]!["requiredChecks"] = new JsonArray("other");
                break;
            case "unsigned":
                signer = null;
                break;
        }

        if (backdated) f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-5));
        else if (kind == "before-request") f.Estate.SetClock(f.Migration.AtTime.AddSeconds(2));
        RecordEnvelope candidate = f.Estate.Add("product", author, draft.ToJsonString(), supersedes: f.Previous.Id, signer: signer);
        EstateModel model = f.Estate.Load();
        if (signer is not null) Assert.True(SignatureChecks.IsAuthentic(model, candidate));
        if (kind == "administrator")
        {
            Assert.True(model.HasScopeAt(author, Scopes.Administer, candidate));
            Assert.False(model.HasRoleAt(author, Roles.Operator, candidate));
        }
        AssertOnlyError(model, candidate, "product.changes-conversion");
    }

    [Theory]
    [InlineData("backdated")]
    [InlineData("duplicate")]
    [InlineData("different-author")]
    [InlineData("unsigned")]
    [InlineData("unwitnessed-product")]
    public void EstateCheckRefusesAnInvalidConversionRequest(string kind)
    {
        using var f = new ConversionEstate();
        RecordEnvelope previous = f.Previous;
        if (kind == "backdated") f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-5));
        if (kind == "duplicate") f.Request();
        if (kind == "unwitnessed-product")
        {
            f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-5));
            previous = f.Estate.Add("product", f.Estate.OperatorId, f.Previous.Body.GetRawText(),
                supersedes: f.Previous.Id, signer: f.OperatorSigner);
            f.Estate.SetClock(f.Migration.AtTime.AddSeconds(5));
        }

        JsonObject body = Copy(CheckedChangeUpgrade.RequestBody(f.Estate.OperatorId, f.Migration, previous));
        bool forged = kind == "different-author";
        string by = forged ? f.Estate.BuilderId : f.Estate.OperatorId;
        body["askedBy"] = by;
        RecordEnvelope request = f.Estate.Add("operator-request", by, body.ToJsonString(), f.Release.Reference,
            signer: forged ? f.BuilderSigner : kind == "unsigned" ? null : f.OperatorSigner);
        EstateModel model = f.Estate.Load();
        Assert.Contains(model.Findings, finding => finding is { Severity: Severity.Error, Code: "operator-request.changes-conversion" }
            && finding.Location == request.ExpectedPath);
    }

    [Fact]
    public void OnlyTheRecoveredInventoryCanWitnessHistoryAndAuthorizeARequest()
    {
        using var f = new ConversionEstate(inventory: false, droppedChanges: true);
        AssertValid(f.Estate.Load());
        Assert.Equal(CheckedChangeUpgrade.InventoryRequired, CheckedChangeUpgrade.RefuseWrite(f.Estate.Load(),
            f.Estate.BuilderId, JsonSerializer.SerializeToElement(ReleaseLineFixture.ProductBody()), null));
        f.Request();
        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-5));
        RecordEnvelope edit = f.Estate.Add("product", f.Estate.BuilderId, f.Previous.Body.GetRawText(),
            supersedes: f.Previous.Id, signer: f.BuilderSigner);
        JsonObject unrelated = ReleaseLineFixture.ProductBody();
        unrelated["name"] = "Late product";
        unrelated["slug"] = "late-product";
        RecordEnvelope late = f.Estate.Add("product", f.Estate.BuilderId, unrelated.ToJsonString(), signer: f.BuilderSigner);
        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(20));
        f.Request(edit);
        Assert.False(CheckedChangeUpgrade.Requests(f.Estate.Load(), edit));

        f.Recover();
        EstateModel model = f.Estate.Load();
        Assert.True(CheckedChangeUpgrade.Requests(model, f.Previous));
        Assert.False(CheckedChangeUpgrade.Requests(model, edit));
        Assert.Equal(new[] { edit.ExpectedPath, late.ExpectedPath }.Order(StringComparer.Ordinal),
            model.Findings.Where(finding => finding.Severity == Severity.Error && finding.Code == CheckedChangeUpgrade.RefusalCode)
                .Select(finding => finding.Location).Order(StringComparer.Ordinal));
        Assert.All(model.Findings.Where(finding => finding.Severity == Severity.Error), finding => Assert.Equal(CheckedChangeUpgrade.RefusalCode, finding.Code));
    }

    [Theory]
    [InlineData("builder", false, true, false)]
    [InlineData("local-engineering", false, true, false)]
    [InlineData("administer", false, true, false)]
    [InlineData("operator", false, true, false)]
    [InlineData("local-engineering", false, false, false)]
    [InlineData("local-engineering", true, true, false)]
    [InlineData("local-engineering", true, true, true)]
    public void AnAdditionalListEnablingMigrationCanNeitherUnfreezeNorReplaceTheInventory(string kind, bool recovered, bool withInventory, bool backdated)
    {
        using var f = new ConversionEstate(inventory: false);
        if (recovered) f.Recover();
        EstateModel before = f.Estate.Load();
        RecordEnvelope accepted = CheckedChangeUpgrade.InventoryMigration(before)!;
        (string by, StoreSigner signer) = f.OtherAuthor(kind);
        JsonObject body = Copy(f.Migration.Body);
        if (withInventory)
        {
            body["changes"] = new JsonArray([.. CheckedChangeUpgrade.MigrationProductPins(before, "release 0.9.5", "release 0.9.7")
                .Select(pin => (JsonNode)pin)]);
        }

        if (backdated) f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-5));
        RecordEnvelope extra = f.Estate.Add("migration", by, body.ToJsonString(), signer: signer);
        EstateModel model = f.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(model, extra));
        Assert.Contains(model.Findings, finding => finding is { Severity: Severity.Error, Code: CheckedChangeUpgrade.RefusalCode }
            && finding.Location == extra.ExpectedPath);
        Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error && finding.Location == accepted.ExpectedPath);
        Assert.Equal(accepted.Id, CheckedChangeUpgrade.InventoryMigration(model)?.Id);
        Assert.Equal(recovered ? null : f.Migration.Id, CheckedChangeUpgrade.MissingInventoryMigration(model)?.Id);
    }

    [Theory]
    [InlineData("builder")]
    [InlineData("local-engineering")]
    [InlineData("administer")]
    [InlineData("operator")]
    public void OnlyTheRootOperatorCanSignARecoveredInventory(string kind)
    {
        using var f = new ConversionEstate(inventory: false);
        (string by, StoreSigner signer) = f.OtherAuthor(kind);
        RecordEnvelope attempt = f.WriteRecovery(by, signer);
        EstateModel model = f.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(model, attempt));
        Assert.Contains(model.Findings, finding => finding is { Severity: Severity.Error, Code: CheckedChangeUpgrade.RefusalCode }
            && finding.Location == attempt.ExpectedPath);
        Assert.Equal(f.Migration.Id, CheckedChangeUpgrade.MissingInventoryMigration(model)?.Id);
    }

    [Fact]
    public void TheSecondRootRecoveryCannotDisplaceTheFirst()
    {
        using var f = new ConversionEstate(inventory: false);
        RecordEnvelope accepted = f.Recover();
        RecordEnvelope extra = f.WriteRecovery(f.Estate.OperatorId, f.OperatorSigner);
        EstateModel model = f.Estate.Load();
        AssertOnlyError(model, extra, CheckedChangeUpgrade.RefusalCode);
        Assert.Equal(accepted.Id, CheckedChangeUpgrade.InventoryMigration(model)?.Id);
        Assert.Null(CheckedChangeUpgrade.MissingInventoryMigration(model));
    }

    [Fact]
    public void RecoveryRequiresTheExactHeldRevisionHash()
    {
        using var f = new ConversionEstate(inventory: false);
        JsonObject alternate = Copy(f.Previous.Body);
        alternate["summary"] = "A different summary under the same identifier.";
        RecordEnvelope product = RecordAuthor.Create(new RecordDraft("product", f.Previous.By, JsonSerializer.SerializeToElement(alternate),
            Supersedes: f.Previous.Supersedes, Id: f.Previous.Id, At: f.Previous.AtTime, Format: f.Previous.Format)).Envelope;
        Assert.NotEqual(f.Previous.ComputedHash, product.ComputedHash);
        RecordEnvelope recovery = f.Estate.Add("migration", f.Estate.OperatorId,
            CheckedChangeUpgrade.RecoveryBody(f.Migration, [product]).GetRawText(), signer: f.OperatorSigner);
        EstateModel model = f.Estate.Load();
        AssertOnlyError(model, recovery, CheckedChangeUpgrade.RefusalCode);
        Assert.Equal(f.Migration.Id, CheckedChangeUpgrade.MissingInventoryMigration(model)?.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABranchWithdrawnBeforeThePinMoveNeedsNoConversionAndCannotReturn(bool inventory)
    {
        using var f = new ConversionEstate(inventory, fork: true);
        RecordEnvelope withdrawn = f.Withdrawn!;
        if (!inventory)
        {
            RecordEnvelope head = Assert.Single(CheckedChangeUpgrade.RecoveryCandidates(f.Estate.Load(), f.Migration));
            Assert.Equal(f.Previous.Id, head.Id);
            f.Recover();
        }

        EstateModel model = f.Estate.Load();
        AssertValid(model);
        Assert.Equal(f.Previous.Id, Assert.Single(CheckedChangeUpgrade.PendingConversions(model)).Id);
        Assert.False(CheckedChangeUpgrade.IsPinnedLegacyHead(model, withdrawn));

        f.Request();
        RecordEnvelope conversion = f.Convert(f.Previous);
        model = f.Estate.Load();
        AssertValid(model);
        Assert.Empty(CheckedChangeUpgrade.PendingConversions(model));
        Assert.NotNull(CheckedChangeUpgrade.RefuseWrite(model, f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(Converted(withdrawn)), withdrawn.Id));

        RecordEnvelope late = f.Convert(withdrawn);
        model = f.Estate.Load();
        Assert.True(model.Counts(late));
        Assert.False(model.IsCurrent(late));
        Assert.Equal(conversion.Id, Assert.Single(model.Current("product")).Id);
        AssertValid(model);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoCurrentConversionsOfOneRepositoryRaiseTheRepositoryFinding(bool separateLines)
    {
        using var f = new ConversionEstate(sharedRepository: separateLines);
        RecordEnvelope other = separateLines ? f.SharedProduct! : f.Previous;
        f.Request();
        if (separateLines) f.Request(other);
        RecordEnvelope first = f.Convert(f.Previous);
        RecordEnvelope second = f.Convert(other);

        EstateModel model = f.Estate.Load();
        foreach (RecordEnvelope product in new[] { first, second })
        {
            Assert.True(model.IsCurrent(product));
            Assert.Contains(model.Findings, finding => finding is { Severity: Severity.Error, Code: "product.changes-repository" }
                && finding.Location.StartsWith(product.ExpectedPath, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AnIntermediateRevisionCannotMakeAnUnfaithfulConversionValid()
    {
        using var f = new ConversionEstate();
        f.Request();
        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-5));
        JsonObject intermediate = Copy(f.Previous.Body);
        intermediate.Remove("changes");
        RecordEnvelope edit = f.Estate.Add("product", f.Estate.OperatorId, intermediate.ToJsonString(), supersedes: f.Previous.Id, signer: f.OperatorSigner);
        f.Estate.Add("product", f.Estate.OperatorId, Converted(f.Previous).ToJsonString(), supersedes: edit.Id, signer: f.OperatorSigner);
        Assert.Contains(f.Estate.Load().Findings, finding => finding is { Severity: Severity.Error, Code: "product.changes-conversion" }
            && finding.Location == edit.ExpectedPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSignedConversionAndLaterBuilderEditsKeepEarlierProductsValid(bool inventory)
    {
        using var f = new ConversionEstate(inventory);
        AssertValid(f.Estate.Load());
        if (!inventory) f.Recover();
        f.Request();
        AssertValid(f.Estate.Load());
        JsonObject body = Converted(f.Previous);
        RecordEnvelope conversion = f.Estate.Add("product", f.Estate.OperatorId, body.ToJsonString(), supersedes: f.Previous.Id,
            signer: f.OperatorSigner);
        body["summary"] = "Builder edit after conversion.";
        RecordEnvelope later = f.Estate.Add("product", f.Estate.BuilderId, body.ToJsonString(), supersedes: conversion.Id,
            signer: f.BuilderSigner);
        EstateModel model = f.Estate.Load();
        AssertValid(model);
        Assert.Equal(later.Id, Assert.Single(model.Current("product")).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHistoricalRelaxationStaysInertUntilTheOperatorRestatesItWithTheReaderMarker(bool restate)
    {
        using var f = new ConversionEstate();
        f.Request();
        RecordEnvelope conversion = f.Convert(f.Previous);
        const string setting = "messages.blockedTerms";
        RecordEnvelope approval = f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Message level","statement":"Warn on blocked terms.","summary":"Warn on blocked terms.",
             "effects":["Warn on blocked terms."],"affects":[],"decidedBy":"{{f.Estate.OperatorId}}",
             "decidedAt":"{{RecordParser.FormatTimestamp(f.Estate.Clock)}}","stake":"low","notAuthorized":[]}
            """, signer: f.OperatorSigner);
        JsonObject body = Copy(conversion.Body);
        JsonNode entry = body["changes"]!["repositories"]![0]!;
        entry["settings"] = new JsonObject { ["messages"] = new JsonObject { ["blockedTerms"] = "warn" } };
        entry["relaxations"] = new JsonArray(new JsonObject
        {
            ["setting"] = setting, ["reason"] = "Warn for the approved period.", ["decision"] = approval.Id,
        });
        RecordEnvelope product = f.Estate.Add("product", f.Estate.OperatorId, body.ToJsonString(), supersedes: conversion.Id,
            signer: f.OperatorSigner);
        if (restate)
        {
            entry["settings"]!["requiresReader"] = true;
            product = f.Estate.Add("product", f.Estate.OperatorId, body.ToJsonString(), supersedes: product.Id,
                signer: f.OperatorSigner);
        }
        EstateModel model = f.Estate.Load();

        AssertValid(model);
        ProductChangeDeclaration declaration = Assert.Single(ProductChanges.Read(product.Body)!);
        CommitMessages.Settings estate = CommitMessages.In(model, f.Estate.Clock);
        Assert.Equal(CommitMessages.Refuse, estate.Level);
        Assert.Equal(restate ? CommitMessages.Warn : CommitMessages.Refuse, declaration.Settings.Messages(estate, declaration.Key).Level);
        if (restate) Assert.Equal(approval.Id, Assert.Single(declaration.Settings.EffectiveRelaxations(estate)).Decision);
        else Assert.Empty(declaration.Settings.EffectiveRelaxations(estate));
    }

    [Fact]
    public void AProductSuccessorFollowsItsConversionEvenWhenTheClaimedOrderIsReversed()
    {
        using var f = new ConversionEstate();
        f.Request();
        DateTimeOffset at = f.Estate.Clock.AddSeconds(5);
        f.Estate.SetClock(at);
        JsonObject body = Converted(f.Previous);
        RecordEnvelope conversion = f.Estate.Add("product", f.Estate.OperatorId, body.ToJsonString(), supersedes: f.Previous.Id,
            id: "01M00000000000000000000002", signer: f.OperatorSigner);
        body["summary"] = "Builder edit after conversion.";
        f.Estate.SetClock(at);
        RecordEnvelope later = f.Estate.Add("product", f.Estate.BuilderId, body.ToJsonString(), supersedes: conversion.Id,
            id: "01M00000000000000000000001", signer: f.BuilderSigner);
        Assert.True(GoalRules.Before(later, conversion));
        EstateModel model = f.Estate.Load();
        AssertValid(model);
        Assert.Equal(later.Id, Assert.Single(model.Current("product")).Id);
    }

    [Theory]
    [InlineData("operator")]
    [InlineData("builder")]
    [InlineData("administrator")]
    [InlineData("unsigned")]
    [InlineData("keeps-stray")]
    public void OnlyTheSignedOperatorReconciliationThatKeepsTheConversionWithdrawsTheStray(string kind)
    {
        using var f = new ConversionEstate();
        f.Request();
        RecordEnvelope conversion = f.Estate.Add("product", f.Estate.OperatorId, Converted(f.Previous).ToJsonString(),
            supersedes: f.Previous.Id, signer: f.OperatorSigner);
        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-3));
        JsonObject edit = Copy(f.Previous.Body);
        edit["summary"] = "An honest edit from another machine still on the earlier pin.";
        RecordEnvelope stray = f.Estate.Add("product", f.Estate.BuilderId, edit.ToJsonString(), supersedes: f.Previous.Id, signer: f.BuilderSigner);
        edit["summary"] = "A second edit on the same machine.";
        RecordEnvelope descendant = f.Estate.Add("product", f.Estate.BuilderId, edit.ToJsonString(), supersedes: stray.Id, signer: f.BuilderSigner);
        EstateModel before = f.Estate.Load();
        Assert.True(before.Counts(stray));
        Assert.Contains(before.Findings, finding => finding is { Severity: Severity.Error, Code: "product.changes-conversion" }
            && finding.Location == stray.ExpectedPath);

        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(20));
        string by = kind == "builder" ? f.Estate.BuilderId : kind == "administrator" ? f.Administrator.Id : f.Estate.OperatorId;
        StoreSigner? signer = kind == "builder" ? f.BuilderSigner : kind == "administrator" ? f.AdministratorSigner
            : kind == "unsigned" ? null : f.OperatorSigner;
        RecordEnvelope reconciliation = f.Estate.Add("reconciliation", by, JsonSerializer.Serialize(new
        {
            kept = kind == "keeps-stray" ? stray.Id : conversion.Id,
            withdrawn = new[] { kind == "keeps-stray" ? conversion.Id : stray.Id },
            note = "Keep one revision after the checked-change upgrade.",
        }), f.Previous.Reference, signer: signer);

        EstateModel model = f.Estate.Load();
        if (kind == "operator")
        {
            AssertValid(model);
            Assert.True(model.Counts(stray));
            Assert.True(model.Counts(descendant));
            Assert.False(model.IsCurrent(stray));
            Assert.False(model.IsCurrent(descendant));
            Assert.Equal(conversion.Id, Assert.Single(model.Current("product")).Id);
            return;
        }

        if (kind == "administrator") Assert.True(model.HasScopeAt(by, Scopes.Administer, reconciliation));
        if (signer is not null) Assert.True(SignatureChecks.IsAuthentic(model, reconciliation));
        Assert.True(model.Counts(stray));
        Assert.True(model.Counts(descendant));
        Assert.Contains(model.Findings, finding => finding is { Severity: Severity.Error, Code: "reconciliation.changes-conversion" }
            && finding.Location == reconciliation.ExpectedPath);
        Assert.Contains(model.Findings, finding => finding is { Severity: Severity.Error, Code: "reconcile.successors" }
            && finding.Location == f.Previous.ExpectedPath);
    }

    private static JsonObject Copy(JsonElement body) => JsonNode.Parse(body.GetRawText())!.AsObject();

    private static JsonObject Converted(RecordEnvelope product)
    {
        JsonObject body = Copy(product.Body);
        JsonObject entry = body["changes"]!.DeepClone().AsObject();
        entry["key"] = "code";
        entry["role"] = "code";
        body["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
        return body;
    }

    private static void AssertOnlyError(EstateModel model, RecordEnvelope record, string code)
    {
        Finding error = Assert.Single(model.Findings, f => f.Severity == Severity.Error);
        Assert.Equal(code, error.Code);
        Assert.Equal(record.ExpectedPath, error.Location);
    }

    private static void AssertValid(EstateModel model) => Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));

    private sealed class ConversionEstate : IDisposable
    {
        private readonly EstateLineFixture line = new();
        private readonly RecordEnvelope[] preUpgradeProducts;
        private readonly RecordEnvelope administrationDecision;
        private RecordEnvelope? recovered;

        internal ConversionEstate(bool inventory = true, bool droppedChanges = false, bool fork = false, bool sharedRepository = false,
            bool legacyEngineeringMigration = false)
        {
            line.Follow(version: "0.9.5");
            OperatorSigner = Estate.AdmitFileSigner();
            BuilderSigner = Estate.AdmitFileSigner(Estate.BuilderId, OperatorSigner);
            Administrator = Estate.Add("principal", Estate.OperatorId, """{"kind":"human","name":"Test Administrator","roles":["builder"]}""");
            AdministratorSigner = Estate.AdmitFileSigner(Administrator.Id, OperatorSigner);
            administrationDecision = Estate.Add("decision", Estate.OperatorId, $$"""
                {"title":"Administration","statement":"Grant administration.","summary":"Test grant.","synthesis":"A bounded grant.","effects":["Administer the estate."],"affects":[],"decidedBy":"{{Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
                """);
            Grant(Administrator.Id, Scopes.Administer);
            if (legacyEngineeringMigration) Grant(Estate.BuilderId, Scopes.LocalEngineering);

            RecordEnvelope code = Repository("Example/code");
            Tools = Repository("Example/tools");
            JsonObject body = ReleaseLineFixture.ProductBody();
            body["changes"] = new JsonObject
            {
                ["provider"] = "github-pull-requests", ["repository"] = code.Id, ["target"] = "main",
                ["requiredChecks"] = new JsonArray("check"),
            };
            RecordEnvelope legacy = line.Releases.ReviseProduct(body);
            body["summary"] = "An edit accepted before upgrading.";
            Previous = Estate.Add("product", Estate.BuilderId, body.ToJsonString(), supersedes: legacy.Id, signer: BuilderSigner);
            if (fork)
            {
                JsonObject other = Copy(Previous.Body);
                other["summary"] = "A fork withdrawn before the upgrade.";
                Withdrawn = Estate.Add("product", Estate.BuilderId, other.ToJsonString(), supersedes: legacy.Id, signer: BuilderSigner);
                Estate.Add("reconciliation", Estate.OperatorId, JsonSerializer.Serialize(new
                {
                    kept = Previous.Id, withdrawn = new[] { Withdrawn.Id }, note = "Keep the selected product revision before upgrading.",
                }), legacy.Reference, signer: OperatorSigner);
            }
            if (sharedRepository)
            {
                JsonObject shared = Copy(Previous.Body);
                shared["name"] = "Other product";
                shared["slug"] = "other-product";
                SharedProduct = Estate.Add("product", Estate.OperatorId, shared.ToJsonString(), signer: OperatorSigner);
            }
            if (droppedChanges)
            {
                body["name"] = "Older product";
                body["slug"] = "older-product";
                body["changes"]!["repository"] = Tools.Id;
                RecordEnvelope older = Estate.Add("product", Estate.OperatorId, body.ToJsonString(), signer: OperatorSigner);
                body.Remove("changes");
                Estate.Add("product", Estate.OperatorId, body.ToJsonString(), supersedes: older.Id, signer: OperatorSigner);
            }
            AssertValid(Estate.Load());
            preUpgradeProducts = [.. Estate.Load().Current("product")];
            Release = line.Publish("0.9.7");
            Estate.SetClock(Estate.Clock.AddSeconds(10));
            string[] changes = inventory ? [.. CheckedChangeUpgrade.MigrationProductPins(Estate.Load(), "release 0.9.5", "release 0.9.7")] : [];
            Migration = Estate.Add("migration", legacyEngineeringMigration ? Estate.BuilderId : Estate.OperatorId, JsonSerializer.Serialize(new
            {
                fromPin = "release 0.9.5", toPin = "release 0.9.7", fromFormat = 3, toFormat = 3,
                migrations = Array.Empty<string>(), changes, release = Release.Id,
            }), signer: legacyEngineeringMigration ? BuilderSigner : OperatorSigner);
            line.Follow(version: "0.9.7");
        }

        internal TestEstate Estate => line.Estate;
        internal StoreSigner OperatorSigner { get; }
        internal StoreSigner BuilderSigner { get; }
        internal StoreSigner AdministratorSigner { get; }
        internal RecordEnvelope Administrator { get; }
        internal RecordEnvelope Tools { get; }
        internal RecordEnvelope Previous { get; }
        internal RecordEnvelope? SharedProduct { get; }
        internal RecordEnvelope? Withdrawn { get; }
        internal RecordEnvelope Release { get; }
        internal RecordEnvelope Migration { get; }

        internal RecordEnvelope Recover() => recovered = WriteRecovery(Estate.OperatorId, OperatorSigner);

        internal RecordEnvelope WriteRecovery(string by, StoreSigner signer)
        {
            Estate.SetClock(Estate.Clock.AddSeconds(5));
            return Estate.Add("migration", by, CheckedChangeUpgrade.RecoveryBody(Migration, preUpgradeProducts).GetRawText(), signer: signer);
        }

        internal RecordEnvelope Convert(RecordEnvelope product) => Estate.Add("product", Estate.OperatorId,
            Converted(product).ToJsonString(), supersedes: product.Id, signer: OperatorSigner);

        internal (string By, StoreSigner Signer) OtherAuthor(string kind)
        {
            if (kind == "administer") return (Administrator.Id, AdministratorSigner);
            if (kind == "operator")
            {
                RecordEnvelope other = Estate.Add("principal", Estate.OperatorId,
                    """{"kind":"human","name":"Another Operator","roles":["operator"]}""", signer: OperatorSigner);
                return (other.Id, Estate.AdmitFileSigner(other.Id, OperatorSigner));
            }
            if (kind == "local-engineering") Grant(Estate.BuilderId, Scopes.LocalEngineering);
            return (Estate.BuilderId, BuilderSigner);
        }

        private void Grant(string to, string scope) => Estate.Add("authority", Estate.OperatorId, $$"""
            {"grantee":"{{to}}","scope":["{{scope}}"],"reserved":["publication"],"conditions":[],"basis":"{{administrationDecision.Id}}"}
            """, signer: OperatorSigner);

        internal void Request(RecordEnvelope? product = null)
        {
            Estate.SetClock(Estate.Clock.AddSeconds(5));
            Estate.Add("operator-request", Estate.OperatorId, CheckedChangeUpgrade.RequestBody(Estate.OperatorId, recovered ?? Migration, product ?? Previous).GetRawText(),
                Release.Reference, signer: OperatorSigner);
        }

        private RecordEnvelope Repository(string location) => Estate.Add("resource", Estate.OperatorId, $$"""
            {"kind":"repository","name":"{{location}}","role":"Source","location":{"github":"{{location}}"},"visibility":"private"}
            """);

        public void Dispose() => line.Dispose();
    }
}
