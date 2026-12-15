// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // The checked command still recognizes historical standalone stops when a host omits the pack.
    private static bool HistoricalCheckedStopRequiresReview(RecordEnvelope operation) =>
        EstateModel.BodyString(operation, "action") == "change-push" && OutwardExposure.IsStop(operation) && !OperatorReviewStop(operation);

    private IEffectReviewProvider? ReviewProviderFor(RecordEnvelope operation) =>
        HistoricalCheckedStopRequiresReview(operation) ? Providers.EffectHold("change-push") : Providers.EffectReview(operation);

    // Checked entry points using this policy have no dispatch callback.
    private ChangeResponse HoldCheckedChange<TRequest>(string product, string? repository, string by, string action,
        string branch, string head, string? reconciliation, Func<ChangeConfiguration, TRequest> source)
    {
        const string missingPolicy = "The required Domain Pack effect-review policy is missing or conflicts with another registration.";
        (string Repository, string Action, string Name)? reserved = null;
        try
        {
            if (ClientOperationActivity.StopRequested)
                return ChangeProblem(DeadlineStopCode, "The command's deadline passed before this change recorded its intent. Run the same command again.");
            ChangeConfiguration configuration;
            JsonObject intent;
            RecordEnvelope? replacing = null;
            RecordEnvelope? settledAttempt = null;
            IEffectReviewPreparer<TRequest> producer;

            lock (gate)
            {
                RequireChangeAuthority(by);
                if (string.IsNullOrEmpty(head) || !Patterns.Commit.IsMatch(head) || string.IsNullOrWhiteSpace(branch) || branch.Length > 200 || branch.StartsWith('-'))
                    return ChangeProblem("An exact commit and an explicit branch are required.");
                if (session.Manifest.RecordFormat < 3)
                    return ChangeProblem("Upgrade the estate to record the held intent and its request.");
                EstateModel model = session.Load();
                configuration = ChangeConfigurationFor(model, product, repository, currentDeclaration: true);
                if (branch == configuration.Target)
                    return ChangeProblem(TargetPush, $"A checked push never goes to the declared target branch {configuration.Target} ({TargetPush}). Nothing was recorded or pushed.");
                IEffectReviewProvider? policy = Providers.EffectHold(action);
                if (policy is not IEffectReviewPreparer<TRequest> registered)
                    return ChangeProblem(missingPolicy);
                producer = registered;

                string identity = ChangeIdentity(model, configuration, action, branch, head);
                RecordEnvelope? prior = model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
                RecordEnvelope? first = prior is null ? null : model.ById[model.Chain(prior)[0]];
                RecordEnvelope? held = first is null ? null : OutwardExposure.IsStop(first) ? first
                    : model.OfType("operation").FirstOrDefault(o => OutwardExposure.IsStop(o)
                        && EstateModel.BodyString(o, "identity") == ReplacementStopIdentity(identity, first.Id));
                if (held is not null)
                {
                    replacing = LatestChangeStop(model, identity, held);
                    if (OperatorReviewStop(replacing) || replacing.By != by || !EffectStopIdentity.IsCurrentUndispatched(model, replacing)
                        || !OperatorRequestType.StopRequestRoots(model, replacing).Any(model.Counts))
                        return HeldChangeResponse(replacing, model.Latest(replacing));
                }
                else
                {
                    if (prior is not null && (EstateModel.BodyString(prior, "status") is not ("known-failure" or "canceled")
                        || string.IsNullOrWhiteSpace(reconciliation)))
                        return ChangePriorRefusal(prior, "This identity has an earlier intent; observe any unresolved effect, and supply reconciliation before retrying a settled attempt.");
                    if (UnresolvedChange(model, configuration, action, branch, identity) is { } unresolved)
                    {
                        RecordEnvelope root = model.ById[model.Chain(unresolved)[0]];
                        return OutwardExposure.IsStop(root) ? HeldChangeResponse(root, unresolved)
                            : ChangePriorRefusal(unresolved, "An earlier head of this change has an unresolved effect; reconcile that original identity first.");
                    }
                    if (prior is not null) configuration = ChangeConfigurationForOperation(model, prior);
                    settledAttempt = prior;
                }

                intent = ChangeIntent(configuration, action, identity, head);
                intent["target"]!["branch"] = branch;
                if (!policy.RequiresHold(EstateServiceValues.Element(intent)))
                    return ChangeProblem(missingPolicy);
                Problem? exposure = SetOutwardExposure(model, by, intent, configuration.Product.Reference);
                if (exposure is not null && !ChangeExposureProblem(exposure))
                    return ChangeProblem(exposure.Code, exposure.Message);
                if (exposure is null) HoldOutwardEffect(intent);
                if (replacing is not null) RetainChangeExposure(replacing.Body.GetProperty("exposure"), intent["exposure"]!.AsObject());

                var reservation = (configuration.Repository.Id, action, branch);
                if (!preparingHeldChanges.Add(reservation))
                    return ChangeProblem("The runtime is preparing a held effect for this branch. Wait for its recorded stop.");
                reserved = reservation;
            }

            EffectReviewPreparation Prepare()
            {
                ClientOperationActivity.Report("rendering the exact held effect");
                EffectReviewPreparation prepared = producer.Prepare(session.Home, session.Manifest.Estate, source(configuration));
                if (prepared.ExposureInputs is not { } inputs) return prepared;

                lock (gate)
                {
                    JsonElement earlier = EstateServiceValues.Element(intent["exposure"]!.AsObject());
                    Problem? problem = SetOutwardExposure(session.Load(), by, intent, configuration.Product.Reference, inputs: inputs);
                    if (problem is not null && !ChangeExposureProblem(problem))
                        throw new ProviderRefusedException(problem.Message);
                    RetainChangeExposure(earlier, intent["exposure"]!.AsObject());
                }
                return prepared;
            }

            (RecordEnvelope? operation, Problem problem) = RecordHeldEffectCore(by, configuration.Product.Reference, intent,
                configuration.Destination, Prepare, replacing, model =>
                {
                    if (ClientOperationActivity.StopRequested)
                        throw new ProviderRefusedException("The deadline passed while rendering the held effect. Run the same command again.");
                    RequireChangeAuthority(by);
                    RequireCurrentChangeDeclaration(model, configuration);
                    if (replacing is null && UnresolvedChange(model, configuration, action, branch, intent["identity"]!.GetValue<string>()) is not null)
                        throw new ProviderRefusedException("An earlier effect still holds this branch. Check its recorded operation before requesting a new head.");
                }, settledAttempt);
            if (operation is null) return ChangeProblem(problem.Code, problem.Message) with { Problem = problem };
            ClientOperationActivity.Wrote(operation.Id, $"Operation {operation.Id} is held.");
            return ChangeExposureStop(operation, problem);
        }
        catch (ProviderRefusedException error) { return ChangeProblem(error.SharedSummary ?? error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return ChangeProblem("The held intent could not be recorded. Nothing was dispatched.");
        }
        finally
        {
            if (reserved is { } reservation)
                lock (gate) preparingHeldChanges.Remove(reservation);
        }
    }
}
