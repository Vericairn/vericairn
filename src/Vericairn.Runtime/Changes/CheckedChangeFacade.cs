// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Changes;

// The existing checked API supplies record pins. Its Domain Pack interprets them and owns its payload storage.
internal sealed record CheckedChangeFacade(
    Func<EstateService, RecordEnvelope, Func<string>, JsonElement, OutwardEffectInputs?> CollectInputs,
    Func<string, string, byte[], string> RetainPayload,
    Func<string, string, string, byte[]?> ReadPayload,
    string RangeHoldReason)
{
    internal static bool IsOperation(RecordEnvelope record) => record.Type == "operation"
        && EstateModel.BodyString(record, "action") is "change-push" or "change-open" or "change-merge";
}
