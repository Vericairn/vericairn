// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string CheckedChangeRecoveryBatch = "Recover checked-change inventory for the operator.";

    private static Problem? RefuseCheckedChangeRevision(EstateModel model, RecordDraft draft, bool permitCheckedChangeInventory = false)
    {
        if (draft.Type == "migration" && !permitCheckedChangeInventory && CheckedChangeUpgrade.IsInventoryMigrationDraft(draft.Body))
            return CheckedChangeConversionProblem("Use estate upgrade to move the pin or to sign its checked-change inventory recovery.");
        if (draft.Type == "product" && !(permitCheckedChangeInventory && IsRecoveryRemovalDraft(model, draft))
            && CheckedChangeUpgrade.RefuseWrite(model, draft.By, draft.Body, draft.Supersedes) is string reason)
            return CheckedChangeConversionProblem(reason);
        if (draft.Type == "operation" && ChangeOperationRules.IsChangeAction(ChangeText(draft.Body, "action")))
        {
            if (CheckedChangeUpgrade.InventoryRecoveryCandidate(model) is not null)
                return CheckedChangeConversionProblem(CheckedChangeUpgrade.InventoryRequired);
            if (draft.Supersedes is null && draft.Body.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object
                && model.ById.GetValueOrDefault(ChangeText(target, "product") ?? "") is { Type: "product" } product
                && (!model.Counts(product) || model.IsWithdrawnProduct(product))
                && !ObservesExistingCheckedChange(model, draft, target, product))
                return CheckedChangeConversionProblem("A withdrawn product revision cannot authorize a new checked change.");
        }
        if (draft.Type == "operator-request" && ChangeText(draft.Body, "destination") == CheckedChangeUpgrade.Destination
            && CheckedChangeUpgrade.InventoryRecoveryCandidate(model) is not null)
            return CheckedChangeConversionProblem(CheckedChangeUpgrade.InventoryRequired);
        if (draft.Type == "reconciliation" && draft.Subject is { Type: "product" }
            && CheckedChangeUpgrade.InventoryRecoveryCandidate(model) is not null)
            return CheckedChangeConversionProblem(CheckedChangeUpgrade.InventoryRequired);
        return null;
    }

    private static bool ObservesExistingCheckedChange(EstateModel model, RecordDraft draft, JsonElement target, RecordEnvelope product) =>
        ChangeText(draft.Body, "action") == "change-observe" && draft.Subject is { Type: "operation" } subject
        && subject.Id == ChangeText(target, "operation") && model.ById.GetValueOrDefault(subject.Id) is { Type: "operation" } observed
        && ChangeOperationRules.IsChange(observed) && EstateModel.BodyString(observed, "action") != "change-observe"
        && observed.Body.TryGetProperty("target", out JsonElement pinned) && pinned.ValueKind == JsonValueKind.Object
        && ChangeText(pinned, "product") == product.Id && ChangeText(pinned, "productHash") == product.ComputedHash;

    private static bool IsRecoveryRemovalDraft(EstateModel model, RecordDraft draft) =>
        CheckedChangeUpgrade.InventoryRecoveryCandidate(model) is { } original
        && model.ById.GetValueOrDefault(draft.Supersedes ?? "") is { Type: "product" } head
        && CheckedChangeUpgrade.IsRecoveryRemovalDraft(model, original, head, draft.By, draft.Subject, draft.Body);

    private static Problem CheckedChangeConversionProblem(string reason) =>
        new(CheckedChangeUpgrade.RefusalCode, reason, [new("error", CheckedChangeUpgrade.RefusalCode, "product", reason)]);

    private static RecordEnvelope[] MissingConversionRequests(EstateModel model) => [.. CheckedChangeUpgrade.PendingConversions(model)
        .Where(product => !CheckedChangeUpgrade.Requests(model, product))];

    private static string ProductName(RecordEnvelope product) => EstateModel.BodyString(product, "name") ?? product.Id;

    private (CheckedChangeRecoveryPlan? Plan, RecordEnvelope[] Heads, Problem? Problem) PlanCheckedChangeRecovery(
        EstateModel model, RecordEnvelope original, UpgradeRequest request, bool compareBases)
    {
        RecordEnvelope[] suggested = [.. CheckedChangeUpgrade.RecoveryCandidates(model, original)];
        RecordEnvelope[] afterPin = [.. CheckedChangeUpgrade.HeldRecoveryHeads(model, original).Where(product => !GoalRules.Before(product, original))];
        var included = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in request.IncludeCheckedChangeHeads ?? [])
        {
            if (!afterPin.Any(head => head.Id == id) || request.ExcludeCheckedChangeHeads?.Contains(id, StringComparer.Ordinal) == true)
                return (null, [], CheckedChangeConversionProblem($"Revision {id} must be a held head listed after the migration and can only have one disposition."));
            included.UnionWith(model.Chain(model.ById[id]));
        }

        RecordEnvelope[] heads = included.Count == 0 ? suggested : CheckedChangeUpgrade.RecoveryCandidates(model, original, included: included);
        var exclusions = new HashSet<string>(StringComparer.Ordinal);
        var excluded = new List<RecordEnvelope>();
        var remaining = (request.ExcludeCheckedChangeHeads ?? []).ToHashSet(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            RecordEnvelope? late = heads.FirstOrDefault(head => remaining.Contains(head.Id));
            if (late?.Supersedes is null)
                return (null, [], CheckedChangeConversionProblem("Each excluded revision must be a proposed head with an earlier held revision in its product line."));
            remaining.Remove(late.Id);
            exclusions.Add(late.Id);
            excluded.Add(late);
            heads = CheckedChangeUpgrade.RecoveryCandidates(model, original, exclusions, included);
            if (!heads.Any(head => model.Chain(head)[0] == model.Chain(late)[0]))
                return (null, [], CheckedChangeConversionProblem($"Excluding {late.Id} would leave its product line without a held head."));
        }

        var removals = (request.RemoveCheckedChangeDeclarations ?? []).ToHashSet(StringComparer.Ordinal);
        var shared = model.CheckedRepositoryConflicts(heads).ToArray();
        foreach (string id in removals)
        {
            if (!heads.Any(product => product.Id == id && CheckedChangeUpgrade.IsLegacy(product.Body))
                || !shared.Any(conflict => conflict.Products.Any(product => product.Id == id)))
                return (null, [], CheckedChangeConversionProblem($"Revision {id} must be a held legacy head that shares its repository with another product in the proposal."));
        }

        string[] conflicts = [.. shared.Where(conflict => conflict.Products.Count(product => !removals.Contains(product.Id)) != 1)
            .Select(conflict => $"Repository '{conflict.Repository}' is declared for checked changes by "
                + string.Join(", ", conflict.Products.Select(product => $"'{ProductName(product)}' ({product.Id})"))
                + ". Use --remove-checked-change-declaration for each revision giving up its declaration, leaving one owner.")];
        var selected = heads.Select(head => head.Id).ToHashSet(StringComparer.Ordinal);
        RecordEnvelope[] displayed = [.. heads.Concat(excluded).Concat(afterPin).DistinctBy(product => product.Id)
            .OrderBy(ProductName, StringComparer.Ordinal).ThenBy(product => product.Id, StringComparer.Ordinal)];
        CheckedChangeRecoveryProduct[] products = [.. displayed
            .Select(product => new CheckedChangeRecoveryProduct(ProductName(product), product.Id, product.ComputedHash,
                product.Body.TryGetProperty("changes", out JsonElement changes) ? changes : null,
                exclusions.Contains(product.Id) ? "exclude" : !selected.Contains(product.Id) ? "after-pin" : removals.Contains(product.Id) ? "remove-declaration" : "keep"))];
        CheckedChangeRecoveryWithdrawal[] withdrawals = [.. CheckedChangeUpgrade.ProductWithdrawals(model, original)
            .OrderBy(withdrawal => withdrawal.Product.Id, StringComparer.Ordinal)
            .ThenBy(withdrawal => withdrawal.Reconciliation.Id, StringComparer.Ordinal)
            .Select(withdrawal => new CheckedChangeRecoveryWithdrawal(ProductName(withdrawal.Product), withdrawal.Product.Id,
                withdrawal.Product.ComputedHash, withdrawal.Reconciliation.Id, withdrawal.Reconciliation.ComputedHash,
                withdrawal.Reconciliation.By, withdrawal.Reconciliation.At))];
        string confirmation = ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            original = original.Reference,
            products = products.Select(product => new { product.Revision, product.Hash, product.Disposition }),
            withdrawals,
        })));
        return (new CheckedChangeRecoveryPlan(confirmation, products,
            compareBases ? CheckedChangeBasisDifferences(model, original, displayed) : [], conflicts) { Withdrawals = withdrawals }, heads, null);
    }

    // The request is a separate write after the manifest moves. Reapplying the installed target can finish an interrupted write.
    private Problem? RecordConversionRequests(UpgradeRequest upgrade, string expectedPin, RecordEnvelope migration)
    {
        if (!CheckedChangeUpgrade.ReadsList(expectedPin)) return null;

        return UnderWriteLock<Problem?>(() =>
        {
            EstateModel model = session.Load();
            AuthoredRecord? recovered = null;
            var records = new List<AuthoredRecord>();
            Func<EstateModel, Problem?>? precondition = null;
            string? by = upgrade.By;
            if (CheckedChangeUpgrade.InventoryRecoveryCandidate(model) is { } original)
            {
                if (!SignatureChecks.IsAuthentic(model, original))
                    return new("refused", "The migration that moved the pin requires an admitted-device signature before its product inventory can be recovered.", []);
                if (by != model.RootOperator || by is null || !model.HasRole(by, Roles.Operator) || !GoalRules.IsPerson(model, by))
                    return new("refused", "Rerun the upgrade as the root operator to sign the missing checked-change product inventory.", []);
                var (plan, heads, planningProblem) = PlanCheckedChangeRecovery(model, original, upgrade, compareBases: false);
                if (plan is null) return planningProblem;
                if (plan.Conflicts.Count > 0)
                {
                    return new(ProductChanges.RepositoryCode, string.Join(" ", plan.Conflicts),
                        [.. plan.Conflicts.Select(message => new FindingDto("error", ProductChanges.RepositoryCode, "product.changes", message))]);
                }
                if (upgrade.ConfirmCheckedChangeInventory != plan.Confirmation)
                    return CheckedChangeConversionProblem("Review the held checked-change inventory with estate upgrade --check, then rerun with the reviewed --confirm-checked-change-inventory digest and the same choices.");

                var removals = new List<RecordEnvelope>();
                var removeIds = (upgrade.RemoveCheckedChangeDeclarations ?? []).ToHashSet(StringComparer.Ordinal);
                foreach (RecordEnvelope head in heads.Where(product => removeIds.Contains(product.Id)))
                {
                    RecordEnvelope? prepared = model.OfType("product").FirstOrDefault(product => CheckedChangeUpgrade.IsSignedRecoveryRemoval(model, original, head, product));
                    if (prepared is null)
                    {
                        var removal = new RecordDraft("product", by, CheckedChangeUpgrade.WithoutDeclaration(head), original.Reference, head.Id);
                        (AuthoredRecord? signed, Problem? removalProblem) = AuthorLocked(removal, model, permitCheckedChangeInventory: true);
                        if (signed is null) return removalProblem;
                        if (signed.Envelope.Signatures.Count == 0) return RecoverySignatureRequired();
                        records.Add(signed);
                        prepared = signed.Envelope;
                    }
                    removals.Add(prepared);
                }

                var inventory = new RecordDraft("migration", by, CheckedChangeUpgrade.RecoveryBody(original, heads, removals),
                    original.Subject, Format: original.Format);
                (recovered, Problem? refusal) = AuthorLocked(inventory, model, permitCheckedChangeInventory: true);
                if (recovered is null) return refusal;
                if (recovered.Envelope.Signatures.Count == 0)
                    return RecoverySignatureRequired();
                records.Add(recovered);
                model = LoadWith(records);
                precondition = current => CheckedChangeUpgrade.InventoryRecoveryCandidate(current)?.Reference == original.Reference
                    && PlanCheckedChangeRecovery(current, original, upgrade, compareBases: false).Plan?.Confirmation == plan.Confirmation
                        ? null : CheckedChangeConversionProblem("The held inventory changed. Review the new proposal with estate upgrade --check before signing it.");
            }

            RecordEnvelope[] products = MissingConversionRequests(model);
            if (recovered is null && products.Length == 0) return null;
            if (model.Manifest?.Describe() != expectedPin || model.RootOperator is not string operatorId
                || model.Findings.Any(finding => finding.Severity == Severity.Error && !CheckedChangeUpgrade.IsConversionForkFinding(model, finding)))
                return new("refused", "The installed pin and a valid estate with a root operator are required to prepare the checked-change conversion request.", []);

            migration = CheckedChangeUpgrade.InventoryMigration(model) ?? migration;
            if (by != migration.By)
                return new("refused", $"Rerun the upgrade as migration author {migration.By} to prepare the checked-change conversion request.", []);

            RecordReference subject = CheckedChangeUpgrade.Subject(model, migration);
            foreach (RecordEnvelope product in products)
            {
                var draft = new RecordDraft("operator-request", migration.By, CheckedChangeUpgrade.RequestBody(operatorId, migration, product), subject, Format: 3);
                (AuthoredRecord? request, Problem? refusal) = AuthorLocked(draft, model);
                if (request is null) return refusal;
                if (request.Envelope.Signatures.Count == 0)
                    return new("refused", $"The conversion request requires an admitted-device signature from migration author {migration.By}. Rerun the upgrade on a machine that holds one of that author's admitted device keys.", []);
                records.Add(request);
            }

            (IReadOnlyList<RecordWritten> written, Problem? problem) = StoreTogetherUnderLock(records,
                recovered is null ? "Prepare checked-change conversion for the operator." : CheckedChangeRecoveryBatch,
                null, precondition, null, permitCheckedChangeForks: true, permitCheckedChangeInventory: recovered is not null);
            if (problem is null && written.Count == records.Count)
            {
                EstateModel stored = session.Load();
                foreach (BatchJournal batch in BatchJournal.All(session).Journals.Where(batch => !batch.HasOutputs && RecoveryBatchCompleted(stored, batch)))
                    batch.Close();
            }
            return written.Count == records.Count ? problem : new("reconcile-required",
                "The estate pin moved. Finish preparing the checked-change conversion by resolving the reported problem and rerunning the upgrade. " + Describe(problem), problem?.Findings ?? []);
        }, conflict => conflict);
    }

    private static Problem RecoverySignatureRequired() => new("refused",
        "The recovered checked-change product inventory requires the root operator's admitted-device signature.", []);

    // A rerun may write new migration or request IDs after an interrupted batch. Its already written revisions must be the
    // ones carried by the accepted recovery, and all remaining declarations must have their requests.
    private static bool RecoveryBatchCompleted(EstateModel model, BatchJournal batch)
    {
        if (batch.Purpose != CheckedChangeRecoveryBatch || CheckedChangeUpgrade.InventoryMigration(model) is not { } inventory
            || inventory.Id == CheckedChangeUpgrade.OriginalInventoryMigration(model)?.Id || MissingConversionRequests(model).Length != 0) return false;

        return batch.Records.Select(entry => model.ById.GetValueOrDefault(entry.Id)).OfType<RecordEnvelope>().All(record => record.Type switch
        {
            "product" => CheckedChangeUpgrade.IsRecoveryRemovalRevision(model, record),
            "migration" => record.Id == inventory.Id,
            "operator-request" => CheckedChangeUpgrade.IsRequest(record),
            _ => false,
        });
    }
}
