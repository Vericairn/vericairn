// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed class OpeningEffectReview : IEffectReviewProvider
{
    public string Action => "change-open";

    public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging)
    {
        JsonElement target = CutRendering.Property(operation.Body, "target");
        if (CutRendering.Property(target, "contentHash") is not { ValueKind: JsonValueKind.String } pin)
            return EffectReviewMaterial.Empty;
        string hash = pin.GetString()!;
        return ContentHash.IsValid(hash) && ChangePayload.ReadOpening(home, estate, hash) is { } bytes
            ? new([], [new("Outward payload", hash, bytes)])
            : new([], [], "The exact opening payload is unavailable.");
    }
}
