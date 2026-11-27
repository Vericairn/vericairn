// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private void StoreWithExposure(AuthoredRecord record, EstateModel model)
    {
        session.Write(record);
        RecordEnvelope envelope = record.Envelope;
        try
        {
            var origin = new ExposureOrigins(model, item => ExposureObserved(model, item));
            long stamp = PendingExposureWrite(envelope) ?? eventClock.GetUtcNow().UtcTicks;
            RunMcpBinding? binding = runMcpTicket.Value is string ticket ? RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket)?.Binding : null;
            IReadOnlyList<ExposureOrigins.Evidence> evidence = origin.AtWrite(envelope, stamp, binding);
            if (envelope is { Type: "result", Subject.Id: string attempt } && ProgressExposure.Retained(envelope) is { ValueKind: JsonValueKind.Object } progress
                && ProgressExposure.LiveEvidence(session.Live, attempt, progress) is { Count: > 0 } inherited)
                evidence = evidence.Concat(inherited).Distinct().ToArray();
            if (evidence.Count > 0)
                session.Live.SetMeta(ProgressExposure.WriteKey(envelope), JsonSerializer.Serialize(evidence, ProtocolJson.Options));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Vericairn.Records.Canonical.CanonicalJsonException)
        {
            // The record was already stored. Readers still derive its origin from the counted records and its exact local observation.
        }
    }
}
