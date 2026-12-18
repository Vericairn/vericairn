// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private long? ExposureWriteStamp() =>
        ExposureWriteReceipts.NextStamp(session.Home, session.Manifest.Estate, eventClock.GetUtcNow().UtcTicks);

    private void StoreWithExposure(AuthoredRecord record, EstateModel model, bool fenceHeldIntent = false)
    {
        RecordEnvelope envelope = record.Envelope;
        if (GuardedEffectRevision(model, envelope) is not null
            || envelope is { Type: "operator-request", Supersedes: null, Subject.Type: "operation" })
            model = session.Load();
        string? receipt;
        try
        {
            long stamp = ExposureWriteStamp() ?? throw new ExposureWriteReceipts.WriteFailure(envelope.Id);
            ExposureOrigins origin = runAdmission.Origins(model);
            RunMcpBinding? binding = runMcpTicket.Value is string ticket ? RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket)?.Binding : null;
            IReadOnlyList<ExposureOrigins.Evidence> evidence = origin.AtWrite(envelope, binding);
            if (mcpRequest.Value is { Closed: false } request && !request.OwnsWrite(envelope))
                evidence = [.. evidence, new("unlaunched session of " + envelope.By, true, true, true)];
            if (envelope is { Type: "result", Subject.Id: string attempt } && ProgressExposure.Retained(envelope) is { ValueKind: JsonValueKind.Object } progress
                && ProgressExposure.LiveEvidence(session.Live, attempt, progress) is { Count: > 0 } inherited)
                evidence = evidence.Concat(inherited).Distinct().ToArray();
            RecordReference? exit = recordAccess.SupervisedExit is { } observed && observed.Settlement == envelope.Id ? observed.Intent : null;
            renderedCuts.TryGetValue(envelope, out RenderedCut? rendered);
            if (rendered is not null && CurrentCutProblem(model, CutRendering.DraftOf(envelope), rendered) is { } cutProblem)
                throw new CutWriteRefusal(cutProblem.Message);
            if (envelope.Type == "operator-request-close" && EstateModel.BodyString(envelope, CutRendering.Field) is not null)
            {
                if (rendered is null) throw new CutWriteRefusal("A rendered request close needs approval on the signing device.");
                if (evidence.Any(item => item.Reads))
                    throw new CutWriteRefusal("The journal observed this close while an open reading run could reach its signing key. Close it from a rendered phone or after the run is reconciled.");
            }
            if (HeldEffectRequestRecoveryProblem(model, envelope, evidence) is { } recoveryProblem)
                throw new CutWriteRefusal(recoveryProblem);
            // Even if the journal is unavailable, retain the stopped intent. Its disposition requires reconciliation.
            if (fenceHeldIntent)
                _ = new EffectDispatchJournal(session).RecordNeverDispatched(envelope);
            if (GuardedEffectRevision(model, envelope) is { } stop)
            {
                if (HeldEffectWriteProblem(model, stop, envelope, evidence) is { } outcomeProblem)
                    throw new CutWriteRefusal(outcomeProblem);
                var journal = new EffectDispatchJournal(session);
                if (EstateModel.BodyString(envelope, "status") == "dispatched" && !journal.RecordClaim(stop))
                    throw new CutWriteRefusal("The locked dispatch journal could not record the exact dispatch claim.");
            }
            receipt = ExposureWriteReceipts.Remember(session.Home, session.Manifest.Estate, envelope,
                new(stamp, origin.SettlementsAtWrite(envelope, stamp), evidence, exit, rendered?.Device, rendered?.Hash));
        }
        catch (ExposureWriteReceipts.WriteFailure) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Vericairn.Records.Canonical.CanonicalJsonException)
        {
            throw new ExposureWriteReceipts.WriteFailure(envelope.Id, error);
        }

        try { session.Write(record); }
        catch
        {
            if (receipt is not null) File.Delete(receipt);
            throw;
        }

        if (envelope is { Type: "operation", Supersedes: string prior }
            && EstateModel.BodyString(envelope, "action") == OperationType.AgentRun
            && EstateModel.BodyString(envelope, "status") is "observed-success" or "known-failure" or "canceled"
            && model.ById.TryGetValue(prior, out RecordEnvelope? previous))
            RunMcpBinding.RemoveTicket(session.Manifest.Estate, model.Chain(previous)[0]);
    }
}
