// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal sealed record PushEffectPreparation(IPushAdapter Adapter, string Directory, string Destination, string? ReceiverIdentity,
    PushPlan Plan, string Basis);

internal sealed partial class PushEffectReview : IReviewedPush, IEffectReviewPreparer<ReviewedPushInputs>
{
    EffectReviewPreparation IEffectReviewPreparer<ReviewedPushInputs>.Prepare(string home, string estate, ReviewedPushInputs inputs) =>
        Prepare(home, estate, inputs).Review;

    public ReviewedPushMaterial Prepare(string home, string estate, ReviewedPushInputs inputs) => PreparePush(home, estate, inputs).Material;

    public EffectReviewPreparation RetainCheckedPlan(string home, string estate, ReviewedPushInputs inputs,
        string remote, PushPlan plan, string basis)
    {
        if (inputs.Adapter.ReviewedPushProblem(remote) is { } unavailable) return new(null, unavailable);
        return new(Retain(home, estate, new(inputs.Adapter, inputs.Directory, remote, null, plan, basis)));
    }

    private static (PushEffectPreparation? Push, ReviewedPushMaterial Material, string[] Bases) PreparePush(
        string home, string estate, ReviewedPushInputs inputs)
    {
        try
        {
            string destination = inputs.Remote();
            if (inputs.Adapter.ReviewedPushProblem(destination) is { } unavailable)
                return (null, new(null, new(null, unavailable)), []);

            IReadOnlyList<PushCoverage.Covered> covered = inputs.Bases();
            string[] bases = [.. covered.Select(candidate => candidate.Head)];
            string receiver = inputs.Adapter.IdentifyDestination(inputs.Directory, destination);
            PushPlan plan = inputs.Adapter.Prepare(inputs.Directory, destination, inputs.Branch, inputs.Target,
                inputs.Head, bases, inputs.Worktree, reviewed: true);
            if (plan.Head != inputs.Head || plan.Branch != inputs.Branch || plan.Target != inputs.Target
                || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead)
                || plan.RemoteHead is { } remoteHead && !Patterns.Commit.IsMatch(remoteHead))
                throw new PushPreparationChangedException("The prepared push no longer matches its exact head and branches.");
            if (inputs.Adapter.IdentifyDestination(inputs.Directory, destination) != receiver)
                throw new PushPreparationChangedException("The receiving repository changed during preparation.");
            var prepared = new PushEffectPreparation(inputs.Adapter, inputs.Directory, destination, receiver, plan,
                covered.FirstOrDefault(candidate => candidate.Head == plan.Base)?.Operation ?? PushCoverage.MergeBase);
            return (prepared, new(plan, new(Retain(home, estate, prepared))), bases);
        }
        catch (ProviderRefusedException error)
        {
            throw new PushPreparationChangedException("The approved push preparation could not be verified.", error);
        }
    }

    public Func<string?> Execute(string home, string estate, ReviewedPushInputs inputs, Func<PushPlan, SecretScan> scan,
        Action<ReviewedPushMaterial, bool> prepared, Action invalidate, Action beforeReprepare,
        Action verifyCheckout, Action<EffectReviewHandoff> dispatch, Func<bool> dispatched)
    {
        try
        {
            var initial = PreparePush(home, estate, inputs);
            prepared(initial.Material, false);
            SecretScan passed = scan(initial.Push!.Plan);

            beforeReprepare();
            var final = PreparePush(home, estate, inputs);
            prepared(final.Material, final.Push?.Plan != initial.Push.Plan);
            PushEffectPreparation push = final.Push!;
            try { verifyCheckout(); }
            catch (ProviderRefusedException error)
            {
                throw new PushPreparationChangedException("The registered checkout could not be confirmed before handoff.", error);
            }
            dispatch(authorize => push.Adapter.PushReviewed(push.Directory, push.Destination, push.Plan, passed, final.Bases, inputs.Worktree,
                push.ReceiverIdentity!, () =>
                {
                    try
                    {
                        if (inputs.Remote() != push.Destination)
                            throw new PushPreparationChangedException("The effective push destination changed before handoff.");
                    }
                    catch (ProviderRefusedException error)
                    {
                        throw new PushPreparationChangedException("The effective push destination could not be confirmed before handoff.", error);
                    }
                    authorize();
                }));
            return () => push.Adapter.Observe(push.Directory, push.Destination, inputs.Branch, push.ReceiverIdentity!);
        }
        catch (PushPreparationChangedException) when (!dispatched())
        {
            // Rebuilding exact material can fail or be interrupted. Retire the old judgment first.
            invalidate();
            ReviewedPushMaterial fresh;
            try { fresh = Prepare(home, estate, inputs); }
            catch (Exception error) when (error is PushPreparationChangedException or ProviderRefusedException or ProviderUncertainException
                or IOException or UnauthorizedAccessException)
            {
                fresh = new(null, new(null));
            }
            prepared(fresh, true);
            throw new ProviderRefusedException("The approved push preparation changed. Nothing was dispatched.");
        }
    }

    public Func<JsonObject, bool> ObserveOriginal(ReviewedPushInputs inputs, RecordEnvelope stop)
    {
        string remote = inputs.Remote();
        if (inputs.Adapter.ReviewedPushProblem(remote) is { } unavailable)
            throw new ProviderRefusedException(unavailable);
        string identity = inputs.Adapter.IdentifyDestination(inputs.Directory, remote);
        if (!DestinationMatches(stop, remote, identity))
            throw new ProviderRefusedException("The original push's verified receiver is unavailable. Restore it before observing this operation.");
        return facts =>
        {
            string? observed = inputs.Adapter.Observe(inputs.Directory, remote, inputs.Branch, identity);
            if (observed is not null) facts["remoteObserved"] = observed;
            facts["state"] = observed is null ? "absent" : "present";
            string? target = inputs.Adapter.Observe(inputs.Directory, remote, inputs.Target, identity);
            if (target is not null) facts["targetHead"] = target;
            return ObservationMatches(stop, JsonSerializer.SerializeToElement(facts));
        };
    }
}
