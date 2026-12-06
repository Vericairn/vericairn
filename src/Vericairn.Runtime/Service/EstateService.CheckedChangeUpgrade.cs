// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static Problem? RefuseCheckedChangeRevision(EstateModel model, RecordDraft draft) =>
        draft.Type == "product" && CheckedChangeUpgrade.RefuseWrite(model, draft.By, draft.Body, draft.Supersedes) is string reason
            ? CheckedChangeConversionProblem(reason) : null;

    private static Problem CheckedChangeConversionProblem(string reason) =>
        new(CheckedChangeUpgrade.RefusalCode, reason, [new("error", CheckedChangeUpgrade.RefusalCode, "product", reason)]);

    private static RecordEnvelope[] MissingConversionRequests(EstateModel model) => [.. model.Current("product")
        .Where(product => CheckedChangeUpgrade.IsLegacy(product.Body) && !CheckedChangeUpgrade.Requests(model, product))];

    // The request is a separate write after the manifest moves. Reapplying the installed target can finish an interrupted write.
    private Problem? RecordConversionRequests(string? by, string expectedPin, RecordEnvelope migration)
    {
        if (!CheckedChangeUpgrade.ReadsList(expectedPin)) return null;

        return UnderWriteLock<Problem?>(() =>
        {
            EstateModel model = session.Load();
            RecordEnvelope[] products = MissingConversionRequests(model);
            if (products.Length == 0) return null;
            if (model.Manifest?.Describe() != expectedPin || model.RootOperator is not string operatorId || model.Findings.HasErrors)
                return new("refused", "The installed pin and a valid estate with a root operator are required to prepare the checked-change conversion request.", []);
            if (by != migration.By)
                return new("refused", $"Rerun the upgrade as migration author {migration.By} to prepare the checked-change conversion request.", []);

            RecordReference subject = CheckedChangeUpgrade.Subject(model, migration);
            var requests = new List<AuthoredRecord>();
            foreach (RecordEnvelope product in products)
            {
                var draft = new RecordDraft("operator-request", migration.By, CheckedChangeUpgrade.RequestBody(operatorId, migration, product), subject, Format: 3);
                (AuthoredRecord? request, Problem? refusal) = AuthorLocked(draft, model);
                if (request is null) return refusal;
                if (request.Envelope.Signatures.Count == 0)
                    return new("refused", $"The conversion request requires an admitted-device signature from migration author {migration.By}. Rerun the upgrade on a machine that holds one of that author's admitted device keys.", []);
                requests.Add(request);
            }

            (IReadOnlyList<RecordWritten> written, Problem? problem) = StoreTogetherUnderLock(requests,
                "Prepare checked-change conversion for the operator.", null, null, null);
            return written.Count == requests.Count ? problem : new("reconcile-required",
                "The estate pin moved and checked changes still use the single form. Finish recording the conversion request by resolving the reported problem and rerunning the upgrade. " + Describe(problem), problem?.Findings ?? []);
        }, conflict => conflict);
    }
}
