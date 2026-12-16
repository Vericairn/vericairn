// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Packs.Software.Compatibility;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal sealed class OpeningEffectReview : IEffectReviewProvider
{
    public string Action => "change-open";

    public EffectReviewPolicy? Policy(RecordEnvelope operation) => null;

    public string? CancellationProblem(EstateModel model, RecordEnvelope operation) =>
        CheckedChangeUpgrade.CheckedWriteProblem(model);

    public EffectReviewMaterial Read(EstateModel model, string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
        CheckedEffectCompatibility.Read(model, operation, Read(home, estate, operation, judging, maximumBytes));

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
        ChangePayload.ReadHistoricalEffect(home, estate, operation, maximumBytes) ?? EffectReviewMaterial.Empty;
}
