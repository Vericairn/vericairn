// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

internal sealed record HeldEffectProjection(ReleaseRecovery? Recovery, string? NextStep = null, string? NextStepKind = null);

/// <summary>The record-derived exposure shared by status and the worker's run listing.</summary>
internal static class RunExposureStatus
{
    private static readonly JsonElement UnavailableExposure = JsonSerializer.SerializeToElement<object?>(null);

    internal static RunExposureRow Of(AgentRuns.Run run)
    {
        JsonElement exposure = Child(Child(run.Intent.Body, "execution"), "exposure");
        JsonElement recorded = Child(run.Latest.Body, "signals");
        return new RunExposureRow(run.Id, run.Status, run.Goal, run.Assignment, Machine(run),
            exposure.ValueKind == JsonValueKind.Object ? exposure : null,
            RecordedSignals(recorded));
    }

    internal static RunExposureRow Summary(AgentRuns.Run run)
    {
        RunExposureRow row = Of(run);
        return RunExposureCard.Recorded(row.Exposure) is { } report
            ? row with { Exposure = JsonSerializer.SerializeToElement(report, ProtocolJson.Options) }
            : row;
    }

    internal static RunSignal[] RecordedSignals(JsonElement recorded)
    {
        var signals = new List<RunSignal>();
        foreach (JsonElement item in Items(recorded))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            try
            {
                if (item.Deserialize<RunSignal>(ProtocolJson.Options) is { Code.Length: > 0, Severity.Length: > 0, At.Length: > 0, Summary.Length: > 0 } signal)
                    signals.Add(signal);
            }
            catch (JsonException) { }
        }

        return signals.ToArray();
    }

    internal static string? Machine(AgentRuns.Run run) => WorkerInstallation.ValidId(run.Target("machine"));

    internal static IReadOnlyList<ReadingRunsRow> ReadingRuns(ExposureOrigins origins) =>
        [.. origins.OpenReadingRuns(_ => false)
            .GroupBy(Machine, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new ReadingRunsRow(group.Key, group.Select(run => run.Id).ToArray()))];

    internal static IReadOnlyList<ExposureStopRow> Stops(EstateModel model, ExposureOrigins origins,
        Func<EstateModel, RecordEnvelope, HeldEffectProjection?>? projectEffect = null)
    {
        var stops = new List<ExposureStopRow>();
        var unreadable = UnreadableStops(model).ToDictionary(operation => operation.Reference);
        foreach (RecordEnvelope opened in model.OfType("operator-request"))
        {
            if (opened.Supersedes is not null || opened.Subject is not { Type: "operation", Hash: { } hash } subject
                || !model.ById.TryGetValue(subject.Id, out RecordEnvelope? operation) || operation.ComputedHash != hash
                || unreadable.ContainsKey(operation.Reference)
                || !OutwardExposure.IsStop(operation) || !ReadableRoot(model, operation) || !ReadableRoot(model, opened))
                continue;

            string? addressed = EstateModel.BodyString(opened, "to");
            RecordEnvelope currentOperation = model.Latest(operation);
            // An invalid successor cannot remove the request or replace the exact revision a person is asked to review.
            RecordEnvelope current = model.Latest(opened);
            RecordEnvelope heldRequest = current.Subject == opened.Subject && EstateModel.BodyString(current, "to") == addressed
                && model.Counts(current) && HasNoErrors(model, current) ? current : opened;
            if (projectEffect?.Invoke(model, operation) is { } projection)
            {
                if (projection.Recovery is { } recovery)
                    stops.Add(Row(operation, heldRequest, null) with
                    {
                        Recovery = recovery,
                        NextStep = projection.NextStep,
                        NextStepKind = projection.NextStepKind,
                    });
                continue;
            }

            OperatorRequests.Disposition? disposition = OperatorRequests.DescribeHeld(model, heldRequest);
            if (disposition is not null)
            {
                if (disposition.Active) stops.Add(Row(operation, heldRequest, disposition));
                continue;
            }

            if (model.VerifyStoppedChangeCancellation?.Invoke(currentOperation) == true) continue;
            RecordEnvelope request = model.Chain(current).Reverse()
                .Select(id => model.ById.GetValueOrDefault(id))
                .FirstOrDefault(revision => revision is not null && revision.Id != opened.Id
                    && revision.Subject == opened.Subject && Authorized(model, origins, revision, addressed)) ?? opened;
            if (EstateModel.BodyString(currentOperation, "status") is not ("not-started" or "dispatched" or "uncertain")
                && Authorized(model, origins, currentOperation, addressed))
                continue;
            if (OperatorRequests.Closures(model, request).Any(close => close.Type == "operator-request-close"
                && close.Subject == request.Reference && EstateModel.BodyString(close, "outcome") == "done"
                && Authorized(model, origins, close, addressed) && origins.CanCut(close)))
                continue;

            stops.Add(Row(operation, request, null));
        }

        foreach (OperatorRequests.PendingEffect pending in OperatorRequests.Pending(model, null))
            stops.Add(unreadable.Remove(pending.Operation.Reference, out RecordEnvelope? conflict)
                ? UnreadableRow(conflict, pending.Disposition)
                : Row(pending.Operation, null, pending.Disposition));

        foreach (RecordEnvelope operation in unreadable.Values)
            stops.Add(UnreadableRow(operation, new(UnreadableStopReason, ReconcileStopLine)
            {
                State = "held", NextStepKind = "guidance", Availability = "reconciliation",
            }));
        return stops.OrderBy(stop => stop.Request?.Id ?? stop.Operation.Id, StringComparer.Ordinal).ToArray();
    }

    private static ExposureStopRow Row(RecordEnvelope operation, RecordEnvelope? request, OperatorRequests.Disposition? disposition)
    {
        JsonElement exposure = Child(operation.Body, "exposure");
        return new(new(operation.Type, operation.Id, operation.ComputedHash),
            request is null ? null : new(request.Type, request.Id, request.ComputedHash),
            EstateModel.BodyString(operation, "action") ?? "Outward effect", Text(exposure, "code") ?? "operation.exposure",
            disposition?.Reason ?? (request is null ? null : EstateModel.BodyString(request, "why")) ?? "The effect awaits review of its exposure.",
            exposure)
        {
            State = disposition?.State, NextStep = disposition?.NextStep,
            NextStepKind = disposition?.NextStepKind, Availability = disposition?.Availability,
            RecoveryCommand = disposition?.RecoveryCommand, CompleteReviewCommand = disposition?.CompleteReviewCommand,
        };
    }

    internal const string UnreadableStopReason = "Duplicate identifiers leave the held operation or its request line unreadable.";
    internal const string ReconcileStopLine = "Reconcile the record lineage and refresh the held items.";

    // An exact, authentic root at its expected path is evidence of a stop even without its request.
    // A different copy, revision or closure cannot make the line readable.
    internal static IEnumerable<RecordEnvelope> UnreadableStops(EstateModel model)
    {
        if (model.UnreadableLines.Count == 0) yield break;
        Dictionary<RecordReference, RecordEnvelope> roots = model.UnreadableAtExpectedPaths
            .Where(operation => OutwardExposure.IsStop(operation) && ValidRoot(model, operation))
            .ToDictionary(operation => operation.Reference);

        foreach (RecordEnvelope request in model.OfType("operator-request")
                     .Concat(model.UnreadableAtExpectedPaths.Where(record => record.Type == "operator-request")))
        {
            if (request.Supersedes is not null || request.Subject is not { Type: "operation", Hash: not null } subject)
                continue;

            if (!model.IsUnreadable(request.Id) || roots.ContainsKey(subject)
                || !model.ById.TryGetValue(subject.Id, out RecordEnvelope? operation)
                || operation.Reference != subject || !OutwardExposure.IsStop(operation)
                || !ValidRoot(model, operation) || !ValidRoot(model, request))
                continue;

            roots.Add(subject, operation);
        }

        foreach (RecordEnvelope operation in roots.Values) yield return operation;
    }

    private static ExposureStopRow UnreadableRow(RecordEnvelope operation, OperatorRequests.Disposition disposition) =>
        Row(operation, null, disposition) with { Action = "Outward effect", Exposure = UnavailableExposure };

    private static bool Authorized(EstateModel model, ExposureOrigins origins, RecordEnvelope revision, string? addressed) =>
        revision.By == addressed && model.HasRoleAt(revision.By, Roles.Operator, revision) && HasNoErrors(model, revision)
        && origins.CanEstablishHumanOrigin(revision);

    // Readable records follow estate trust, including counted unsigned records where signatures are optional.
    internal static bool ReadableRoot(EstateModel model, RecordEnvelope record) =>
        EffectStopIdentity.Verified(model, record) || ValidRoot(model, record);

    // A fork or duplicate is a ledger finding, even when reported at the original's path. It cannot clear an authentic stop.
    internal static bool ValidRoot(EstateModel model, RecordEnvelope record)
    {
        if (!HasNoErrors(model, record, root: true) || !SignatureChecks.IsAuthentic(model, record)) return false;
        return !model.IsUnreadable(record.Id) ||
            record.Format <= (model.Manifest?.RecordFormat ?? RecordFormats.Current)
            && !EstateLoader.CheckStoredRecord(model, record).Any(finding => finding.Severity == Severity.Error && RootError(finding));
    }

    private static bool HasNoErrors(EstateModel model, RecordEnvelope record, bool root = false)
    {
        string path = record.ExpectedPath;
        return !model.Findings.Any(finding => finding.Severity == Severity.Error
            && (!root || RootError(finding))
            && (finding.Location == path || finding.Location.StartsWith(path + "#", StringComparison.Ordinal)));
    }

    private static bool RootError(Finding finding) =>
        finding.Code is not ("reconcile.successors" or "operation.duplicate-identity" or "operator-request.duplicate" or "record.duplicate-id");

    internal static string Render(IReadOnlyList<RunExposureRow> runs, IReadOnlyList<ReadingRunsRow> reading, IReadOnlyList<ExposureStopRow> stops)
    {
        var text = new StringBuilder();
        if (runs.Count > 0)
        {
            text.Append("\nAgent run exposure\n");
            foreach (RunExposureRow run in runs)
            {
                text.Append("  Run ").Append(run.Run).Append(" · ").Append(run.Status).Append('\n');
                foreach (string fact in RunExposurePresentation.Facts(run.Exposure)) text.Append("    ").Append(fact).Append('\n');
                foreach (RunSignal signal in run.Signals) text.Append("    Audit ").Append(signal.Severity).Append(' ').Append(signal.Code)
                    .Append(" · ").Append(signal.Summary).Append('\n');
            }
        }

        if (reading.Count > 0)
        {
            text.Append("\nOpen reading runs by machine\n");
            foreach (ReadingRunsRow machine in reading) text.Append(RunExposurePresentation.ReadingRuns(machine)).Append('\n');
        }

        if (stops.Count > 0)
        {
            text.Append("\nExposure stops\n");
            foreach (ExposureStopRow stop in stops)
            {
                text.Append(RunExposurePresentation.Stop(stop)).Append('\n');
                (IReadOnlyList<string> lines, bool truncated) = RunExposureCard.RecordedText(stop.Exposure);
                foreach (string line in lines) text.Append("    ").Append(line).Append('\n');
                if (truncated) text.Append("    Use vericairn --json status for every exposure fact.\n");
            }
        }

        return text.ToString();
    }
}
