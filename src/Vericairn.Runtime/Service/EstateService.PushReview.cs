// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record PendingPushStop(ChangeConfiguration Configuration, ChangesPushRequest Request, JsonObject Intent);

    private IReadOnlyList<PushCoverage.Covered> PushBases(ChangeConfiguration configuration, string branch, string? kept = null)
    {
        IReadOnlyList<PushCoverage.Covered> covered;
        lock (gate) covered = PushCoverage.Covering(session.Load(), configuration.Repository.Id, configuration.Destination, branch, configuration.Target);
        return kept is null ? covered : [.. covered.Where(candidate => candidate.Operation == kept)];
    }

    private static string ResolvePushRemote(IPushAdapter adapter, ChangeConfiguration configuration) =>
        adapter.ResolveDestination(configuration.Provider.PushRemote(configuration.Destination));

    private static PushEffectPreparation PreparePush(IPushAdapter adapter, string directory, ChangeConfiguration configuration,
        ChangesPushRequest request, IReadOnlyList<PushCoverage.Covered> covered, IReadOnlyList<string> recorded, bool reviewed)
    {
        try
        {
            string destination = ResolvePushRemote(adapter, configuration);
            string? receiver = reviewed ? adapter.IdentifyDestination(directory, destination) : null;
            PushPlan plan = adapter.Prepare(directory, destination, request.Branch, configuration.Target, request.Head, recorded, request.Worktree, reviewed);
            if (plan.Head != request.Head || plan.Branch != request.Branch || plan.Target != configuration.Target
                || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead)
                || plan.RemoteHead is { } remoteHead && !Patterns.Commit.IsMatch(remoteHead))
            {
                if (reviewed) throw new PushPreparationChangedException("The prepared push no longer matches its exact head and branches.");
                throw new ProviderRefusedException("The adapter's push plan does not match the requested head and branches.");
            }
            if (receiver is not null && adapter.IdentifyDestination(directory, destination) != receiver)
                throw new PushPreparationChangedException("The receiving repository changed during preparation.");
            return new(adapter, directory, destination, receiver, plan, covered.FirstOrDefault(c => c.Head == plan.Base)?.Operation ?? PushCoverage.MergeBase);
        }
        catch (ProviderRefusedException error) when (reviewed)
        {
            throw new PushPreparationChangedException("The approved push preparation could not be verified.", error);
        }
    }

    private ChangeResponse PreparePushStop(PendingPushStop pending)
    {
        (ChangeConfiguration configuration, ChangesPushRequest request, JsonObject intent) = pending;
        JsonElement earlier = EstateServiceValues.Element(intent["exposure"]!.AsObject());
        OutwardEffectInputs? inputs = null;
        ClientOperationActivity.Report("preparing the exact held push");
        try
        {
            IPushAdapter adapter = Providers.PushAdapter ?? throw new ProviderRefusedException("No push adapter is registered.");
            string directory = ChangeClone(configuration);
            IReadOnlyList<PushCoverage.Covered> covered = PushBases(configuration, request.Branch);
            PushEffectPreparation prepared = PreparePush(adapter, directory, configuration, request, covered,
                [.. covered.Select(c => c.Head)], reviewed: true);
            inputs = ChangeCommitInputs(configuration, request.Head, request.Branch, prepared.Plan.TargetHead, prepared.Plan.RemoteHead);
            PinEffectReview(intent["target"]!.AsObject(), RetainEffectPins("change-push", prepared));
        }
        catch (Exception error) when (error is PushPreparationChangedException or ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
        {
            // The original exposure remains held even when an exact preparation cannot be shown.
        }
        if (ClientOperationActivity.StopRequested)
            return ChangeProblem(DeadlineStopCode, "The deadline passed while preparing the held push. Nothing was dispatched. Run the same command again.");
        lock (gate)
        {
            RequireChangeAuthority(request.By);
            EstateModel model = session.Load();
            RequireCurrentChangeDeclaration(model, configuration);
            Problem? problem = SetOutwardExposure(model, request.By, intent, configuration.Product.Reference, inputs: inputs);
            if (problem is not null && !ChangeExposureProblem(problem))
                return ChangeProblem(problem.Code, problem.Message);
            RetainChangeExposure(earlier, intent["exposure"]!.AsObject());
            intent["target"]![EffectReviewPolicy.RequiredField] = "required";
            return RecordChangeExposureStop(configuration, request.By, intent, openingPayload: null);
        }
    }

}
