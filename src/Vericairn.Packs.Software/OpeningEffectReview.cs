// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal sealed class OpeningEffectReview : IEffectReviewProvider
{
    public string Action => "change-open";

    public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
        ChangePayload.ReadHistoricalEffect(home, estate, operation, maximumBytes) ?? EffectReviewMaterial.Empty;
}
