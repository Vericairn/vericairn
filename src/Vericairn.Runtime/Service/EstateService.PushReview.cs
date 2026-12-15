// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record PendingPushStop(ChangeConfiguration Configuration, ChangesPushRequest Request, JsonObject Intent,
        RecordEnvelope? Replacing = null);

    private IReadOnlyList<PushCoverage.Covered> PushBases(ChangeConfiguration configuration, string branch, string? kept = null)
    {
        IReadOnlyList<PushCoverage.Covered> covered;
        lock (gate) covered = PushCoverage.Covering(session.Load(), configuration.Repository.Id, configuration.Destination, branch, configuration.Target);
        return kept is null ? covered : [.. covered.Where(candidate => candidate.Operation == kept)];
    }

    private static string ResolvePushRemote(IPushAdapter adapter, ChangeConfiguration configuration) =>
        adapter.ResolveDestination(configuration.Provider.PushRemote(configuration.Destination));

    private ChangeResponse PreparePushStop(PendingPushStop pending)
    {
        (ChangeConfiguration configuration, ChangesPushRequest request, JsonObject intent, RecordEnvelope? replacing) = pending;
        JsonElement earlier = EstateServiceValues.Element(intent["exposure"]!.AsObject());

        EffectReviewPreparation Prepare()
        {
            ClientOperationActivity.Report("rendering the exact held push");
            EffectReviewPreparation prepared;
            try
            {
                IPushAdapter? adapter = Providers.PushAdapter;
                string? directory = adapter is null ? null : ChangeClone(configuration);
                string destination = adapter is null ? configuration.Destination : configuration.Provider.PushRemote(configuration.Destination);
                var input = new PushReviewRequest(adapter, directory, destination, request.Branch, configuration.Target,
                    request.Head, request.Worktree,
                    [.. PushBases(configuration, request.Branch).Select(candidate => new PushReviewBasis(candidate.Operation, candidate.Head))]);
                prepared = PreparePackEffect("change-push", input);
            }
            catch (Exception error) when (error is ProviderRefusedException or ProviderUncertainException
                or IOException or UnauthorizedAccessException)
            {
                prepared = new(null, "The exact outgoing material could not be rendered from the registered checkout and destination.");
            }
            if (prepared.Pins?["targetHead"]?.GetValue<string>() is { } targetHead)
            {
                string? remoteHead = prepared.Pins["remoteHead"]?.GetValue<string>();
                OutwardEffectInputs? inputs = ChangeCommitInputs(configuration, request.Head, request.Branch, targetHead,
                    string.IsNullOrEmpty(remoteHead) ? null : remoteHead);
                lock (gate)
                {
                    Problem? problem = SetOutwardExposure(session.Load(), request.By, intent, configuration.Product.Reference, inputs: inputs);
                    if (problem is not null && !ChangeExposureProblem(problem))
                        throw new ProviderRefusedException(problem.Message);
                    RetainChangeExposure(earlier, intent["exposure"]!.AsObject());
                }
            }
            return prepared;
        }

        (RecordEnvelope? operation, Problem problem) = RecordHeldEffect(request.By, configuration.Product.Reference, intent,
            configuration.Destination, Prepare, replacing, model =>
            {
                if (ClientOperationActivity.StopRequested)
                    throw new ProviderRefusedException("The deadline passed while rendering the held push. Run the same command again.");
                RequireChangeAuthority(request.By);
                RequireCurrentChangeDeclaration(model, configuration);
                if (replacing is null && UnresolvedChange(model, configuration, "change-push", request.Branch,
                    intent["identity"]!.GetValue<string>()) is not null)
                    throw new ProviderRefusedException("An earlier push still holds this branch. Check its recorded operation before requesting a new head.");
            });
        if (operation is null) return ChangeProblem(problem.Code, problem.Message) with { Problem = problem };
        ClientOperationActivity.Wrote(operation.Id, $"Operation {operation.Id} is held.");
        return ChangeExposureStop(operation, problem);
    }
}
