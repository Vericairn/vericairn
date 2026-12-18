// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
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
    private static readonly string[] ReconciliationLimits =
    [
        "An unconfined agent runs as the same user and can alter the tracking record in the run's state.json.",
        "The process-liveness check protects against a crashed or honest worker. A hostile agent is outside that protection.",
        "On macOS and Windows a launch-time window helps check for PID reuse when the state has no recorded start.",
        "On Linux a legacy UTC start cannot establish clock continuity, and local exit or absence requires a matching recorded PID view. Equal kernel ticks without a verified process identity leave a live PID unresolved. The runtime requires proof that the boundary is gone.",
        "A process that escaped the worker's tracking was not observed.",
    ];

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
            var reply = new RunReconcileResponse(by, items) { OpenRuns = origins.OpenRuns };
            if (request.Settlements is null)
                return request.PresenceDevice is null ? reply
                    : reply with { Problem = new("refused", "Review and pin the complete preview before preparing the reconciliation.", []) };
            if (CheckReconciliationPins(model, request.Settlements, items) is Problem refused) return reply with { Problem = refused };
            if (items.Length == 0) return reply;

            DateTimeOffset now = request.PresenceDevice is null ? SessionNow() : PreparedClock.GetUtcNow();
            var draft = Fixed(new RecordDraft("observation", by!, JsonSerializer.SerializeToElement(new
            {
                kind = ObservationType.RunReconciliation,
                asOf = RecordParser.FormatTimestamp(DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds())),
                summary = "Reconcile the listed runs after observing their process boundaries gone.",
                facts = new { settlements = items.Select(item => item.Settlement).ToArray(), processesGone = true, priorClosures = origins.PriorClosures() },
                limitations = ReconciliationLimits,
            }), model.CurrentEstate!.Reference), now);

            if (request.PresenceDevice is string presenceDevice)
            {
                if (requester is null)
                    return reply with { Problem = new("refused", "Only the authenticated request device can prepare a reconciliation for its presence device.", []) };
                string? identity = ReconciliationDevice(model, origins, by!, presenceDevice);
                if (identity is null) return reply with { Problem = ReconciliationDeviceProblem() };
                (RecordPrepared? prepared, Problem? problem) = PrepareDraftLocked(model, requester.Device, draft, now, identity, batchReconciliation: true);
                return reply with { Problem = problem, Prepared = prepared };
            }

            if (requester is not null)
                return reply with { Problem = new("refused", "Prepare reconciliation for your verified presence device, or sign through the runtime's local socket.", []) };

            StoreSigner? signer = ReconciliationSigner(model, draft, origins);
            if (signer is null) return reply with { Problem = ReconciliationDeviceProblem() };

            const string action = "run reconcile --settled";
            using IDisposable counted = SessionAction(action, [DescribeRecord(draft, model)],
                ExactSession(action, action + ":" + draft.Id, [draft], redatable: false));
            WriteOutcome stored = StoreReconciliationLocked(SessionDraft(draft), signer);
            return reply with { Written = stored.Written, Problem = stored.Problem };
        }
    }

    private WriteOutcome StoreReconciliationLocked(RecordDraft draft, IRecordSigner signer) =>
        UnderWriteLock(() => StoreReconciliationUnderLock(draft, signer), WriteOutcome.Fail);

    private WriteOutcome StoreReconciliationUnderLock(RecordDraft draft, IRecordSigner signer)
    {
        EstateModel model = session.Load();
        ExposureOrigins initial = runAdmission.Origins(model);
        string[] expected = [.. RunExposure.Items(RunExposure.Child(RunExposure.Child(draft.Body, "facts"), "settlements"))
            .Select(pin => pin.GetString()!)];
        if (Check(model, initial) is Problem refused) return WriteOutcome.Fail(refused);

        (AuthoredRecord? authored, Problem? authoringRefusal) = AuthorCheckedLocked(draft, model, [signer], batchReconciliation: true);
        if (authored is null) return WriteOutcome.Fail(authoringRefusal!);
        var stored = StoreTogetherUnderLock([authored], "Reconcile settled unconfined runs.", null, current =>
            Check(current, runAdmission.Origins(current))
                ?? (ExposureOrigins.SignedWithHumanPresence(current, authored.Envelope, device => ReportedPresence(current, device))
                    ? null : ReconciliationDeviceProblem()), null);
        if (stored.Written.Count != 0)
            foreach (AgentRuns.Run run in initial.TerminalUnconfinedRuns().Where(run => expected.Contains(run.Latest.Reference.ToString(), StringComparer.Ordinal)))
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
            return new("denied", "Only a person can reconcile settled unconfined runs.", []);
        if (requestDevice.Value is { Closed: false } requester && Standing(model, requester.Device)?.Principal != by)
            return new("denied", "The requesting device can reconcile only for its own principal.", []);
        return null;
    }

    private Problem? CheckReconciliationPins(EstateModel model, IReadOnlyList<string> expected, RunReconcileItem[] listed)
    {
        if (ActingRefusal.BeforeActing(model, "reconciling settled unconfined runs") is Problem invalid) return invalid;
        if (model.CurrentEstate is null || session.Manifest.RecordFormat < 3)
            return new("refused", "Batch run reconciliation requires an estate at record format 3.", []);
        if (expected.Count != listed.Length || !expected.ToHashSet(StringComparer.Ordinal).SetEquals(listed.Select(item => item.Settlement)))
            return new("conflict", "The settled runs changed or the request did not pin the complete preview. Review the current list. Nothing was written.", []);
        return null;
    }

    private string? ReconciliationDevice(EstateModel model, ExposureOrigins origins, string by, string id)
    {
        if (Standing(model, id) is not { } standing || !IsVerifiedPresenceSigner(model, standing.Identity, by)
            || origins.ListedByOpenUnconfinedRun(standing.Identity)) return null;
        RecordEnvelope device = model.Latest(model.ById[standing.Identity]);
        return EstateModel.BodyString(device, "purpose") != "run"
            && DeviceKeyStores.PresenceKinds.Contains(EstateModel.BodyString(device, "custody") ?? "") ? standing.Identity : null;
    }

    private static Problem ReconciliationDeviceProblem() => new("run.reconcile-device",
        "Reconcile from the person's admitted device that verifies presence and is unlisted by every open unconfined run. "
        + "The local command and SDK signing with a locally created presence device require a Mac with the Secure Enclave helper. "
        + "On Linux and Windows, devices create cannot create a presence device. "
        + "The SDK also accepts a verified Android presence signature for either form of reconciliation. "
        + "Reconciliation in the Remote app is planned under REMOTE-13. Nothing was written.", []);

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

    private static bool IsBatchLivenessObservation(string type, JsonElement body) =>
        type == "observation" && RunExposure.Text(body, "kind") == ObservationType.RunReconciliation
        && RunExposure.Child(RunExposure.Child(body, "facts"), "processesGone").ValueKind == JsonValueKind.True;

    private static bool IsPerRunReconciliation(EstateModel model, string type, string by, JsonElement body, string? supersedes) =>
        model.Manifest?.RecordFormat >= 3 && supersedes is not null && type == "operation"
        && model.CurrentPrincipal(by) is { } person && EstateModel.BodyString(person, "kind") == "human"
        && RunExposure.Text(body, "action") == OperationType.AgentRun
        && RunExposure.Text(body, "status") is "observed-success" or "known-failure" or "canceled"
        && !string.IsNullOrWhiteSpace(RunExposure.Text(body, "reconciliation"));

    private RecordDraft WithPerRunReconciliationBasis(EstateModel model, RecordDraft draft)
    {
        if (!IsPerRunReconciliation(model, draft.Type, draft.By, draft.Body, draft.Supersedes)) return draft;
        string[] prior = runAdmission.Origins(model).PriorClosures();
        var body = JsonNode.Parse(draft.Body.GetRawText())!.AsObject();
        body.Remove("reconciliationBasis");
        if (prior.Length > 0) body["reconciliationBasis"] = JsonSerializer.SerializeToNode(prior);
        return draft with { Body = JsonSerializer.SerializeToElement(body) };
    }

    private Problem? PerRunReconciliationSignerProblem(EstateModel model, RecordEnvelope record, IEnumerable<string> signers) =>
        IsPerRunReconciliation(model, record.Type, record.By, record.Body, record.Supersedes)
        && signers.Any(runAdmission.Origins(model).ListedByOpenUnconfinedRun) ? ReconciliationDeviceProblem() : null;

    private RunReconcileItem[] ReconcileItems(ExposureOrigins origins) => [.. origins.TerminalUnconfinedRuns()
        .Where(run => RunProcesses.ObservedBoundary(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id), run) == ProcessJudgment.Gone)
        .OrderBy(run => run.Id, StringComparer.Ordinal)
        .Select(run =>
        {
            JsonElement observed = RunExposure.Child(run.Latest.Body, "observed");
            return new RunReconcileItem(run.Id, run.Status, run.Latest.Reference.ToString(),
                RunExposure.Text(observed, "at"), RunExposure.Text(observed, "summary")) { ObservedBy = run.Latest.By, Liveness = "gone" };
        })];
}
