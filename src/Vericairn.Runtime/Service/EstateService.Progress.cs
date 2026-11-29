// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public WorkProgressResponse WorkProgress(WorkProgressRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is Problem denied)
            {
                return new WorkProgressResponse(null, Problem: denied);
            }

            RecordEnvelope? attempt = Latest(model, request.Attempt, "attempt");
            if (attempt is null)
            {
                return new WorkProgressResponse(null, Problem: NotFound("No attempt has that id.").Problem);
            }

            if (attempt.By != request.By)
            {
                return new WorkProgressResponse(null, Problem: Refuse("Only the principal that made the attempt claims its progress.").Problem);
            }

            if (RunMcpWriteProblem(model, new RecordDraft("work-progress", request.By, default, attempt.Reference), out _) is Problem scope)
                return new WorkProgressResponse(null, Problem: scope);

            RecordEnvelope? completed = model.Records.FirstOrDefault(r => r.Type == "work-progress" && r.Subject?.Id == attempt.Id && EstateModel.BodyString(r, "phase") == request.Phase);
            if (completed is not null)
            {
                // Check ownership before comparing the submitted text with a withheld completion.
                if (McpWithholds(model, completed) && !McpOwnProgress(model, completed))
                    return new WorkProgressResponse(null, Problem: new Problem("mcp.exposure",
                        "This phase is already recorded. Use a new phase to report further progress.", []));
                // A retry of the same completion returns the original record and does not replace a later live note.
                return request.Completed && EstateModel.BodyString(completed, "note") == request.Note
                    && EstateModel.BodyString(completed, "statusText") == request.StatusText && SameProgress(completed, request.Progress)
                    ? new WorkProgressResponse(Claim(completed), new RecordWritten(completed.ExpectedPath, completed.Id, completed.ComputedHash))
                    : new WorkProgressResponse(null, Problem: Refuse("This phase was already recorded complete; it cannot be recorded or reopened again.").Problem);
            }

            if (model.Current("result").Any(r => r.Subject?.Id == attempt.Id))
            {
                return new WorkProgressResponse(null, Problem: Refuse("This attempt already has a result; its progress is closed.").Problem);
            }

            if (request.Progress is { ValueKind: not JsonValueKind.Object })
                return new WorkProgressResponse(null, Problem: Refuse("Progress must be an object with an admitted type and its value.").Problem);

            RecordEnvelope? assignment = WorkView.AssignmentOfAttempt(model, attempt);
            ProgressRequestSelection selection = assignment is null ? new() : ProgressRequests.Resolve(model, assignment);
            if (selection.Problem is string problem)
                return new WorkProgressResponse(null, Problem: Refuse(problem).Problem);
            if (selection.Request is JsonElement requested)
            {
                if (request.Progress is not JsonElement value)
                    return new WorkProgressResponse(null, Problem: Refuse("The effective progress request requires a typed progress value.").Problem);
                if (requested.TryGetProperty("types", out JsonElement types)
                    && (!value.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String
                        || !types.EnumerateArray().Any(t => t.GetString() == type.GetString())
                        || value.TryGetProperty("estimatePercent", out _) && !types.EnumerateArray().Any(t => t.GetString() == "best-effort")))
                    return new WorkProgressResponse(null, Problem: Refuse("The progress type or accompanying best-effort estimate is not admitted by the effective request.").Problem);
                if (requested.TryGetProperty("statusText", out JsonElement required) && required.GetBoolean() && string.IsNullOrWhiteSpace(request.StatusText))
                    return new WorkProgressResponse(null, Problem: Refuse("The effective progress request requires statusText with each claim.").Problem);
            }

            // Under device signing a completed phase states its plan's time in both steps, so the record signed is the one written.
            DateTimeOffset claimed = DeviceSigningTime() ?? WorkerOptions.Clock.GetUtcNow();
            string at = RecordParser.FormatTimestamp(claimed);
            var body = new JsonObject { ["phase"] = request.Phase, ["note"] = request.Note, ["completedAt"] = at };
            if (request.Progress is JsonElement progress) body["progress"] = JsonNode.Parse(progress.GetRawText());
            if (request.StatusText is not null) body["statusText"] = request.StatusText;
            var draft = new RecordDraft("work-progress", request.By, Element(body), attempt.Reference, At: claimed);
            // Interim notes pass the same author, shape and portable-content checks, without storing the candidate record.
            (AuthoredRecord? candidate, Problem? refusal) = AuthorLocked(draft, model, scanContent: true);
            if (candidate is null)
            {
                return new WorkProgressResponse(null, Problem: refusal is { Code: "rejected" }
                    ? refusal with { Message = "The progress claim was not stored." }
                    : refusal);
            }

            FindingList findings = Invalid(LoadWith([candidate]), [candidate]);
            if (CurrentDeviceSigning is not null)
            {
                // Under device signing the candidate carries no signature, since nothing here signs and it is never stored; the
                // request itself was signed by its device. Only its missing signature is set aside, never another finding.
                findings = WithoutCandidateSignature(findings, candidate);
            }

            if (findings.HasErrors)
            {
                return new WorkProgressResponse(null, Problem: new Problem("rejected", "The progress claim was not stored.", ToFindings(findings, "rejected").Findings));
            }

            long? stamp = request.Completed ? null : ExposureWriteStamp();
            if (!request.Completed && stamp is null)
                return new WorkProgressResponse(null, Problem: Refuse(
                    $"The exposure write receipt for progress on attempt {attempt.Id} could not be prepared. Restore writable, undamaged exposure-writes state in the runtime home before retrying.").Problem);

            RecordWritten? written = null;
            if (request.Completed)
            {
                WriteOutcome outcome = WriteLocked(draft, model);
                if (!outcome.Ok)
                {
                    return new WorkProgressResponse(null, Problem: outcome.Problem);
                }

                written = outcome.Written;
            }

            var claim = new WorkProgressClaim(attempt.Id, request.By, request.Phase, request.Note, at, request.Completed, written?.Id)
                { Progress = request.Progress?.Clone(), StatusText = request.StatusText };
            string[] devices = requestDevice.Value is { Closed: false } requestScope ? [requestScope.Device]
                : candidate.Envelope.Signatures.Select(signature => signature.Device).ToArray();
            string? boundRun = McpRun(model)?.Id;
            session.Live.SetMeta(ProgressExposure.LivePrefix + attempt.Id, ProgressExposure.WriteNote(claim, runAdmission.Origins(model),
                stamp, devices.Length > 0 ? devices : ProgressExposure.DevicesOf(model, claim.By),
                boundRun, McpActive && boundRun is null));
            // From 0.9.4 (ID-11): the claimant's live sessions hold the attempt's assignment.
            if (assignment is not null)
            {
                HoldForSessionsLocked(model, request.By, assignment);
            }

            MarkEventsDirty();
            return new WorkProgressResponse(claim, written);
        }
    }

    private List<WorkProgressClaim> ProgressClaims(EstateModel model)
    {
        var claims = new List<WorkProgressClaim>();
        foreach (RecordEnvelope attempt in model.Current("attempt").OrderBy(a => a.Id, StringComparer.Ordinal))
        {
            WorkProgressClaim? claim = LatestProgressClaim(model, attempt);

            if (claim is not null)
            {
                claims.Add(claim);
            }
        }

        return claims;
    }

    private static WorkProgressClaim Claim(RecordEnvelope record) => new(record.Subject!.Id, record.By,
        EstateModel.BodyString(record, "phase")!, EstateModel.BodyString(record, "note")!, record.At, true, record.Id)
    {
        Progress = record.Body.TryGetProperty("progress", out JsonElement progress) ? progress.Clone() : null,
        StatusText = EstateModel.BodyString(record, "statusText"),
    };

    private static bool SameProgress(RecordEnvelope record, JsonElement? progress)
    {
        if (!record.Body.TryGetProperty("progress", out JsonElement recorded)) return progress is null;
        if (progress is not JsonElement value || value.ValueKind != JsonValueKind.Object) return false;
        try
        {
            // Semantic JSON number equality also equates 1 with 1.0 and 1e0. Those are malformed in format 3, even on a retry.
            return CanonicalJson.Serialize(recorded) == CanonicalJson.Serialize(value);
        }
        catch (CanonicalJsonException) { return false; }
    }
}
