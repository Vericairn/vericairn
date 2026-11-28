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
            var requester = requestDevice.Value is { Closed: false } device ? device : null;
            string? by = request.By ?? (requester is null ? Routing.RootOperator(model) : Standing(model, requester.Device)?.Principal);
            if (CheckReconciliationPerson(model, by) is Problem denied) return new(by, [], Problem: denied);

            ExposureOrigins origins = runAdmission.Origins(model);
            RunReconcileItem[] items = ReconcileItems(origins);
            if (request.Settlements is null)
                return request.PresenceDevice is null ? new(by, items)
                    : new(by, items, Problem: new("refused", "Review and pin the complete preview before preparing the reconciliation.", []));
            if (CheckReconciliationPins(model, request.Settlements, items) is Problem refused) return new(by, items, Problem: refused);
            if (items.Length == 0) return new(by, items);

            DateTimeOffset now = request.PresenceDevice is null ? SessionNow() : PreparedClock.GetUtcNow();
            var draft = Fixed(new RecordDraft("observation", by!, JsonSerializer.SerializeToElement(new
            {
                kind = ObservationType.RunReconciliation,
                asOf = RecordParser.FormatTimestamp(DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds())),
                summary = "Reconcile the listed reading runs after reviewing their terminal observations.",
                facts = new { settlements = items.Select(item => item.Settlement).ToArray() },
                limitations = Array.Empty<string>(),
            }), model.CurrentEstate!.Reference), now);

            if (request.PresenceDevice is string presenceDevice)
            {
                if (requester is null)
                    return new(by, items, Problem: new("refused", "Only the authenticated request device can prepare a reconciliation for its presence device.", []));
                string? identity = ReconciliationDevice(model, origins, by!, presenceDevice);
                if (identity is null) return new(by, items, Problem: ReconciliationDeviceProblem());
                (RecordPrepared? prepared, Problem? problem) = PrepareDraftLocked(model, requester.Device, draft, now, identity);
                return new(by, items, Problem: problem) { Prepared = prepared };
            }

            if (requester is not null)
                return new(by, items, Problem: new("refused", "Prepare reconciliation for your verified presence device, or sign through the runtime's local socket.", []));

            StoreSigner? signer = ReconciliationSigner(model, draft, origins);
            if (signer is null) return new(by, items, Problem: ReconciliationDeviceProblem());

            const string action = "run reconcile --settled";
            using IDisposable counted = SessionAction(action, [DescribeRecord(draft, model)],
                ExactSession(action, action + ":" + draft.Id, [draft], redatable: false));
            WriteOutcome stored = StoreReconciliationLocked(SessionDraft(draft), model, signer, origins);
            return new(by, items, stored.Written, stored.Problem);
        }
    }

    private WriteOutcome StoreReconciliationLocked(RecordDraft draft, EstateModel model, IRecordSigner signer, ExposureOrigins? initial = null)
    {
        initial ??= runAdmission.Origins(model);
        string[] expected = [.. RunExposure.Items(RunExposure.Child(RunExposure.Child(draft.Body, "facts"), "settlements"))
            .Select(pin => pin.GetString()!)];
        if (Check(model, initial) is Problem refused) return WriteOutcome.Fail(refused);

        (AuthoredRecord? authored, Problem? authoringRefusal) = AuthorLocked(draft, model, [signer]);
        if (authored is null) return WriteOutcome.Fail(authoringRefusal!);
        var stored = StoreTogetherLocked([authored], "Reconcile settled reading runs.", null, current =>
            Check(current, runAdmission.Origins(current))
                ?? (ExposureOrigins.SignedWithHumanPresence(current, authored.Envelope, device => ReportedPresence(current, device))
                    ? null : ReconciliationDeviceProblem()));
        if (stored.Written.Count != 0)
            foreach (AgentRuns.Run run in initial.SettledReadingRuns())
                RunMcpBinding.RemoveTicket(session.Manifest.Estate, run.Id);
        return new(stored.Written.SingleOrDefault(), stored.Problem);

        Problem? Check(EstateModel current, ExposureOrigins origins)
        {
            if (CheckReconciliationPerson(current, draft.By) is Problem denied) return denied;
            if (CheckReconciliationPins(current, expected, ReconcileItems(origins)) is Problem changed) return changed;
            if (current.CurrentEstate?.Reference != draft.Subject)
                return new("conflict", "The estate charter changed. Repeat the preview. Nothing was written.", []);
            return ReconciliationDevice(current, origins, draft.By, signer.DeviceId) is null ? ReconciliationDeviceProblem() : null;
        }
    }

    private Problem? CheckReconciliationPerson(EstateModel model, string? by)
    {
        if (RequestDeviceRefusal(model) is Problem denied) return denied;
        if (by is null || model.CurrentPrincipal(by) is not { } person || EstateModel.BodyString(person, "kind") != "human")
            return new("denied", "Only a person can reconcile settled reading runs.", []);
        if (requestDevice.Value is { Closed: false } requester && Standing(model, requester.Device)?.Principal != by)
            return new("denied", "The requesting device can reconcile only for its own principal.", []);
        return null;
    }

    private Problem? CheckReconciliationPins(EstateModel model, IReadOnlyList<string> expected, RunReconcileItem[] listed)
    {
        if (ActingRefusal.BeforeActing(model, "reconciling settled reading runs") is Problem invalid) return invalid;
        if (model.CurrentEstate is null || session.Manifest.RecordFormat < 3)
            return new("refused", "Batch run reconciliation requires an estate at record format 3.", []);
        if (expected.Count != listed.Length || !expected.ToHashSet(StringComparer.Ordinal).SetEquals(listed.Select(item => item.Settlement)))
            return new("conflict", "The settled runs changed or the request did not pin the complete preview. Review the current list. Nothing was written.", []);
        return null;
    }

    private string? ReconciliationDevice(EstateModel model, ExposureOrigins origins, string by, string id)
    {
        if (Standing(model, id) is not { Admission: "admitted" } standing || standing.Principal != by
            || origins.ListedByOpenReadingRun(standing.Identity)) return null;
        RecordEnvelope device = model.Latest(model.ById[standing.Identity]);
        return EstateModel.BodyString(device, "purpose") != "run" && ReportedPresence(model, device) == "required"
            && DeviceKeyStores.PresenceKinds.Contains(EstateModel.BodyString(device, "custody") ?? "") ? standing.Identity : null;
    }

    private static Problem ReconciliationDeviceProblem() => new("run.reconcile-device",
        "Reconcile from the person's admitted device that verifies presence and is unlisted by every open unconfined reading run. Nothing was written.", []);

    private StoreSigner? ReconciliationSigner(EstateModel model, RecordDraft draft, ExposureOrigins origins)
    {
        IReadOnlyList<IDeviceKeyStore> stores = HeldKeyStores();
        foreach (RecordEnvelope device in model.Current("device").Where(device => EstateModel.BodyString(device, "principal") == draft.By))
        {
            string? identity = ReconciliationDevice(model, origins, draft.By, device.Id);
            if (identity is null) continue;
            IDeviceKeyStore? store = stores.FirstOrDefault(store => store.Has(identity));
            if (store is null) continue;
            var candidate = new StoreSigner(store, identity);
            if (NeedsPresence(candidate, draft, model)) return candidate;
        }
        return null;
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
