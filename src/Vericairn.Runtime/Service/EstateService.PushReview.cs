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
    // Stops written before effect-review markers existed still use the checked review route.
    private static bool LegacyStandalonePushStop(RecordEnvelope operation) =>
        EstateModel.BodyString(operation, "action") == "change-push" && OutwardExposure.IsStop(operation)
        && !OperatorReviewStop(operation);

    private sealed record PendingPushStop(ChangeConfiguration Configuration, ChangesPushRequest Request, JsonObject Intent);

    private IReadOnlyList<PushCoverage.Covered> PushBases(ChangeConfiguration configuration, string branch, string? kept = null)
    {
        IReadOnlyList<PushCoverage.Covered> covered;
        lock (gate) covered = PushCoverage.Covering(session.Load(), configuration.Repository.Id, configuration.Destination, branch, configuration.Target);
        return kept is null ? covered : [.. covered.Where(candidate => candidate.Operation == kept)];
    }

    private static string ResolvePushRemote(IPushAdapter adapter, ChangeConfiguration configuration) =>
        adapter.ResolveDestination(configuration.Provider.PushRemote(configuration.Destination));

    private ReviewedPushInputs PushReviewInputs(IPushAdapter adapter, string directory, ChangeConfiguration configuration,
        ChangesPushRequest request) => new(adapter, directory, () => ResolvePushRemote(adapter, configuration), request.Branch,
            configuration.Target, request.Head, request.Worktree, () => PushBases(configuration, request.Branch));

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
            if (Providers.EffectReview("change-push") is IReviewedPush pack)
            {
                ReviewedPushMaterial prepared = pack.Prepare(session.Home, session.Manifest.Estate,
                    PushReviewInputs(adapter, directory, configuration, request));
                if (prepared.Plan is { } plan)
                    inputs = ChangeCommitInputs(configuration, request.Head, request.Branch, plan.TargetHead, plan.RemoteHead);
                PinEffectReview(intent["target"]!.AsObject(), prepared.Review);
            }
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
