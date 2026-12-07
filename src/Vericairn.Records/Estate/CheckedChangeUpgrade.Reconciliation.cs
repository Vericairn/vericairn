// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

internal static partial class CheckedChangeUpgrade
{
    internal const string ReconciliationCode = "reconciliation.changes-conversion";

    internal static string? ReconciliationProblem(EstateModel model, RecordEnvelope reconciliation, RecordEnvelope predecessor,
        IReadOnlyList<string>? withdrawn)
    {
        if (reconciliation.By != model.RootOperator || !model.HasRoleAt(reconciliation.By, Roles.Operator, reconciliation)
            || !GoalRules.IsPerson(model, reconciliation.By) || !SignatureChecks.IsAuthentic(model, reconciliation))
            return "Only the root operator can reconcile a checked-change conversion, with an admitted-device signature.";

        RecordEnvelope? kept = model.ById.GetValueOrDefault(EstateModel.BodyString(reconciliation, "kept") ?? "");
        if (reconciliation.Subject != predecessor.Reference || kept is not { Type: "product" } || kept.Supersedes != predecessor.Id || !IsSignedConversion(model, predecessor, kept)
            || withdrawn?.Any(id => model.ById.GetValueOrDefault(id) is not { Type: "product" } product || product.Supersedes != predecessor.Id) == true)
            return "Keep the signed checked-change conversion and withdraw the other revisions of the pinned legacy product.";

        return null;
    }

    // Generic reconciliation only changes currency. A conversion repair excludes the withdrawn branch from all product readings.
    internal static (HashSet<string> Reconciliations, HashSet<string> Products) ReconciledProducts(EstateModel model)
    {
        HashSet<string> protectedReconciliations = new(StringComparer.Ordinal);
        HashSet<string> withdrawnProducts = new(StringComparer.Ordinal);
        if (!ReadsList(model.Manifest?.Describe())) return (protectedReconciliations, withdrawnProducts);

        var valid = new List<(string Kept, string[] Withdrawn)>();
        foreach (RecordEnvelope reconciliation in model.OfType("reconciliation"))
        {
            if (reconciliation.Subject is not { Type: "product" } subject || model.ById.GetValueOrDefault(subject.Id) is not { } predecessor
                || !IsPinnedLegacyHead(model, predecessor)) continue;

            protectedReconciliations.Add(reconciliation.Id);
            if (EstateLoader.CheckStoredRecord(model, reconciliation).HasErrors) continue;
            string kept = EstateModel.BodyString(reconciliation, "kept")!;
            if (!model.Counts(model.ById[kept])) continue;

            string[] withdrawn = [.. reconciliation.Body.GetProperty("withdrawn").EnumerateArray().Select(item => item.GetString()!)];
            valid.Add((kept, withdrawn));
        }

        if (valid.Count == 0) return (protectedReconciliations, withdrawnProducts);

        HashSet<string> named = valid.SelectMany(item => item.Withdrawn).ToHashSet(StringComparer.Ordinal);
        ILookup<string?, RecordEnvelope> successors = model.OfType("product").ToLookup(product => product.Supersedes, StringComparer.Ordinal);
        var pending = new Queue<string>(valid.Where(item => !named.Contains(item.Kept)).SelectMany(item => item.Withdrawn));
        while (pending.TryDequeue(out string? id))
        {
            if (!withdrawnProducts.Add(id)) continue;
            foreach (RecordEnvelope successor in successors[id]) pending.Enqueue(successor.Id);
        }

        return (protectedReconciliations, withdrawnProducts);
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

        if (finding.Code == "reconcile.successors" && IsPinnedLegacyHead(model, product))
            return (predecessor is null || product.Id == predecessor.Id) && model.OfType("product").Any(candidate =>
                candidate.Supersedes == product.Id && !IsSignedConversion(model, product, candidate));

        IReadOnlyList<string> chain = model.Chain(product);
        for (int i = 0; i < chain.Count - 1; i++)
        {
            RecordEnvelope baseline = model.ById[chain[i]];
            if ((predecessor is null || baseline.Id == predecessor.Id) && IsPinnedLegacyHead(model, baseline))
                return !IsSignedConversion(model, baseline, model.ById[chain[i + 1]]);
        }

        return false;
    }
}
