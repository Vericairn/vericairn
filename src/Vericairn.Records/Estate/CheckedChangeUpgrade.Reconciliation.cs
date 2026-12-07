// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

internal static partial class CheckedChangeUpgrade
{
    internal const string ReconciliationCode = "reconciliation.changes-conversion";

    internal static HashSet<string> ProductsWithdrawnBeforeUpgrade(EstateModel model)
    {
        if (!ReadsList(model.Manifest?.Describe()) || OriginalInventoryMigration(model) is not { } original) return [];

        // A generic reconciliation of old forks can explain the ancestry the inventory selected. It cannot withdraw one of
        // those ancestors or settle revisions made from a pinned head, even if imported with earlier claimed times.
        HashSet<string>? historical = InventoryMigration(model) is { } inventory && HasInventory(inventory)
            ? PinnedProducts(model, inventory).SelectMany(model.Chain).ToHashSet(StringComparer.Ordinal) : null;
        return WithdrawnProductBranches(model, original, historical);
    }

    private static HashSet<string> WithdrawnProductBranches(EstateModel model, RecordEnvelope? before, HashSet<string>? historical = null)
    {
        var roots = new List<string>();
        foreach (RecordEnvelope reconciliation in model.OfType("reconciliation"))
        {
            if (reconciliation.Subject is not { Type: "product" } subject || before is not null && !GoalRules.Before(reconciliation, before)
                || model.ById.GetValueOrDefault(subject.Id) is not { Type: "product" } product
                || subject.Hash is not null && product.ComputedHash != subject.Hash) continue;

            // The ordinary reconciliation rules held at this cut, before the conversion reserved repair of a pinned head.
            var findings = new FindingList();
            ReconciliationType.ValidateBeforeCheckedChangeUpgrade(new ValidationContext(model, reconciliation, findings));
            if (findings.HasErrors) continue;

            string[] withdrawn = [.. reconciliation.Body.GetProperty("withdrawn").EnumerateArray().Select(item => item.GetString()!)];
            string kept = EstateModel.BodyString(reconciliation, "kept")!;
            if (before is not null && !withdrawn.Append(kept).All(id => GoalRules.Before(model.ById[id], before))) continue;
            if (historical is not null && (!historical.Contains(kept) || withdrawn.Any(historical.Contains))) continue;
            roots.AddRange(withdrawn);
        }

        return ExpandWithdrawnBranches(model, roots);
    }

    internal static string? ReconciliationProblem(EstateModel model, RecordEnvelope reconciliation, RecordEnvelope predecessor,
        IReadOnlyList<string>? withdrawn)
    {
        if (reconciliation.By != model.RootOperator || !model.HasRoleAt(reconciliation.By, Roles.Operator, reconciliation)
            || !GoalRules.IsPerson(model, reconciliation.By) || !SignatureChecks.IsAuthentic(model, reconciliation))
            return "Only the root operator can reconcile a checked-change conversion, with an admitted-device signature.";

        RecordEnvelope? kept = model.ById.GetValueOrDefault(EstateModel.BodyString(reconciliation, "kept") ?? "");
        if (reconciliation.Subject != predecessor.Reference || kept is not { Type: "product" } || !ProductSettled(model, predecessor, kept)
            || withdrawn?.Any(id => model.ById.GetValueOrDefault(id) is not { Type: "product" } product || product.Supersedes != predecessor.Id) == true)
            return "Keep the signed conversion or recovery removal and withdraw the other revisions of the pinned legacy product.";

        return null;
    }

    // Generic reconciliation only changes currency. A conversion repair excludes the withdrawn branch from all product readings.
    internal static (HashSet<string> Reconciliations, HashSet<string> Products) ReconciledProducts(EstateModel model)
    {
        HashSet<string> protectedReconciliations = new(StringComparer.Ordinal);
        if (!ReadsList(model.Manifest?.Describe())) return (protectedReconciliations, []);

        var valid = new List<(string Kept, string[] Withdrawn)>();
        foreach (RecordEnvelope reconciliation in model.OfType("reconciliation"))
        {
            if (reconciliation.Subject is not { Type: "product" } subject || model.ById.GetValueOrDefault(subject.Id) is not { } predecessor
                || !WasPinnedLegacyHead(model, predecessor)) continue;

            protectedReconciliations.Add(reconciliation.Id);
            if (EstateLoader.CheckStoredRecord(model, reconciliation).HasErrors) continue;
            string kept = EstateModel.BodyString(reconciliation, "kept")!;
            if (!model.Counts(model.ById[kept])) continue;

            string[] withdrawn = [.. reconciliation.Body.GetProperty("withdrawn").EnumerateArray().Select(item => item.GetString()!)];
            valid.Add((kept, withdrawn));
        }

        HashSet<string> named = valid.SelectMany(item => item.Withdrawn).ToHashSet(StringComparer.Ordinal);
        return (protectedReconciliations, ExpandWithdrawnBranches(model, valid.Where(item => !named.Contains(item.Kept)).SelectMany(item => item.Withdrawn)));
    }

    private static HashSet<string> ExpandWithdrawnBranches(EstateModel model, IEnumerable<string> roots)
    {
        var pending = new Queue<string>(roots);
        HashSet<string> withdrawnProducts = new(StringComparer.Ordinal);
        if (pending.Count == 0) return withdrawnProducts;

        ILookup<string?, RecordEnvelope> successors = model.OfType("product").ToLookup(product => product.Supersedes, StringComparer.Ordinal);
        while (pending.TryDequeue(out string? id))
        {
            if (!withdrawnProducts.Add(id)) continue;
            foreach (RecordEnvelope successor in successors[id]) pending.Enqueue(successor.Id);
        }

        return withdrawnProducts;
    }

    internal static bool IsConversionForkPair(EstateModel model, RecordEnvelope legacy, RecordEnvelope listed)
    {
        IReadOnlyList<string> legacyChain = model.Chain(legacy);
        IReadOnlyList<string> listedChain = model.Chain(listed);
        for (int index = 0; index < listedChain.Count - 1; index++)
        {
            RecordEnvelope predecessor = model.ById[listedChain[index]];
            if (!legacyChain.Contains(predecessor.Id, StringComparer.Ordinal) || !IsPinnedLegacyHead(model, predecessor)) continue;

            if (model.ById.TryGetValue(listedChain[index + 1], out RecordEnvelope? conversion))
            {
                if (IsSignedConversion(model, predecessor, conversion)) return true;
            }
            else if (listed.Supersedes == predecessor.Id && RevisionProblem(model, listed.By, predecessor, listed.Body, [],
                request => GoalRules.Before(request, listed), record: null) is null)
            {
                // The draft has yet to pick up its signature. The store and reader check the signed form.
                return true;
            }
        }
        return false;
    }

    internal static RecordEnvelope? ConversionRepairPredecessor(EstateModel model, RecordEnvelope record)
    {
        if (record.Type != "product" || model.ById.GetValueOrDefault(record.Supersedes ?? "") is not { } predecessor
            || !IsPinnedLegacyHead(model, predecessor) || !IsSignedConversion(model, predecessor, record)) return null;

        RecordEnvelope[] otherSuccessors = [.. model.OfType("product").Where(product => product.Supersedes == predecessor.Id && product.Id != record.Id)];
        return otherSuccessors.Length > 0 && !otherSuccessors.Any(product => IsSignedConversion(model, predecessor, product)) ? predecessor : null;
    }

    // A stray can arrive before the conversion. Permit only its fork findings while preparing the records needed to reconcile it.
    internal static bool IsConversionForkFinding(EstateModel model, Finding finding, RecordEnvelope? predecessor = null)
    {
        if (!ReadsList(model.Manifest?.Describe()) || finding.Code is not (RefusalCode or "reconcile.successors")) return false;
        RecordEnvelope? product = model.OfType("product").FirstOrDefault(candidate => candidate.ExpectedPath == finding.Location);
        if (product is null) return false;

        if (finding.Code == "reconcile.successors" && WasPinnedLegacyHead(model, product))
            return (predecessor is null || product.Id == predecessor.Id) && model.OfType("product").Any(candidate =>
                candidate.Supersedes == product.Id && !ProductSettled(model, product, candidate));

        IReadOnlyList<string> chain = model.Chain(product);
        for (int i = 0; i < chain.Count - 1; i++)
        {
            RecordEnvelope baseline = model.ById[chain[i]];
            if ((predecessor is null || baseline.Id == predecessor.Id) && WasPinnedLegacyHead(model, baseline))
                return !ProductSettled(model, baseline, model.ById[chain[i + 1]]);
        }

        return false;
    }
}
