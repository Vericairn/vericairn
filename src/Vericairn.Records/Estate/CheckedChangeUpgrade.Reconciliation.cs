// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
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

    private static HashSet<string> WithdrawnProductBranches(EstateModel model, RecordEnvelope? before, HashSet<string>? historical = null) =>
        ExpandWithdrawnBranches(model, ProductWithdrawals(model, before, historical).Select(withdrawal => withdrawal.Product.Id));

    internal static IEnumerable<(RecordEnvelope Product, RecordEnvelope Reconciliation)> ProductWithdrawals(
        EstateModel model, RecordEnvelope? before, HashSet<string>? historical = null)
    {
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
            foreach (string id in withdrawn) yield return (model.ById[id], reconciliation);
        }
    }

    internal static bool IsConversionReconciliation(EstateModel model, RecordEnvelope reconciliation, RecordEnvelope predecessor)
    {
        if (WasPinnedLegacyHead(model, predecessor)) return true;
        if (!ReadsList(model.Manifest?.Describe()) || OriginalInventoryMigration(model) is not { } original) return false;

        var protectedSuccessors = PinnedAncestors(model).Where(ancestor => ancestor.Predecessor == predecessor.Id && IsLegacy(ancestor.Head.Body))
            .Select(ancestor => ancestor.Kept).ToHashSet(StringComparer.Ordinal);
        if (protectedSuccessors.Count == 0) return false;

        // A reconciliation already reflected in the inventory remains ordinary history. A backdated reconciliation
        // that changes the pinned line or names a revision after the pin still needs conversion-repair authority.
        string kept = EstateModel.BodyString(reconciliation, "kept") ?? "";
        return !GoalRules.Before(reconciliation, original) || !protectedSuccessors.Contains(kept)
            || WithdrawnSuccessors(reconciliation).Any(id => protectedSuccessors.Contains(id)
                || model.ById.GetValueOrDefault(id) is { } withdrawn && !GoalRules.Before(withdrawn, original));
    }

    internal static string? ReconciliationProblem(EstateModel model, RecordEnvelope reconciliation, RecordEnvelope predecessor,
        IReadOnlyList<string>? withdrawn)
    {
        if (reconciliation.By != model.RootOperator || !model.HasRoleAt(reconciliation.By, Roles.Operator, reconciliation)
            || !GoalRules.IsPerson(model, reconciliation.By) || !SignatureChecks.IsAuthentic(model, reconciliation))
            return "Only the root operator can reconcile a checked-change conversion, with an admitted-device signature.";

        RecordEnvelope? kept = model.ById.GetValueOrDefault(EstateModel.BodyString(reconciliation, "kept") ?? "");
        if (reconciliation.Subject != predecessor.Reference || kept is not { Type: "product" } || kept.Supersedes != predecessor.Id
            || withdrawn?.Any(id => model.ById.GetValueOrDefault(id) is not { Type: "product" } product || product.Supersedes != predecessor.Id) == true)
            return "Keep the signed conversion or recovery removal and withdraw the other revisions of the pinned legacy product.";

        if (WasPinnedLegacyHead(model, predecessor) && ProductSettled(model, predecessor, kept)) return null;

        var forks = AncestorForks(model).Where(fork => fork.Ancestor.Predecessor == predecessor.Id && fork.Ancestor.Kept == kept.Id)
            .Where(fork => model.OfType("product").Any(revision => ProductSettled(model, fork.Ancestor.Head, revision)))
            .Select(fork => fork.Stray).ToHashSet(StringComparer.Ordinal);
        return withdrawn is not null && withdrawn.Count > 0 && withdrawn.All(forks.Contains) ? null
            : "Keep the branch holding the signed checked-change conversion or recovery removal and withdraw its stray successors.";
    }

    private static IEnumerable<string> WithdrawnSuccessors(RecordEnvelope reconciliation) =>
        reconciliation.Body.TryGetProperty("withdrawn", out JsonElement revisions) && revisions.ValueKind == JsonValueKind.Array
            ? revisions.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!) : [];

    // A checked-change reconciliation withdraws the stray's entire branch from currency and preserves its records for history.
    internal static (HashSet<string> Reconciliations, HashSet<string> Products) ReconciledProducts(EstateModel model)
    {
        HashSet<string> protectedReconciliations = new(StringComparer.Ordinal);
        if (!ReadsList(model.Manifest?.Describe())) return (protectedReconciliations, []);

        var valid = new List<(string Kept, string[] Withdrawn)>();
        foreach (RecordEnvelope reconciliation in model.OfType("reconciliation"))
        {
            if (reconciliation.Subject is not { Type: "product" } subject || model.ById.GetValueOrDefault(subject.Id) is not { } predecessor
                || !IsConversionReconciliation(model, reconciliation, predecessor)) continue;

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

            if (IsConversionOnLine(model, predecessor, listed, listedChain[index + 1])) return true;
        }
        return false;
    }

    private sealed record PinnedAncestor(RecordEnvelope Head, string Predecessor, string Kept);

    private static IEnumerable<PinnedAncestor> PinnedAncestors(EstateModel model, RecordEnvelope? waiting = null)
    {
        RecordEnvelope[] heads = waiting is null ? InventoryHeads(model) : RecoveryCandidates(model, waiting);
        foreach (RecordEnvelope head in heads)
        {
            IReadOnlyList<string> chain = model.Chain(head);
            for (int index = 0; index < chain.Count - 1; index++)
                yield return new(head, chain[index], chain[index + 1]);
        }
    }

    private static IEnumerable<(PinnedAncestor Ancestor, string Stray)> AncestorForks(EstateModel model, RecordEnvelope? waiting = null)
    {
        if (!ReadsList(model.Manifest?.Describe()) || (waiting ?? OriginalInventoryMigration(model)) is not { } original) yield break;

        PinnedAncestor[] ancestors = [.. PinnedAncestors(model, waiting)];
        var pinnedBranches = ancestors.Select(ancestor => ancestor.Kept).ToHashSet(StringComparer.Ordinal);
        var successors = model.OfType("product").ToLookup(product => product.Supersedes, StringComparer.Ordinal);
        foreach (PinnedAncestor ancestor in ancestors.Where(candidate => IsLegacy(candidate.Head.Body)))
        {
            foreach (RecordEnvelope child in successors[ancestor.Predecessor])
            {
                if (!pinnedBranches.Contains(child.Id) && !IsList(child.Body) && GoalRules.Before(original, child))
                    yield return (ancestor, child.Id);
            }
        }
    }

    internal static bool IsAncestorConversionForkPair(EstateModel model, RecordEnvelope legacy, RecordEnvelope retained)
    {
        if (!ReadsList(model.Manifest?.Describe())) return false;
        IReadOnlyList<string> legacyChain = model.Chain(legacy);
        IReadOnlyList<string> retainedChain = model.Chain(retained);
        foreach (var (ancestor, stray) in AncestorForks(model))
        {
            if (!legacyChain.Contains(stray, StringComparer.Ordinal)) continue;
            RecordEnvelope head = ancestor.Head;
            if (retained.Id == head.Id) return true;
            for (int index = 0; index < retainedChain.Count - 1; index++)
            {
                if (retainedChain[index] == head.Id && IsConversionOnLine(model, head, retained, retainedChain[index + 1])) return true;
            }
        }
        return false;
    }

    private static bool IsConversionOnLine(EstateModel model, RecordEnvelope head, RecordEnvelope retained, string successor)
    {
        if (model.ById.TryGetValue(successor, out RecordEnvelope? conversion)) return IsSignedConversion(model, head, conversion);

        // The draft has yet to pick up its signature. The store and reader check the signed form.
        return retained.Supersedes == head.Id && RevisionProblem(model, retained.By, head, retained.Body, [],
            request => GoalRules.Before(request, retained), record: null) is null;
    }

    internal static RecordEnvelope? ConversionRepairPredecessor(EstateModel model, RecordEnvelope record)
    {
        if (record.Type != "product" || model.ById.GetValueOrDefault(record.Supersedes ?? "") is not { } predecessor
            || !IsPinnedLegacyHead(model, predecessor) || !IsSignedConversion(model, predecessor, record)) return null;

        RecordEnvelope[] otherSuccessors = [.. model.OfType("product").Where(product => product.Supersedes == predecessor.Id && product.Id != record.Id)];
        if (otherSuccessors.Any(product => IsSignedConversion(model, predecessor, product))) return null;
        return otherSuccessors.Length > 0 || AncestorForks(model).Any(fork => fork.Ancestor.Head.Id == predecessor.Id
            && !model.IsWithdrawnProduct(model.ById[fork.Stray])) ? predecessor : null;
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
        var forks = AncestorForks(model, InventoryRecoveryCandidate(model)).Where(fork =>
            (predecessor is null || fork.Ancestor.Head.Id == predecessor.Id) && !model.IsWithdrawnProduct(model.ById[fork.Stray]));
        if (finding.Code == "reconcile.successors")
        {
            var atPredecessor = forks.Where(fork => fork.Ancestor.Predecessor == product.Id).ToArray();
            if (atPredecessor.Length == 0) return false;
            var repairable = atPredecessor.SelectMany(fork => new[] { fork.Ancestor.Kept, fork.Stray }).ToHashSet(StringComparer.Ordinal);
            return model.OfType("product").Where(candidate => candidate.Supersedes == product.Id && !model.IsWithdrawnProduct(candidate))
                .All(candidate => repairable.Contains(candidate.Id));
        }

        if (forks.Any(fork => chain.Contains(fork.Stray, StringComparer.Ordinal))) return true;

        for (int i = 0; i < chain.Count - 1; i++)
        {
            RecordEnvelope baseline = model.ById[chain[i]];
            if ((predecessor is null || baseline.Id == predecessor.Id) && WasPinnedLegacyHead(model, baseline))
                return !ProductSettled(model, baseline, model.ById[chain[i + 1]]);
        }

        return false;
    }
}
