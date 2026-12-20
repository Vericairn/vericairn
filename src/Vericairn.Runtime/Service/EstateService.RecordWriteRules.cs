// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private readonly ConditionalWeakTable<RecordDraft, RecordWriteRequirement> admittedDrafts = new();
    private readonly ConditionalWeakTable<AuthoredRecord, RecordWriteRequirement> admittedWrites = new();

    // Portable evidence stays reserved even in an embedded runtime without the pack that can produce it.
    private static readonly RecordWriteRequirement UnavailableEvidenceWrite = new(
        (type, body) => IsHistoryScanWrite(type, body) || IsCheckedPushReceiptWrite(type, body),
        new("change.history-scan", "The installed providers cannot author this runtime evidence.", []),
        new("change.history-scan", "An admitted signing device is required to author runtime evidence.", []));

    internal static bool IsHistoryScanWrite(string type, JsonElement body) =>
        type == "operation" && ChangeText(body, "action") == ChangeOperationRules.HistoryScan;

    internal static bool IsCheckedPushReceiptWrite(string type, JsonElement body) =>
        type == "operation" && ChangeText(body, "action") == "change-push" && HasFirstPushReceiptEvidence(body);

    private RecordWriteRequirement? RegisteredWriteRequirement(string type, JsonElement body) =>
        Providers.RuntimeWrites.SingleOrDefault(rule => rule.Applies(type, body));

    private RecordWriteRequirement? WriteRequirement(string type, JsonElement body) =>
        RegisteredWriteRequirement(type, body) ?? (UnavailableEvidenceWrite.Applies(type, body) ? UnavailableEvidenceWrite : null);

    private WriteOutcome WriteRuntimeRecord(RecordDraft draft)
    {
        lock (gate)
        {
            return WriteRuntimeRecordLocked(draft, session.Load());
        }
    }

    private WriteOutcome WriteRuntimeRecordLocked(RecordDraft draft, EstateModel model)
    {
        if (RegisteredWriteRequirement(draft.Type, draft.Body) is not { } rule)
            return WriteOutcome.Fail(UnavailableEvidenceWrite.DedicatedActionRequired);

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
