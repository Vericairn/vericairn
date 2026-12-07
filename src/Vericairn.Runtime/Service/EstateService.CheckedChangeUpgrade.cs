// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static Problem? RefuseCheckedChangeRevision(EstateModel model, RecordDraft draft)
    {
        if (draft.Type == "product" && CheckedChangeUpgrade.RefuseWrite(model, draft.By, draft.Body, draft.Supersedes) is string reason)
            return CheckedChangeConversionProblem(reason);
        if (draft.Type == "operation" && ChangeOperationRules.IsChangeAction(ChangeText(draft.Body, "action"))
            && CheckedChangeUpgrade.MissingInventoryMigration(model) is not null)
            return CheckedChangeConversionProblem(CheckedChangeUpgrade.InventoryRequired);
        if (draft.Type == "operator-request" && ChangeText(draft.Body, "destination") == CheckedChangeUpgrade.Destination
            && CheckedChangeUpgrade.MissingInventoryMigration(model) is not null)
            return CheckedChangeConversionProblem(CheckedChangeUpgrade.InventoryRequired);
        return null;
    }

    private static Problem CheckedChangeConversionProblem(string reason) =>
        new(CheckedChangeUpgrade.RefusalCode, reason, [new("error", CheckedChangeUpgrade.RefusalCode, "product", reason)]);

    private static RecordEnvelope[] MissingConversionRequests(EstateModel model) => [.. CheckedChangeUpgrade.PendingConversions(model)
        .Where(product => !CheckedChangeUpgrade.Requests(model, product))];

    // The request is a separate write after the manifest moves. Reapplying the installed target can finish an interrupted write.
    private Problem? RecordConversionRequests(string? by, string expectedPin, RecordEnvelope migration)
    {
        if (!CheckedChangeUpgrade.ReadsList(expectedPin)) return null;

        return UnderWriteLock<Problem?>(() =>
        {
            EstateModel model = session.Load();
            AuthoredRecord? recovered = null;
            if (CheckedChangeUpgrade.MissingInventoryMigration(model) is { } original)
            {
                if (!SignatureChecks.IsAuthentic(model, original))
                    return new("refused", "The migration that moved the pin requires an admitted-device signature before its product inventory can be recovered.", []);
                if (by != model.RootOperator || by is null || !model.HasRole(by, Roles.Operator))
                    return new("refused", "Rerun the upgrade as the root operator to sign the missing checked-change product inventory.", []);
                IReadOnlyList<RecordFile>? basis = CheckedChangeInventoryBasis(original);
                if (basis is null)
                    return new("refused", "The migration's pre-upgrade product records are unavailable. Rerun on a clone holding its pre-upgrade commit or on the machine holding its verified live-store export. The estate and its pin stay readable while checked changes wait.", []);

                var productsFromBasis = new List<RecordEnvelope>();
                var findings = new FindingList();
                foreach (RecordFile file in basis.Where(file => file.Path.StartsWith("records/product/", StringComparison.Ordinal)))
                {
                    RecordEnvelope? product = RecordParser.Parse(file.Bytes, file.Path, findings);
                    if (product is null || product.Type != "product" || product.ExpectedPath != file.Path
                        || model.ById.GetValueOrDefault(product.Id) is not { } held || held.ComputedHash != product.ComputedHash)
                        return new("refused", "The estate does not hold the exact pre-upgrade product records. Recover those revisions and rerun the upgrade.", []);
                    if (model.Counts(held)) productsFromBasis.Add(held);
                }
                if (findings.HasErrors)
                    return new("refused", "The pre-upgrade product records could not be verified. Recover those revisions and rerun the upgrade.", []);

                var inventory = new RecordDraft("migration", by, CheckedChangeUpgrade.RecoveryBody(original, productsFromBasis),
                    original.Subject, Format: original.Format);
                (recovered, Problem? refusal) = AuthorLocked(inventory, model);
                if (recovered is null) return refusal;
                if (recovered.Envelope.Signatures.Count == 0)
                    return new("refused", "The recovered checked-change product inventory requires the root operator's admitted-device signature.", []);
                model = LoadWith([recovered]);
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
            List<AuthoredRecord> records = recovered is null ? [] : [recovered];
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
                "Prepare checked-change conversion for the operator.", null, null, null, permitCheckedChangeForks: true);
            return written.Count == records.Count ? problem : new("reconcile-required",
                "The estate pin moved. Finish preparing the checked-change conversion by resolving the reported problem and rerunning the upgrade. " + Describe(problem), problem?.Findings ?? []);
        }, conflict => conflict);
    }
}
