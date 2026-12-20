// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Packs.Software;

/// <summary>The checked push producer's fields shared with the Software Domain Pack reviewer.</summary>
internal static class PushReviewPins
{
    internal const string Action = "change-push";
    internal const string PayloadHash = "pushPayloadHash";
    internal const string ProviderRepository = "providerRepository";
    internal const string ReceiverIdentityVersion = "receiverIdentityVersion";
    internal const string LocalIdentityVersion = "1";
    internal const string HostedIdentityVersion = "2";
    internal const string HostedAddressVersion = "3";
    internal const string EffectiveDestination = "effectiveDestination";

    internal static bool IsStandaloneIntent(JsonElement intent) =>
        intent.ValueKind == JsonValueKind.Object
        && intent.TryGetProperty("action", out JsonElement action) && action.ValueKind == JsonValueKind.String && action.ValueEquals(Action)
        && intent.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object
        && (!target.TryGetProperty("operatorRecord", out JsonElement operatorRecord) || operatorRecord.ValueKind != JsonValueKind.String);

    internal static bool IsStandaloneStop(RecordEnvelope operation) =>
        operation.Type == "operation" && IsStandaloneIntent(operation.Body) && OutwardExposure.IsStop(operation);
}
