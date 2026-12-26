// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed partial class CheckedChangeUpgradeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpgradePreviewNamesDuplicateLegacyDeclarationsBeforeMovingThePin(bool separateResources)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        RecordEnvelope first = Declare(f, out RecordEnvelope repository);
        JsonObject secondBody = JsonNode.Parse(first.Body.GetRawText())!.AsObject();
        secondBody["name"] = "Another product";
        secondBody["slug"] = "another-product";
        if (separateResources)
        {
            RecordEnvelope alias = f.Estate.Add("resource", f.Estate.OperatorId, repository.Body.GetRawText());
            secondBody["changes"]!["repository"] = alias.Id;
        }
        RecordEnvelope second = f.Estate.Add("product", f.Estate.OperatorId, secondBody.ToJsonString());
        f.Publish("0.9.7");
        using EstateService service = EstateService.Open(f.Estate.Root);

        EstateModel before = service.Session.Load();
        Assert.False(before.Findings.HasErrors, string.Join('\n', before.Findings));
        (UpgradeResponse? preview, Problem? refusal) = service.Upgrade(new("0.9.7", null, true));
        Assert.Null(preview);
        Assert.NotNull(refusal);
        Assert.Equal("product.changes-repository", refusal.Code);
        Assert.Contains(first.Id, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(second.Id, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(EstateModel.BodyString(first, "name")!, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Another product", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Example/widget", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("remove their changes declarations", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("product.changes-repository", service.Upgrade(new("0.9.7", f.Estate.OperatorId, false)).Problem?.Code);
        Assert.Equal("0.9.5", service.Session.Load().Manifest!.Version);
        Assert.Empty(service.Session.Load().OfType("migration"));
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        secondBody.Remove("changes");
        WriteOutcome repaired = service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(secondBody), Supersedes: second.Id));
        Assert.True(repaired.Ok, repaired.Problem?.Message);
        (UpgradeResponse? ready, Problem? problem) = service.Upgrade(new("0.9.7", null, true));
        Assert.Null(problem);
        Assert.False(ready!.Applied);
    }

    [Fact]
    public void UpgradeRequestsAnOperatorConversionAfterMovingThePinAndKeepsBothFormsOperational()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        f.Estate.AdmitFileSigner();
        RecordEnvelope before = Declare(f, out RecordEnvelope repository);
        RecordEnvelope release = f.Publish("0.9.7");
        string clone = Directory.CreateDirectory(Path.Combine(f.Estate.Root, "checked-clone")).FullName;
        string remote = Path.Combine(f.Estate.Root, "checked-remote.git");
        Git(clone, "init", "--initial-branch=main");
        Git(clone, "commit", "--allow-empty", "-m", "Start the repository");
        string target = Git(clone, "rev-parse", "HEAD");
        Git(clone, "clone", "--bare", "--", clone, remote);
        Git(clone, "checkout", "-b", "work/legacy");
        Git(clone, "commit", "--allow-empty", "-m", "Before conversion");
        string legacyHead = Git(clone, "rev-parse", "HEAD");
        RepositoryClones.Register(f.Estate.Estate.Id, repository.Id, clone);
        using EstateService service = EstateService.Open(f.Estate.Root);
        var provider = new ChangesFlowTests.ControlledProvider { Remote = remote, ObserveAlreadyCoveredTarget = true };
        service.Providers = new() { PushAdapter = new GitPushAdapter(), SecretScanner = new ChangesFlowTests.TestScanner() };
        service.Providers.Register(provider);
        var beforePush = new ChangesPushRequest(before.Id, "work/legacy", legacyHead, f.Estate.OperatorId);

        NewRecordRequest Revision(string by, JsonObject body, string predecessor) =>
            new("product", by, JsonSerializer.SerializeToElement(body), Supersedes: predecessor);

        JsonObject converted = Converted(before);
        WriteOutcome early = service.NewRecord(Revision(f.Estate.OperatorId, converted, before.Id));
        Assert.Equal("product.changes-conversion", early.Problem?.Code);
        (UpgradeResponse? preview, Problem? previewProblem) = service.Upgrade(new("0.9.7", null, true));
        Assert.Null(previewProblem);
        Assert.False(preview!.Applied);
        Assert.Equal("0.9.5", service.Session.Load().Manifest!.Version);
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        ChangeResponse former = service.ExerciseCheckedPush(beforePush);
        Assert.True(former.Ok, former.Message);
        RecordEnvelope pushedBefore = service.Session.Load().ById[former.Operation!.Id];
        Assert.Equal("default", pushedBefore.Body.GetProperty("target").GetProperty("declaration").GetString());
        service.BeforeStoringTogether = authored =>
        {
            if (authored.Envelope.Type == "operator-request")
                Assert.Equal("0.9.7", f.Estate.Load().Manifest!.Version);
        };
        (UpgradeResponse? upgraded, Problem? upgradeProblem) = service.Upgrade(new("0.9.7", f.Estate.OperatorId, false));
        Assert.True(upgradeProblem is null, upgradeProblem?.Message);
        Assert.True(upgraded!.Applied);
        Assert.Equal("readable", upgraded.Return?.Readability);

        EstateModel waiting = service.Session.Load();
        Assert.Equal(before.Id, Assert.Single(waiting.Current("product")).Id);
        RecordEnvelope migration = Assert.Single(waiting.OfType("migration"));
        Assert.True(SignatureChecks.IsAuthentic(waiting, migration));
        Assert.Contains(migration.Body.GetProperty("changes").EnumerateArray(),
            item => item.GetString()!.EndsWith($"product:{before.Id}:{before.ComputedHash}", StringComparison.Ordinal));
        RecordEnvelope request = Assert.Single(waiting.Current("operator-request"));
        Assert.Equal(release.Reference, request.Subject);
        Assert.Equal(f.Estate.OperatorId, EstateModel.BodyString(request, "to"));
        Assert.True(SignatureChecks.IsAuthentic(waiting, request));
        Assert.Contains($"product:{before.Id}:{before.ComputedHash}", request.Body.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("Sign the conversion", service.OperatorRequests().Json.GetRawText(), StringComparison.Ordinal);
        JsonNode draft = JsonNode.Parse(request.Body.GetProperty("content")[2].GetProperty("text").GetString()!)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(before.Body.GetProperty("changes").GetRawText()),
            LegacyFields(draft["repositories"]![0]!.AsObject())));
        Assert.Null(service.Upgrade(new("0.9.7", f.Estate.OperatorId, false)).Problem);
        Assert.Single(service.Session.Load().OfType("operator-request"));

        JsonObject builderEdit = JsonNode.Parse(before.Body.GetRawText())!.AsObject();
        builderEdit["summary"] = "An unrelated product edit.";
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.BuilderId, builderEdit, before.Id)).Problem?.Code);
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.BuilderId, converted, before.Id)).Problem?.Code);
        JsonObject relaxed = converted.DeepClone().AsObject();
        relaxed["changes"]!["repositories"]![0]!["requiredChecks"] = new JsonArray();
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.OperatorId, relaxed, before.Id)).Problem?.Code);
        Assert.Equal("product.changes-conversion", service.NewRecord(Revision(f.Estate.OperatorId, converted, before.Id) with { At = before.At }).Problem?.Code);

        // The previous push's exact receipt is still usable while the operator request waits.
        ChangeResponse pendingOpen = service.ChangesOpen(new(before.Id, "work/legacy", legacyHead, "Legacy change", "Review legacy change.", f.Estate.OperatorId));
        Assert.True(pendingOpen.Ok, pendingOpen.Message);
        WriteOutcome conversion = service.NewRecord(Revision(f.Estate.OperatorId, converted, before.Id));
        Assert.True(conversion.Ok, conversion.Problem?.Message);
        RecordEnvelope convertedProduct = service.Session.Load().ById[conversion.Written!.Id];
        Assert.True(SignatureChecks.IsAuthentic(service.Session.Load(), convertedProduct));
        ChangeResponse observedLegacy = service.ChangesObserve(new(pushedBefore.Id, f.Estate.OperatorId));
        Assert.True(observedLegacy.Ok, observedLegacy.Message);

        Git(clone, "checkout", "-b", "work/list", "main");
        Git(clone, "commit", "--allow-empty", "-m", "After conversion");
        string listHead = Git(clone, "rev-parse", "HEAD");
        ChangeResponse listPush = service.ExerciseCheckedPush(beforePush with { Product = convertedProduct.Id, Branch = "work/list", Head = listHead });
        Assert.True(listPush.Ok, listPush.Message);
        EstateModel after = service.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        Assert.Equal(pushedBefore.ComputedHash, after.ById[pushedBefore.Id].ComputedHash);
        Assert.Equal("code", after.ById[listPush.Operation!.Id].Body.GetProperty("target").GetProperty("declaration").GetString());
        Assert.Equal(legacyHead, Git(remote, "rev-parse", "refs/heads/work/legacy"));
        Assert.Equal(listHead, Git(remote, "rev-parse", "refs/heads/work/list"));
        Assert.Equal(target, Git(remote, "rev-parse", "refs/heads/main"));

        converted["summary"] = "Builder may revise the converted product now.";
        WriteOutcome later = service.NewRecord(Revision(f.Estate.BuilderId, converted, convertedProduct.Id));
        Assert.True(later.Ok, later.Problem?.Message);
    }

    [Fact]
    public void RetryingAnUpgradeRepairsTheRequestWhenThePinMovedButRequestStorageStopped()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        f.Estate.AdmitFileSigner();
        RecordEnvelope product = Declare(f, out _);
        f.Publish("0.9.7");
        using EstateService service = EstateService.Open(f.Estate.Root);
        service.BeforeStoringTogether = authored =>
        {
            if (authored.Envelope.Type == "operator-request") throw new IOException("Fixture interrupts the request write.");
        };
        (UpgradeResponse? stopped, Problem? problem) = service.Upgrade(new("0.9.7", f.Estate.OperatorId, false));
        Assert.Null(stopped);
        Assert.NotNull(problem);
        Assert.Equal("0.9.7", service.Session.Load().Manifest!.Version);
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        WriteOutcome skipped = service.NewRecord(new("product", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(Converted(product)), Supersedes: product.Id));
        Assert.Equal("product.changes-conversion", skipped.Problem?.Code);

        service.BeforeStoringTogether = null;
        (UpgradeResponse? retried, Problem? retryProblem) = service.Upgrade(new("0.9.7", f.Estate.OperatorId, false));
        Assert.Null(retryProblem);
        Assert.False(retried!.Applied);
        Assert.Single(service.Session.Load().OfType("operator-request"));
        Assert.Single(service.Session.Load().OfType("migration"));
        Assert.False(service.Session.Load().Findings.HasErrors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InstalledUpgradeRepairsA095MigrationWithoutAProductInventory(bool dirty, bool strayBeforeRecovery)
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        var signer = f.Estate.AdmitFileSigner();
        var builderSigner = strayBeforeRecovery ? f.Estate.AdmitFileSigner(f.Estate.BuilderId, signer) : null;
        Git(f.Estate.Root, "init", "--initial-branch=main");
        if (dirty) CommitEstate(f, "Estate before declaring checked changes");
        RecordEnvelope legacy = Declare(f, out _);
        JsonObject retired = JsonNode.Parse(legacy.Body.GetRawText())!.AsObject();
        retired["name"] = "Retired declaration";
        retired["slug"] = "retired-declaration";
        RecordEnvelope formerDeclaration = f.Estate.Add("product", f.Estate.OperatorId, retired.ToJsonString());
        retired.Remove("changes");
        RecordEnvelope retiredProduct = f.Estate.Add("product", f.Estate.OperatorId, retired.ToJsonString(), supersedes: formerDeclaration.Id);
        RecordEnvelope release = f.Publish("0.9.7");

        if (!dirty) CommitEstate(f, "Estate before moving from 0.9.5");
        string beforeCommit = Git(f.Estate.Root, "rev-parse", "HEAD");
        if (dirty) PopulateLiveStore(f);
        var (migration, restore) = MovePinAs095(f, signer, beforeCommit, clean: !dirty);
        CommitEstate(f, "Record the 0.9.5 migration and move the pin");

        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        service.Providers.Register(new GitCommandAdapter());
        EstateModel waiting = service.Session.Load();
        Assert.Equal("0.9.7", waiting.Manifest!.Version);
        Assert.True(SignatureChecks.IsAuthentic(waiting, migration));
        Assert.False(waiting.Findings.HasErrors, string.Join('\n', waiting.Findings));
        Assert.Empty(waiting.OfType("operator-request"));

        retired["summary"] = "A product revision attempted before recovery.";
        WriteOutcome productWrite = service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(retired),
            Supersedes: retiredProduct.Id));
        Assert.Equal("product.changes-conversion", productWrite.Problem?.Code);
        Assert.Contains("inventory", productWrite.Problem!.Message, StringComparison.OrdinalIgnoreCase);
        ChangeResponse observe = service.ChangesObserve(new(migration.Id, f.Estate.OperatorId));
        Assert.False(observe.Ok);
        Assert.Contains("inventory", observe.Message, StringComparison.OrdinalIgnoreCase);
        ChangeResponse change = service.ChangesOpen(new(legacy.Id, "work/legacy", beforeCommit,
            "Legacy change", "Review the legacy change.", f.Estate.OperatorId));
        Assert.False(change.Ok);
        Assert.Contains("inventory", change.Message, StringComparison.OrdinalIgnoreCase);
        WriteOutcome conversionRequest = service.NewRecord(new("operator-request", f.Estate.OperatorId,
            CheckedChangeUpgrade.RequestBody(f.Estate.OperatorId, migration, legacy), $"release:{release.Id}:{release.ComputedHash}"));
        Assert.Equal("product.changes-conversion", conversionRequest.Problem?.Code);
        Assert.Empty(service.Session.Load().OfType("operation"));

        AuthoredRecord? stray = builderSigner is null ? null : StrayRevision(f, legacy, builderSigner, migration.AtTime.AddSeconds(-1));
        if (stray is not null) RecordAuthor.Write(f.Estate.Root, stray);

        if (dirty)
        {
            string export = Path.Combine(restore.StateDirectory, "live.db");
            byte[] modified = File.ReadAllBytes(export);
            modified[^1] ^= 1;
            File.WriteAllBytes(export, modified);
        }

        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        if (stray is not null)
        {
            var suggested = RecoveryPreview(service, apply).CheckedChangeRecovery!;
            Assert.Contains(suggested.Products, product => product.Revision == stray.Envelope.Id);
            apply = apply with { ExcludeCheckedChangeHeads = [stray.Envelope.Id] };
        }
        var preview = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        Assert.Contains(preview.Products, product => product.Revision == legacy.Id && product.Disposition == "keep");
        if (stray is not null)
            Assert.Contains(preview.Products, product => product.Revision == stray.Envelope.Id && product.Disposition == "exclude");
        (UpgradeResponse? repaired, Problem? failure) = service.Upgrade(apply with { ConfirmCheckedChangeInventory = preview.Confirmation });
        Assert.True(failure is null, failure?.Message);
        Assert.False(repaired!.Applied);
        EstateModel requested = service.Session.Load();
        if (stray is null)
            Assert.False(requested.Findings.HasErrors, string.Join('\n', requested.Findings));
        else
            Assert.Contains(requested.Findings, finding => finding.Code == "product.changes-conversion"
                && finding.Location == stray.RelativePath);
        RecordEnvelope inventory = Assert.Single(requested.OfType("migration"), record => record.Id != migration.Id);
        Assert.True(SignatureChecks.IsAuthentic(requested, inventory));
        string?[] entries = [.. inventory.Body.GetProperty("changes").EnumerateArray().Select(entry => entry.GetString())];
        Assert.Contains($"Checked-change inventory for: migration:{migration.Id}:{migration.ComputedHash}", entries);
        Assert.Contains($"Product before checked-change conversion: product:{legacy.Id}:{legacy.ComputedHash}", entries);
        Assert.Contains($"Product before checked-change conversion: product:{retiredProduct.Id}:{retiredProduct.ComputedHash}", entries);
        Assert.Equal(migration.ComputedHash, requested.ById[migration.Id].ComputedHash);
        RecordEnvelope request = Assert.Single(requested.Current("operator-request"));
        Assert.Equal(release.Reference, request.Subject);
        Assert.Contains($"product:{legacy.Id}:{legacy.ComputedHash}", request.Body.GetRawText(), StringComparison.Ordinal);
        Assert.True(SignatureChecks.IsAuthentic(requested, request));

        WriteOutcome signed = service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(Converted(legacy)),
            Supersedes: legacy.Id));
        Assert.True(signed.Written is not null, WriteRefusal(signed));
        if (stray is not null)
        {
            RecordEnvelope kept = service.Session.Load().ById[signed.Written.Id];
            WriteOutcome reconciled = ReconcileStray(service, f, legacy, kept, stray.Envelope);
            Assert.True(reconciled.Ok, reconciled.Problem?.Message);
            Assert.True(service.Session.Load().Counts(stray.Envelope));
            Assert.False(service.Session.Load().IsCurrent(stray.Envelope));
        }
        EstateModel after = service.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        Assert.True(SignatureChecks.IsAuthentic(after, after.ById[signed.Written.Id]));
        Assert.All(new[] { migration, formerDeclaration, retiredProduct }, record => Assert.True(after.Counts(record)));
        Assert.Null(service.Upgrade(new("0.9.7", f.Estate.OperatorId, false)).Problem);
        Assert.Single(service.Session.Load().OfType("operator-request"));
    }

    [Fact]
    public void RecoveryShowsTheWithdrawnBranchAndBindsItsReconciliation()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        StoreSigner builder = f.Estate.AdmitFileSigner(f.Estate.BuilderId, signer);
        RecordEnvelope decision = f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Product administration","statement":"Grant administration.","summary":"Test grant.","synthesis":"A bounded grant.","effects":["Administer products."],"affects":[],"decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """);
        f.Estate.Add("authority", f.Estate.OperatorId, $$"""
            {"grantee":"{{f.Estate.BuilderId}}","scope":["administer"],"reserved":["publication"],"conditions":[],"basis":"{{decision.Id}}"}
            """, signer: signer);
        RecordEnvelope predecessor = Declare(f, out _);
        RecordEnvelope former = f.Releases.ReviseProduct(JsonNode.Parse(predecessor.Body.GetRawText())!.AsObject());
        f.Publish("0.9.7");
        f.Estate.SetClock(f.Estate.Clock.AddMinutes(1));
        var (migration, _) = MovePinAs095(f, signer, commit: null, clean: false);
        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        Assert.Equal(former.Id, Assert.Single(RecoveryPreview(service, apply).CheckedChangeRecovery!.Products).Revision);

        // These files arrive after the move, but claim to be an earlier revision and reconciliation.
        f.Estate.SetClock(migration.AtTime.AddSeconds(-10));
        JsonObject body = JsonNode.Parse(predecessor.Body.GetRawText())!.AsObject();
        body["changes"]!["requiredChecks"] = new JsonArray("lint");
        RecordEnvelope kept = f.Estate.Add("product", f.Estate.BuilderId, body.ToJsonString(), supersedes: predecessor.Id, signer: builder);
        string settlement = JsonSerializer.Serialize(new
        {
            kept = kept.Id,
            withdrawn = new[] { former.Id },
            note = "Use the revised check.",
        });
        RecordEnvelope reconciliation = f.Estate.Add("reconciliation", f.Estate.BuilderId, settlement, predecessor.Reference, signer: builder);
        CheckedChangeRecoveryPlan first = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        Assert.Equal(kept.Id, Assert.Single(first.Products).Revision);
        Assert.Equal(new CheckedChangeRecoveryWithdrawal(EstateModel.BodyString(former, "name")!, former.Id, former.ComputedHash,
            reconciliation.Id, reconciliation.ComputedHash, f.Estate.BuilderId, reconciliation.At), Assert.Single(first.Withdrawals));

        File.Delete(Path.Combine(f.Estate.Root, reconciliation.ExpectedPath));
        RecordEnvelope replacement = f.Estate.Add("reconciliation", f.Estate.BuilderId, settlement, predecessor.Reference, signer: builder);
        CheckedChangeRecoveryPlan changed = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        Assert.Equal(kept.Id, Assert.Single(changed.Products).Revision);
        Assert.Equal(replacement.Id, Assert.Single(changed.Withdrawals).Reconciliation);
        Assert.NotEqual(first.Confirmation, changed.Confirmation);
        Assert.Equal("product.changes-conversion", service.Upgrade(apply with { ConfirmCheckedChangeInventory = first.Confirmation }).Problem?.Code);
        Assert.Equal(migration.Id, CheckedChangeUpgrade.MissingInventoryMigration(service.Session.Load())?.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryShowsAHeadMissingFromTheStaleExportAndConvertsItsChecks(bool clockSkew)
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        RecordEnvelope legacy = Declare(f, out _);
        f.Publish("0.9.7");
        Git(f.Estate.Root, "init", "--initial-branch=main");
        CommitEstate(f, "Version before adding a check");
        string commit = Git(f.Estate.Root, "rev-parse", "HEAD");
        PopulateLiveStore(f);

        JsonObject withCheck = JsonNode.Parse(legacy.Body.GetRawText())!.AsObject();
        withCheck["changes"]!["requiredChecks"] = new JsonArray("check", "security");
        DateTimeOffset at = f.Estate.Clock;
        if (clockSkew) f.Estate.SetClock(at.AddMinutes(1));
        RecordEnvelope head = f.Releases.ReviseProduct(withCheck);
        if (clockSkew) f.Estate.SetClock(at);
        var (_, restore) = MovePinAs095(f, signer, commit, clean: false);
        Assert.Contains("live.db", restore.Files);
        CommitInstalledManifest(f);

        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        service.Providers = new();
        service.Providers.Register(new GitCommandAdapter());
        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        if (clockSkew)
        {
            var withLaterClaim = RecoveryPreview(service, apply).CheckedChangeRecovery!;
            Assert.Contains(withLaterClaim.Products, row => row.Revision == head.Id && row.Disposition == "after-pin");
            apply = apply with { IncludeCheckedChangeHeads = [head.Id] };
        }
        var preview = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        var row = Assert.Single(preview.Products);
        Assert.Equal(EstateModel.BodyString(head, "name"), row.Name);
        Assert.Equal(head.Id, row.Revision);
        Assert.Equal(head.ComputedHash, row.Hash);
        Assert.Equal("keep", row.Disposition);
        Assert.Contains(row.Declaration!.Value.GetProperty("requiredChecks").EnumerateArray(), check => check.GetString() == "security");
        Assert.Contains(preview.BasisDifferences, difference => difference.Contains(head.Id, StringComparison.Ordinal)
            && difference.Contains("export", StringComparison.OrdinalIgnoreCase));
        Assert.Single(service.Session.Load().OfType("migration"));
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        var (_, refusal) = service.Upgrade(apply with { ConfirmCheckedChangeInventory = preview.Confirmation });
        Assert.Null(refusal);
        RecordEnvelope request = Assert.Single(service.Session.Load().OfType("operator-request"));
        Assert.Contains($"product:{head.Id}:{head.ComputedHash}", request.Body.GetRawText(), StringComparison.Ordinal);
        WriteOutcome conversion = service.NewRecord(new("product", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(Converted(head)), Supersedes: head.Id));
        Assert.True(conversion.Ok, WriteRefusal(conversion));
        EstateModel recovered = service.Session.Load();
        Assert.False(recovered.Findings.HasErrors, string.Join('\n', recovered.Findings));
        Assert.Contains(Assert.Single(recovered.Current("product")).Body.GetProperty("changes").GetProperty("repositories")[0]
            .GetProperty("requiredChecks").EnumerateArray(), check => check.GetString() == "security");
    }

    [Fact]
    public void RecoveryShowsWhenTheCleanCommitAndHeldRevisionHaveDifferentBytes()
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        RecordEnvelope head = Declare(f, out _);
        f.Publish("0.9.7");
        string path = Path.Combine(f.Estate.Root, head.ExpectedPath);
        byte[] held = File.ReadAllBytes(path);
        JsonObject basisBody = JsonNode.Parse(head.Body.GetRawText())!.AsObject();
        basisBody["changes"]!["requiredChecks"] = new JsonArray("check", "basis-only");
        AuthoredRecord different = RecordAuthor.Create(new RecordDraft("product", head.By,
            JsonSerializer.SerializeToElement(basisBody), head.Subject, head.Supersedes, head.AtTime, head.Id, head.Format));
        File.WriteAllBytes(path, different.Bytes);
        Git(f.Estate.Root, "init", "--initial-branch=main");
        CommitEstate(f, "Version holding different product bytes");
        string commit = Git(f.Estate.Root, "rev-parse", "HEAD");
        var (migration, _) = MovePinAs095(f, signer, commit, clean: true);
        CommitInstalledManifest(f);
        File.WriteAllBytes(path, held);

        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        service.Providers.Register(new GitCommandAdapter());
        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        var preview = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        Assert.Contains(preview.BasisDifferences, difference => difference.Contains(head.Id, StringComparison.Ordinal)
            && difference.Contains(different.Envelope.ComputedHash, StringComparison.Ordinal)
            && difference.Contains(head.ComputedHash, StringComparison.Ordinal));
        Assert.Equal(head.ComputedHash, Assert.Single(preview.Products).Hash);
        var (_, refusal) = service.Upgrade(apply with { ConfirmCheckedChangeInventory = preview.Confirmation });
        Assert.Null(refusal);
        RecordEnvelope recovered = Assert.Single(service.Session.Load().OfType("migration"), record => record.Id != migration.Id);
        Assert.Contains($"product:{head.Id}:{head.ComputedHash}", recovered.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(different.Envelope.ComputedHash, recovered.Body.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACloneWithoutThePriorMachineCanRecoverOnlyAfterReviewAndAnAdmittedDeviceSigns(bool hasDeclaration)
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        RecordEnvelope product = hasDeclaration ? Declare(f, out _) : f.Releases.Product;
        f.Publish("0.9.7");
        Git(f.Estate.Root, "init", "--initial-branch=main");
        CommitEstate(f, "Before the old command line moves the pin");
        var (migration, _) = MovePinAs095(f, signer, Git(f.Estate.Root, "rev-parse", "HEAD"), clean: true);

        string copy = Directory.CreateTempSubdirectory("checked-change-recovery-").FullName;
        try
        {
            foreach (string source in Directory.EnumerateFiles(Path.Combine(f.Estate.Root, EstateLayout.RecordsDirectory), "*.json", SearchOption.AllDirectories)
                .Append(f.ManifestPath))
            {
                string destination = Path.Combine(copy, Path.GetRelativePath(f.Estate.Root, source));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination);
            }

            using EstateService service = EstateService.OpenForUpgrade(copy);
            var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
            var preview = RecoveryPreview(service, apply).CheckedChangeRecovery!;
            Assert.Contains(preview.BasisDifferences, difference => difference.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(product.Id, Assert.Single(preview.Products).Revision);
            Assert.NotNull(service.Upgrade(apply).Problem);
            Assert.NotNull(service.Upgrade(apply with { ConfirmCheckedChangeInventory = migration.ComputedHash }).Problem);
            apply = apply with { ConfirmCheckedChangeInventory = preview.Confirmation };
            service.KeyStores = [];
            Assert.NotNull(service.Upgrade(apply).Problem);
            Assert.Single(service.Session.Load().OfType("migration"));
            Assert.Empty(service.Session.Load().OfType("operator-request"));

            service.KeyStores = [new FileKeyStore(VericairnHome.Path())];
            var (_, refusal) = service.Upgrade(apply);
            Assert.Null(refusal);
            EstateModel recovered = service.Session.Load();
            Assert.False(recovered.Findings.HasErrors, string.Join('\n', recovered.Findings));
            Assert.True(SignatureChecks.IsAuthentic(recovered, Assert.Single(recovered.OfType("migration"), record => record.Id != migration.Id)));
            if (hasDeclaration)
                Assert.True(SignatureChecks.IsAuthentic(recovered, Assert.Single(recovered.OfType("operator-request"))));
            else
                Assert.Empty(recovered.OfType("operator-request"));
        }
        finally
        {
            TestDirectoryCleanup.Delete(copy);
        }
    }

    [Fact]
    public void TheRootOperatorResolvesSharedLegacyDeclarationsInTheSignedRecovery()
    {
        TestPrerequisites.RequireGit();
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        f.Estate.AdmitFileSigner(f.Estate.BuilderId, signer);
        RecordEnvelope keeper = Declare(f, out RecordEnvelope repository);
        RecordEnvelope alias = f.Estate.Add("resource", f.Estate.OperatorId, repository.Body.GetRawText());
        JsonObject secondBody = JsonNode.Parse(keeper.Body.GetRawText())!.AsObject();
        secondBody["name"] = "Another product";
        secondBody["slug"] = "another-product";
        secondBody["changes"]!["repository"] = alias.Id;
        RecordEnvelope duplicate = f.Estate.Add("product", f.Estate.OperatorId, secondBody.ToJsonString());
        f.Publish("0.9.7");
        Git(f.Estate.Root, "init", "--initial-branch=main");
        CommitEstate(f, "0.9.5 permits shared legacy declarations");
        var (migration, _) = MovePinAs095(f, signer, Git(f.Estate.Root, "rev-parse", "HEAD"), clean: true);
        CommitInstalledManifest(f);

        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        service.Providers.Register(new GitCommandAdapter());
        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        var conflict = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        string shared = Assert.Single(conflict.Conflicts);
        Assert.Contains("Example/widget", shared, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(EstateModel.BodyString(keeper, "name")!, shared, StringComparison.Ordinal);
        Assert.Contains("Another product", shared, StringComparison.Ordinal);
        Assert.Contains(keeper.Id, shared, StringComparison.Ordinal);
        Assert.Contains(duplicate.Id, shared, StringComparison.Ordinal);
        Assert.Equal("product.changes-repository", service.Upgrade(apply with { ConfirmCheckedChangeInventory = conflict.Confirmation }).Problem?.Code);

        Assert.True(secondBody.Remove("changes"));
        var direct = new NewRecordRequest("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(secondBody), Supersedes: duplicate.Id);
        Assert.Equal("product.changes-conversion", service.NewRecord(direct).Problem?.Code);
        apply = apply with { RemoveCheckedChangeDeclarations = [duplicate.Id] };
        var resolved = RecoveryPreview(service, apply).CheckedChangeRecovery!;
        Assert.Empty(resolved.Conflicts);
        Assert.Contains(resolved.Products, row => row.Revision == duplicate.Id && row.Disposition == "remove-declaration");
        Assert.NotNull(service.Upgrade(apply with { ConfirmCheckedChangeInventory = conflict.Confirmation }).Problem);
        apply = apply with { ConfirmCheckedChangeInventory = resolved.Confirmation };
        Assert.NotNull(service.Upgrade(apply with { By = f.Estate.BuilderId }).Problem);
        Assert.Single(service.Session.Load().OfType("migration"));
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        service.BeforeStoringTogether = authored =>
        {
            if (authored.Envelope.Type == "migration") throw new IOException("The inventory write stopped after the signed revision.");
        };
        Assert.NotNull(service.Upgrade(apply).Problem);
        EstateModel interrupted = service.Session.Load();
        RecordEnvelope storedResolution = Assert.Single(interrupted.OfType("product"), revision => revision.Supersedes == duplicate.Id);
        Assert.Equal(migration.Reference, storedResolution.Subject);
        Assert.True(SignatureChecks.IsAuthentic(interrupted, storedResolution));
        Assert.Equal(migration.Id, CheckedChangeUpgrade.MissingInventoryMigration(interrupted)?.Id);
        Assert.Empty(interrupted.OfType("operator-request"));
        Assert.Single(BatchJournal.All(service.Session).Journals);
        Assert.Equal("product.changes-conversion", service.NewRecord(direct).Problem?.Code);
        service.BeforeStoringTogether = null;

        var (_, refusal) = service.Upgrade(apply);
        Assert.Null(refusal);
        Assert.Empty(BatchJournal.All(service.Session).Journals);
        EstateModel recovered = service.Session.Load();
        Assert.False(recovered.Findings.HasErrors, string.Join('\n', recovered.Findings));
        RecordEnvelope resolution = Assert.Single(recovered.Current("product"), revision => revision.Supersedes == duplicate.Id);
        Assert.Equal(storedResolution.Id, resolution.Id);
        Assert.Equal(f.Estate.OperatorId, resolution.By);
        Assert.True(SignatureChecks.IsAuthentic(recovered, resolution));
        Assert.True(JsonNode.DeepEquals(secondBody, JsonNode.Parse(resolution.Body.GetRawText())));
        RecordEnvelope inventory = Assert.Single(recovered.OfType("migration"), record => record.Id != migration.Id);
        Assert.True(SignatureChecks.IsAuthentic(recovered, inventory));
        RecordEnvelope request = Assert.Single(recovered.OfType("operator-request"));
        Assert.Contains($"product:{keeper.Id}:{keeper.ComputedHash}", request.Body.GetRawText(), StringComparison.Ordinal);
        Assert.True(SignatureChecks.IsAuthentic(recovered, request));

        WriteOutcome conversion = service.NewRecord(new("product", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(Converted(keeper)), Supersedes: keeper.Id));
        Assert.True(conversion.Ok, WriteRefusal(conversion));
        Assert.False(service.Session.Load().Findings.HasErrors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALocalEngineeringMigrationCannotReplaceThePinMoveOrItsRecovery(bool recoveredFirst)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        StoreSigner signer = f.Estate.AdmitFileSigner();
        f.Estate.AdmitFileSigner(f.Estate.BuilderId, signer);
        RecordEnvelope decision = f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Local engineering","statement":"Grant local engineering.","summary":"Test grant.","synthesis":"A bounded grant.","effects":["Engineer locally."],"affects":[],"decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """);
        f.Estate.Add("authority", f.Estate.OperatorId, $$"""
            {"grantee":"{{f.Estate.BuilderId}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{decision.Id}}"}
            """, signer: signer);
        RecordEnvelope product = Declare(f, out _);
        f.Publish("0.9.7");
        var (migration, _) = MovePinAs095(f, signer, commit: null, clean: false);
        using EstateService service = EstateService.Open(f.Estate.Root);
        var apply = new UpgradeRequest("0.9.7", f.Estate.OperatorId, false);
        if (recoveredFirst)
        {
            string confirmation = RecoveryPreview(service, apply).CheckedChangeRecovery!.Confirmation;
            Assert.Null(service.Upgrade(apply with { ConfirmCheckedChangeInventory = confirmation }).Problem);
        }
        EstateModel before = service.Session.Load();
        Assert.True(before.HasScope(f.Estate.BuilderId, "local-engineering"));
        JsonObject invalid = JsonNode.Parse(migration.Body.GetRawText())!.AsObject();
        Assert.False(service.NewRecord(new("migration", f.Estate.BuilderId, JsonSerializer.SerializeToElement(invalid))).Ok);
        invalid["changes"] = new JsonArray("Checked-change product inventory",
            $"Product before checked-change conversion: product:{product.Id}:{product.ComputedHash}");
        Assert.False(service.NewRecord(new("migration", f.Estate.BuilderId, JsonSerializer.SerializeToElement(invalid))).Ok);
        EstateModel after = service.Session.Load();
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
        Assert.Equal(before.OfType("migration").Select(record => record.Id), after.OfType("migration").Select(record => record.Id));
        Assert.Equal(recoveredFirst ? null : migration.Id, CheckedChangeUpgrade.MissingInventoryMigration(after)?.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OperatorReconciliationWithdrawsA095RevisionThatArrivesFromAnotherMachine(bool beforeConversion)
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5");
        var operatorSigner = f.Estate.AdmitFileSigner();
        var builderSigner = f.Estate.AdmitFileSigner(f.Estate.BuilderId, operatorSigner);
        RecordEnvelope legacy = Declare(f, out _);
        f.Publish("0.9.7");
        AuthoredRecord stray = StrayRevision(f, legacy, builderSigner, f.Estate.Clock.AddSeconds(1));

        using EstateService service = EstateService.Open(f.Estate.Root);
        Assert.Null(service.Upgrade(new("0.9.7", f.Estate.OperatorId, false)).Problem);
        if (beforeConversion) RecordAuthor.Write(f.Estate.Root, stray);
        WriteOutcome signed = service.NewRecord(new("product", f.Estate.OperatorId, JsonSerializer.SerializeToElement(Converted(legacy)),
            Supersedes: legacy.Id));
        Assert.True(signed.Written is not null, WriteRefusal(signed));
        EstateModel converted = service.Session.Load();
        RecordEnvelope kept = converted.ById[signed.Written.Id];
        Assert.True(SignatureChecks.IsAuthentic(converted, kept));

        if (!beforeConversion)
        {
            Assert.False(converted.Findings.HasErrors, string.Join('\n', converted.Findings));
            RecordAuthor.Write(f.Estate.Root, stray);
        }
        EstateModel divergent = service.Session.Load();
        Assert.True(SignatureChecks.IsAuthentic(divergent, stray.Envelope));
        Assert.Contains(divergent.Findings, finding => finding.Code == "product.changes-conversion"
            && finding.Location == stray.RelativePath);

        WriteOutcome reconciled = ReconcileStray(service, f, legacy, kept, stray.Envelope);
        Assert.True(reconciled.Ok, reconciled.Problem?.Message);
        EstateModel repaired = service.Session.Load();
        Assert.False(repaired.Findings.HasErrors, string.Join('\n', repaired.Findings));
        Assert.True(SignatureChecks.IsAuthentic(repaired, repaired.ById[reconciled.Written!.Id]));
        Assert.Equal(kept.Id, Assert.Single(repaired.Current("product")).Id);
        Assert.True(repaired.Counts(stray.Envelope));
        Assert.False(repaired.IsCurrent(stray.Envelope));
        Assert.Contains(stray.Envelope.Id, repaired.ById.Keys);
        WriteOutcome newChange = service.NewRecord(new("operation", f.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            action = "change-open",
            target = new { product = stray.Envelope.Id, productHash = stray.Envelope.ComputedHash },
        })));
        Assert.Equal("A withdrawn product revision cannot authorize a new checked change.", newChange.Problem?.Message);
    }

    private static string? WriteRefusal(WriteOutcome outcome) => outcome.Problem is { } problem
        ? string.Join('\n', new[] { problem.Message }.Concat(problem.Findings.Select(finding => $"{finding.Code} {finding.Location}: {finding.Message}")))
        : null;

    private static AuthoredRecord StrayRevision(EstateLineFixture fixture, RecordEnvelope legacy, IRecordSigner signer, DateTimeOffset at)
    {
        JsonObject edit = JsonNode.Parse(legacy.Body.GetRawText())!.AsObject();
        edit["summary"] = "A product edit from a machine still on 0.9.5.";
        return RecordAuthor.Create(new RecordDraft("product", fixture.Estate.BuilderId,
            JsonSerializer.SerializeToElement(edit), Supersedes: legacy.Id, At: at, Format: 3), signer);
    }

    private static WriteOutcome ReconcileStray(EstateService service, EstateLineFixture fixture, RecordEnvelope legacy, RecordEnvelope kept, RecordEnvelope stray) =>
        service.NewRecord(new("reconciliation", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(new
            {
                kept = kept.Id,
                withdrawn = new[] { stray.Id },
                note = "Keep the checked-change conversion and withdraw the revision from the old pin.",
            }), $"product:{legacy.Id}:{legacy.ComputedHash}"));

    [Fact]
    public void AVerifiedDependencyUsesItsMigrationAsTheRequestSubjectAndReportsTheReadabilityBoundary()
    {
        using var f = new EstateLineFixture();
        f.Follow(version: "0.9.5", repository: VerifiedRelease.Repository);
        f.Estate.AdmitFileSigner();
        Declare(f, out _);
        using var fixture = new PublishedReleaseFixture("0.9.7");
        using var client = new HttpClient(fixture);
        using EstateService service = EstateService.OpenForUpgrade(f.Estate.Root);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        service.Providers = new() { VericairnReleases = new GitHubReleaseSource(client) };

        (UpgradeResponse? preview, Problem? problem) = service.Upgrade(new("0.9.7", null, true));
        Assert.Null(problem);
        Assert.True(preview!.Return!.OneWay);
        Assert.Contains(preview.Return.Reasons, reason => reason.Contains("checked-change conversion request", StringComparison.Ordinal));
        Assert.Equal("one-way", service.Upgrade(new("0.9.7", f.Estate.OperatorId, false)).Problem?.Code);
        Assert.Equal("0.9.5", f.Estate.Load().Manifest!.Version);
        (UpgradeResponse? applied, Problem? refusal) = service.Upgrade(new("0.9.7", f.Estate.OperatorId, false) { OneWay = true });
        Assert.True(refusal is null, refusal?.Message);
        Assert.True(applied!.Applied);
        EstateModel moved = service.Session.Load();
        Assert.False(moved.Findings.HasErrors, string.Join('\n', moved.Findings));
        Assert.Equal("0.9.7", moved.Manifest!.Version);
        Assert.Equal(Assert.Single(moved.OfType("migration")).Reference, Assert.Single(moved.OfType("operator-request")).Subject);
    }

    private static RecordEnvelope Declare(EstateLineFixture f, out RecordEnvelope repository)
    {
        repository = f.Estate.Add("resource", f.Estate.OperatorId,
            """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""");
        JsonObject body = ReleaseLineFixture.ProductBody();
        body["changes"] = new JsonObject
        {
            ["provider"] = "memory-pull-requests", ["repository"] = repository.Id, ["target"] = "main",
            ["requiredChecks"] = new JsonArray("check"),
        };
        return f.Releases.ReviseProduct(body);
    }

    private static JsonObject Converted(RecordEnvelope product)
    {
        JsonObject body = JsonNode.Parse(product.Body.GetRawText())!.AsObject();
        JsonObject entry = body["changes"]!.DeepClone().AsObject();
        entry["key"] = "code";
        entry["role"] = "code";
        body["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
        return body;
    }

    private static JsonObject LegacyFields(JsonObject draft)
    {
        var legacy = draft.DeepClone().AsObject();
        legacy.Remove("key");
        legacy.Remove("role");
        return legacy;
    }

    private static UpgradeResponse RecoveryPreview(EstateService service, UpgradeRequest request)
    {
        var (preview, refusal) = service.Upgrade(request with { Check = true });
        Assert.True(refusal is null, refusal?.Message);
        Assert.NotNull(preview);
        Assert.False(preview.Applied);
        Assert.NotNull(preview.CheckedChangeRecovery);
        return preview;
    }

    private static void PopulateLiveStore(EstateLineFixture f)
    {
        using EstateService writable = EstateService.Open(f.Estate.Root);
        EstateModel model = writable.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
    }

    private static (RecordEnvelope Migration, RestorePoint Restore) MovePinAs095(EstateLineFixture f, StoreSigner signer,
        string? commit, bool clean, string? by = null)
    {
        EstateModel original = f.Estate.Load();
        Assert.False(original.Findings.HasErrors, string.Join('\n', original.Findings));
        UpgradePlan plan = EstateUpgrade.Plan(original, "0.9.7");
        RestorePoint restore;
        using (EstateService older = EstateService.OpenForUpgrade(f.Estate.Root))
        {
            older.Session.Load();
            restore = UpgradeReturns.Record(older.Session, plan.FromPin, plan.ToPin, commit, clean, f.Estate.Clock);
        }

        // The 0.9.5 writer copies local state only, with no estate-file inventory or saved manifest.
        string description = Path.Combine(restore.Directory, "restore-point.json");
        JsonObject metadata = JsonNode.Parse(File.ReadAllBytes(description))!.AsObject();
        if (metadata.Remove("estateFiles"))
        {
            metadata.Remove("estateFilesHash");
            File.WriteAllText(description, metadata.ToJsonString());
            Directory.Delete(Path.Combine(restore.Directory, "estate-files"), recursive: true);
            File.Delete(Path.Combine(restore.Directory, UpgradeReturns.EstatePathsFileName));
            restore = new(restore.Id, restore.CreatedAt, restore.Commit, restore.Clean, restore.Directory, restore.StateDirectory, restore.StateHash, restore.Files);
        }

        // The 0.9.5 writer moves the pin without adding checked-change product pins.
        string state = commit is not null
            ? $"estate commit {commit}{(clean ? "" : " with uncommitted changes beside it")} and this machine's local state"
            : $"this machine's local state{(restore.Files.Contains("live.db", StringComparer.Ordinal) ? ", its live store included" : "")}";
        JsonObject body = EstateUpgrade.MigrationBody(plan,
            [$"{EstateLayout.ManifestPath} pinned to {plan.ToPin} with the artifact hashes of release {plan.Release.Id}",
             $"restore point {restore.Id}: {state}, inventory {restore.StateHash}, kept on the machine that applied the upgrade; readability by {plan.FromPin}: Readable"]);
        RecordEnvelope migration = f.Estate.Add("migration", by ?? f.Estate.OperatorId, body.ToJsonString(), signer: signer);
        File.WriteAllBytes(f.ManifestPath, EstateUpgrade.ManifestAfter(original.Manifest!, plan));
        return (migration, restore);
    }

    private static void CommitEstate(EstateLineFixture fixture, string message)
    {
        Git(fixture.Estate.Root, "add", "--", "records", "estate");
        Git(fixture.Estate.Root, "commit", "-m", message);
    }

    // Recovery starts at the committed installed pin. Commit only the fixture's manifest so that the earlier restore basis and
    // unrelated working records still reproduce the inventory cases. The legacy fixture pin names no release observation.
    private static void CommitInstalledManifest(EstateLineFixture fixture)
    {
        Git(fixture.Estate.Root, "add", "--", EstateLayout.ManifestPath);
        Git(fixture.Estate.Root, "commit", "-m", "Commit the installed release pin");
    }

    private static string Git(string directory, params string[] arguments)
    {
        var command = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(directory, "unused-config");
        // Git can pack a repository's objects in the background after a commit, while an upgrade reads them.
        foreach (string value in new[]
        {
            "core.autocrlf=false", "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false", "maintenance.auto=false", "gc.auto=0",
        })
        {
            command.ArgumentList.Add("-c");
            command.ArgumentList.Add(value);
        }
        foreach (string argument in arguments) command.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(command, TestTiming.HangTimeout);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput.Trim();
    }
}
