// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private readonly ConditionalWeakTable<RecordDraft, RecordWriteRequirement> admittedDrafts = new();
    private readonly ConditionalWeakTable<AuthoredRecord, RecordWriteRequirement> admittedWrites = new();

    private RecordWriteRequirement? WriteRequirement(string type, JsonElement body) =>
        Providers.RuntimeWrites.SingleOrDefault(rule => rule.Applies(type, body));

    private WriteOutcome WriteRuntimeRecord(RecordDraft draft, RecordWriteRequirement rule)
    {
        lock (gate)
        {
            return WriteRuntimeRecordLocked(draft, session.Load(), rule);
        }
    }

    private WriteOutcome WriteRuntimeRecordLocked(RecordDraft draft, EstateModel model, RecordWriteRequirement rule)
    {
        if (!ReferenceEquals(WriteRequirement(draft.Type, draft.Body), rule))
            return WriteOutcome.Fail(rule.DedicatedActionRequired);

        admittedDrafts.Add(draft, rule);
        try
        {
            return WriteLocked(draft, model);
        }
        finally
        {
            admittedDrafts.Remove(draft);
        }
    }

    private Problem? RuntimeRecordStoreRefusal(IReadOnlyList<AuthoredRecord> records)
    {
        foreach (AuthoredRecord record in records)
        {
            RecordWriteRequirement? required = WriteRequirement(record.Envelope.Type, record.Envelope.Body);
            if (required is not null &&
                (!admittedWrites.TryGetValue(record, out RecordWriteRequirement? admitted) || !ReferenceEquals(required, admitted)))
                return required.DedicatedActionRequired;
        }

        return null;
    }
}
