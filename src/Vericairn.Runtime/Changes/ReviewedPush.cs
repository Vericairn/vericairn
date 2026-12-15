// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Changes;

// Compatibility bridge for the existing checked-changes entry points. The installed pack owns
// preparation and receiving transport. The runtime supplies the estate checks and operation writes.
internal sealed record ReviewedPushInputs(IPushAdapter Adapter, string Directory, Func<string> Remote, string Branch,
    string Target, string Head, string? Worktree, Func<IReadOnlyList<PushCoverage.Covered>> Bases);

internal sealed record ReviewedPushMaterial(PushPlan? Plan, EffectReviewPreparation Review);

internal interface IReviewedPush
{
    ReviewedPushMaterial Prepare(string home, string estate, ReviewedPushInputs inputs);
    EffectReviewPreparation RetainCheckedPlan(string home, string estate, ReviewedPushInputs inputs,
        string remote, PushPlan plan, string basis);
    Func<string?> Execute(string home, string estate, ReviewedPushInputs inputs, Func<PushPlan, SecretScan> scan,
        Action<ReviewedPushMaterial, bool> prepared, Action invalidate, Action beforeReprepare,
        Action verifyCheckout, Action<EffectReviewHandoff> dispatch, Func<bool> dispatched);
    Func<JsonObject, bool> ObserveOriginal(ReviewedPushInputs inputs, RecordEnvelope stop);
}
