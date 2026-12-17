// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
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

    // Older checked records can require the pack without a signed effect-review flag.
    internal static bool MissingDeclaration(ProviderRegistry providers, RecordEnvelope operation) =>
        IsOperation(operation) && OutwardExposure.IsStop(operation) && !providers.HasEffectReviewConflict(operation)
        && (providers.CheckedChanges is null || providers.DeclaredEffectReview(operation) is null);

    internal static RecordEnvelope? HistoricalPredecessor(ProviderRegistry providers, EstateModel model, RecordEnvelope operation) =>
        MissingDeclaration(providers, operation) ? EffectStopIdentity.UnclassifiedHistoricalPredecessor(model, operation) : null;
}
