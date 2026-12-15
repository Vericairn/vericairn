// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Changes;

/// <summary>The checked push producer's fields shared with the Software Domain Pack reviewer.</summary>
internal static class PushReviewPins
{
    internal const string Action = "change-push";
    internal const string PayloadHash = "pushPayloadHash";
    internal const string EffectiveDestination = "effectiveDestination";
    internal const string Invalidated = "pushReviewInvalidated";
    internal const string LateReviewUnavailable =
        "The push changed at the last check and the new material could not be rendered. Nothing was dispatched.";

    internal static bool ApprovalInvalidated(RecordEnvelope current) =>
        current.Body.GetProperty("target").TryGetProperty(Invalidated, out JsonElement invalidated)
        && invalidated.ValueKind == JsonValueKind.String && invalidated.ValueEquals("true");

    internal static bool IsStandaloneStop(RecordEnvelope operation) =>
        operation.Type == "operation" && EstateModel.BodyString(operation, "action") == Action && OutwardExposure.IsStop(operation)
        && operation.Body.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object
        && (!target.TryGetProperty("operatorRecord", out JsonElement action) || action.ValueKind != JsonValueKind.String);
}
