// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public RunReconcileResponse RunReconcile(RunReconcileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = request.Settlements is null ? session.Read() : session.Load();
            string? by = request.By ?? Routing.RootOperator(model);
            ExposureOrigins initial = runAdmission.Origins(model);
            RunReconcileItem[] items = ReconcileItems(initial);
            if (request.Settlements is null) return new(by, items);
            string[] expected = [.. request.Settlements];
            if (Check(model, items) is Problem refused) return new(by, items, Problem: refused);
            if (items.Length == 0) return new(by, items);

            DateTimeOffset now = SessionNow();
            var draft = Fixed(new RecordDraft("observation", by!, JsonSerializer.SerializeToElement(new
            {
                kind = ObservationType.RunReconciliation,
                asOf = RecordParser.FormatTimestamp(now),
                summary = "Reconcile the listed reading runs after reviewing their terminal observations.",
                facts = new { settlements = expected },
                limitations = Array.Empty<string>(),
            }), model.CurrentEstate!.Reference), now);

            IRecordSigner? signer = ReconciliationSigner(model, draft, initial);
            if (signer is null)
                return new(by, items, Problem: new("run.reconcile-device",
                    "Reconcile from an admitted device of the person that verifies presence and is unlisted by every run in this batch. Nothing was written.", []));

            const string action = "run reconcile --settled";
            using IDisposable counted = SessionAction(action, [DescribeRecord(draft, model)],
                ExactSession(action, action + ":" + draft.Id, [draft], redatable: false));
            (AuthoredRecord? authored, Problem? authoringRefusal) = AuthorLocked(SessionDraft(draft), model, [signer]);
            if (authored is null) return new(by, items, Problem: authoringRefusal);
            var stored = StoreTogetherLocked([authored], "Reconcile settled reading runs.", null, current =>
            {
                ExposureOrigins origins = runAdmission.Origins(current);
                if (Check(current, ReconcileItems(origins)) is Problem changed) return changed;
                if (current.CurrentEstate?.Reference != draft.Subject)
                    return new("conflict", "The estate charter changed. Repeat the preview. Nothing was written.", []);
                if (!ExposureOrigins.SignedWithHumanPresence(current, authored.Envelope, device => ReportedPresence(current, device))
                    || items.Any(item => origins.ListsDevice(item.Run, signer.DeviceId)))
                    return new("run.reconcile-device", "The reconciliation device does not verify presence or is listed by a run. Nothing was written.", []);
                return null;
            });
            return new(by, items, stored.Written.SingleOrDefault(), stored.Problem);

            Problem? Check(EstateModel current, RunReconcileItem[] listed)
            {
                if (RequestDeviceRefusal(current) is Problem denied) return denied;
                if (by is null || current.CurrentPrincipal(by) is not { } person || EstateModel.BodyString(person, "kind") != "human")
                    return new("denied", "Only a person can reconcile settled reading runs.", []);
                if (requestDevice.Value is { Closed: false } requester && Standing(current, requester.Device)?.Principal != by)
                    return new("denied", "The requesting device can reconcile only for its own principal.", []);
                if (ActingRefusal.BeforeActing(current, "reconciling settled reading runs") is Problem invalid) return invalid;
                if (current.CurrentEstate is null || session.Manifest.RecordFormat < 3)
                    return new("refused", "Batch run reconciliation requires an estate at record format 3.", []);
                if (expected.Length != listed.Length || !expected.ToHashSet(StringComparer.Ordinal).SetEquals(listed.Select(item => item.Settlement)))
                    return new("conflict", "The settled runs changed or the request did not pin the complete preview. Review the current list. Nothing was written.", []);
                return null;
            }

            IRecordSigner? ReconciliationSigner(EstateModel current, RecordDraft record, ExposureOrigins origins)
            {
                IReadOnlyList<IDeviceKeyStore> stores = HeldKeyStores();
                foreach (RecordEnvelope device in current.Current("device").Where(device =>
                    EstateModel.BodyString(device, "principal") == by && EstateModel.BodyString(device, "purpose") != "run"
                    && SignatureChecks.IsAdmitted(current, device) && ReportedPresence(current, device) == "required"
                    && DeviceKeyStores.PresenceKinds.Contains(EstateModel.BodyString(device, "custody") ?? "")))
                {
                    string identity = current.Chain(device)[0];
                    if (items.Any(item => origins.ListsDevice(item.Run, identity))) continue;
                    IDeviceKeyStore? store = stores.FirstOrDefault(store => store.Has(identity));
                    if (store is null) continue;
                    var candidate = new StoreSigner(store, identity);
                    if (NeedsPresence(candidate, record, current)) return candidate;
                }
                return null;
            }
        }
    }

    private static RunReconcileItem[] ReconcileItems(ExposureOrigins origins) => [.. origins.SettledReadingRuns()
        .OrderBy(run => run.Id, StringComparer.Ordinal)
        .Select(run =>
        {
            JsonElement observed = RunExposure.Child(run.Latest.Body, "observed");
            return new RunReconcileItem(run.Id, run.Status, run.Latest.Reference.ToString(),
                RunExposure.Text(observed, "at"), RunExposure.Text(observed, "summary")) { ObservedBy = run.Latest.By };
        })];
}
