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
    internal Action<RecordEnvelope>? BeforeHeldChangeResponse { get; set; }

    private IEffectReviewProvider? ReviewProviderFor(RecordEnvelope operation) =>
        Providers.EffectReview(operation);

    private bool RequiresRegisteredEffectReview(RecordEnvelope operation) =>
        Providers.RequiresEffectHold(operation);

    private string? LegacyEffectBase(EstateModel model, RecordEnvelope operation) =>
        LegacyEffectPredecessor(model, operation) is { } earlier ? EstateModel.BodyString(earlier, "identity") : null;

    private RecordEnvelope? LegacyEffectPredecessor(EstateModel model, RecordEnvelope operation) =>
        Providers.HistoricalEffectPredecessor(model, operation)
        ?? CheckedChangeFacade.HistoricalPredecessor(Providers, model, operation);

    private bool UnclassifiedEffectStop(RecordEnvelope operation) =>
        Providers.UnclassifiedEffectStop(operation) || HistoricalEffectDeclarationMissing(operation);

    private bool HistoricalEffectDeclarationMissing(RecordEnvelope operation) =>
        CheckedChangeFacade.MissingDeclaration(Providers, operation);

    // One declaration preflight for recovery discovery and every locked recovery writer: conflicting registrations for the action
    // must be resolved, and a missing current or historical declaration needs its Domain Pack, before recovery is offered or stored.
    private string? EffectDeclarationProblem(RecordEnvelope operation) =>
        Providers.HasEffectReviewConflict(operation) ? EffectReviewPolicy.ConflictingDeclarationsMessage
        : UnclassifiedEffectStop(operation) ? EffectReviewPolicy.CommandLineWithPack : null;

    private string EffectBaseIdentity(EstateModel model, RecordEnvelope operation) =>
        EffectStopIdentity.Base(operation, candidate => LegacyEffectBase(model, candidate));

    private RecordEnvelope LatestEffectStop(EstateModel model, RecordEnvelope operation) =>
        EffectStopIdentity.Latest(model, EffectBaseIdentity(model, operation), operation,
            candidate => LegacyEffectBase(model, candidate));

    internal ChangeConfiguration HeldChangePreparationConfiguration(EstateModel model, RecordEnvelope operation)
    {
        ChangeConfiguration configuration = ChangeConfigurationForOperation(model, operation);
        if (EstateModel.BodyString(operation, "provider") != configuration.Provider.Provider)
            throw new ProviderRefusedException("Restore the operation's pinned provider before preparing the hold again.");
        RequireCurrentChangeDeclaration(model, configuration, keepAdmittedProvider: true);
        return configuration;
    }

    private ChangeResponse RepairAndDescribeHeldEffect(RecordEnvelope operation, string by, bool exactRecovery = false)
    {
        Problem recovery = RepairExactCurrentEffectRequest(operation, by, model =>
        {
            RequireChangeAuthority(model, by);
            if (exactRecovery && !CanRecoverEffect(model, by))
                throw new ProviderRefusedException("Recover the exact held effect from a current human operator's admitted signing session.");
        });
        ChangeResponse response = HeldChangeResponse(session.Load(), operation);
        return recovery.Code == "refused" && response.Status == "not-started"
            ? response with { Message = response.Message + " " + recovery.Message } : response;
    }

    // An identical retry finds its stored hold by the retry's own pins, so exact request repair needs no live product, declaration or
    // provider. Repair runs under the writer lock. The live prerequisites still apply to an actual re-preparation.
    private RecordEnvelope? StoredPendingEffectRequest(EstateModel model, string product, string? repository, string action,
        string branch, string head)
    {
        RecordEnvelope[] pending = [.. model.OfType("operation")
            .Where(operation => operation.Supersedes is null && OutwardExposure.IsStop(operation)
                && EstateModel.BodyString(operation, "action") == action && RunExposure.Child(operation.Body, "target") is var target
                && RunExposure.Text(target, "product") == product && RunExposure.Text(target, "branch") == branch
                && RunExposure.Text(target, "head") == head
                && (repository is null || RunExposure.Text(target, "declaration") == repository)
                && EffectStopIdentity.Verified(model, operation))
            .Select(operation => LatestEffectStop(model, operation))
            .Where(latest => EffectRequestDestination(latest) is not null && !HasEffectRequest(model, latest)
                && CanRepairEffectRequest(model, DispositionOf(model, latest)))
            .DistinctBy(latest => latest.Id)];
        return pending is [RecordEnvelope only] ? only : null;
    }

    // Checked entry points using this policy have no dispatch callback.
    private ChangeResponse HoldCheckedChange<TRequest>(string product, string? repository, string by, string action,
        string branch, string head, string? reconciliation, Func<ChangeConfiguration, string?, TRequest> source, RecordReference? recover,
        string? localSource)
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
            bool renderOnly;

            lock (gate)
            {
                EstateModel model = session.Load();
                RequireChangeAuthority(model, by);
                if (session.Manifest.RecordFormat < 3)
                    return ChangeProblem("Upgrade the estate to record the held intent and its request.");
                if (recover is null && StoredPendingEffectRequest(model, product, repository, action, branch, head) is { } pending)
                    return RepairAndDescribeHeldEffect(pending, by);
                ChangeConfiguration? ordinary = recover is null
                    ? ChangeConfigurationFor(model, product, repository, currentDeclaration: true) : null;
                IEffectReviewProvider? policy = Providers.EffectHold(action);
                if (policy is not IEffectReviewPreparer<TRequest> registered)
                    return ChangeProblem(missingPolicy);
                producer = registered;
                RecordEnvelope? exact = null;
                if (recover is not null)
                {
                    if (!model.ById.TryGetValue(recover.Id, out exact) || exact.Reference != recover
                        || !OutwardExposure.IsStop(exact) || !EffectStopIdentity.Verified(model, exact) || !policy.RequiresHold(exact.Body))
                        return ChangeProblem("Name the exact held operation for this repository, branch and head.");
                    if (!CanRecoverEffect(model, by))
                        return ChangeProblem("Recover the exact held effect from a current human operator's admitted signing session.");

                    RecordEnvelope interrupted = LatestEffectStop(model, exact);
                    if (!ReplacementWasInterrupted(DispositionOf(model, interrupted)))
                        return RepairAndDescribeHeldEffect(exact, by, exactRecovery: true);
                    if (EffectDeclarationProblem(interrupted) is { } declaration)
                        return ChangeDispositionResponse(DispositionOf(model, interrupted)) with
                        {
                            Message = declaration, Problem = new("refused", declaration, []),
                        };
                    EffectReviewRecovery recovery = policy.CheckRepreparation(this, model, interrupted, localSource);
                    if (recovery.Problem is { } preparationProblem)
                        return ChangeDispositionResponse(DispositionOf(model, interrupted)) with
                        {
                            Message = preparationProblem, Problem = new("refused", preparationProblem, []),
                        };
                    localSource = recovery.LocalSource;
                    exact = interrupted;
                }

                configuration = ordinary ?? HeldChangePreparationConfiguration(model, exact!);
                string identity = ChangeIdentity(model, configuration, action, branch, head);
                intent = ChangeIntent(configuration, action, identity, head);
                intent["target"]!["branch"] = branch;
                if (policy.ValidateIntent(EstateServiceValues.Element(intent)) is { } invalid)
                    return ChangeProblem(invalid.Code, invalid.Message) with { Problem = invalid };

                RecordEnvelope? prior = model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
                RecordEnvelope? first = prior is null ? null : model.ById[model.Chain(prior)[0]];
                RecordEnvelope? held = exact ?? (first is null ? null : OutwardExposure.IsStop(first) ? first
                    : policy.FindHistoricalStop(model, first, identity));
                if (held is not null)
                {
                    replacing = LatestEffectStop(model, held);
                    EffectDisposition state = DispositionOf(model, replacing);
                    bool recovers = CanRecoverInterruptedEffect(model, by, state);
                    if (replacing.By == by && EffectRequestDestination(replacing) is null && !HasEffectRequest(model, replacing)
                        && state.State == EffectState.Active)
                        return ChangeExposureStop(replacing);
                    if (!policy.RequiresHold(replacing.Body) || !state.Replaceable
                        || !recovers && (replacing.By != by || !HasEffectRequest(model, replacing)))
                        return RepairAndDescribeHeldEffect(replacing, by, exactRecovery: exact is not null);
                }
                else
                {
                    if (prior is not null && (EstateModel.BodyString(prior, "status") is not ("known-failure" or "canceled")
                        || string.IsNullOrWhiteSpace(reconciliation)))
                        return ChangePriorRefusal(prior, "This identity has an earlier intent; observe any unresolved effect, and supply reconciliation before retrying a settled attempt.");
                    if (UnresolvedChange(model, configuration, action, branch, identity) is { } unresolved)
                    {
                        RecordEnvelope root = model.ById[model.Chain(unresolved)[0]];
                        if (OutwardExposure.IsStop(root)) return RepairAndDescribeHeldEffect(root, by);
                        if (EstateModel.BodyString(unresolved, "status") is "known-failure" or "canceled"
                            && AttemptSettlementProblem(model, root, unresolved) is { } unsettled)
                            return ChangeDispositionResponse(new(unsettled, unresolved, root));
                        return ChangePriorRefusal(unresolved, "An earlier head of this change has an unresolved effect; reconcile that original identity first.");
                    }
                    if (prior is not null && first is not null)
                    {
                        if (AttemptSettlementProblem(model, first, prior) is { } unsettled)
                            return ChangeDispositionResponse(new(unsettled, prior, first));
                        configuration = ChangeConfigurationForOperation(model, prior, configuration);
                    }
                    settledAttempt = prior;
                }

                intent = ChangeIntent(configuration, action, identity, head);
                intent["target"]!["branch"] = branch;
                JsonElement admission = EstateServiceValues.Element(intent);
                if (!policy.RequiresHold(admission))
                    return ChangeProblem(missingPolicy);
                if (recover is null && replacing is not null && EffectReviewPolicy.RequiresLocalSource(replacing))
                {
                    EffectReviewRecovery recovery = policy.CheckRepreparation(this, model, replacing, localSource);
                    if (recovery.Problem is { } preparationProblem)
                        return ChangeDispositionResponse(DispositionOf(model, replacing)) with
                        {
                            Message = preparationProblem, Problem = new("refused", preparationProblem, []),
                        };
                    localSource = recovery.LocalSource;
                }
                renderOnly = policy.IsRenderOnly(admission);
                Problem? exposure = SetOutwardExposure(model, by, intent, configuration.Product.Reference);
                if (exposure is not null && !ChangeExposureProblem(exposure))
                    return ChangeProblem(exposure.Code, exposure.Message);
                if (exposure is null) HoldOutwardEffect(intent);
                if (replacing is not null) RetainOutwardExposure(replacing.Body.GetProperty("exposure"), intent["exposure"]!.AsObject());

                var reservation = (configuration.Repository.Id, action, branch);
                if (!preparingHeldChanges.Add(reservation))
                    return ChangeProblem("The runtime is preparing a held effect for this branch. Wait for its recorded stop.");
                reserved = reservation;
            }

            EffectReviewPreparation Prepare()
            {
                ClientOperationActivity.Report("rendering the exact held effect");
                return producer.Prepare(session.Home, session.Manifest.Estate, source(configuration, localSource));
            }

            void ValidateRecovery(EstateModel model)
            {
                if (ClientOperationActivity.StopRequested)
                    throw new ProviderRefusedException("The deadline passed while rendering the held effect. Run the same command again.");
                RequireChangeAuthority(model, by);
                if (recover is not null && !CanRecoverEffect(model, by))
                    throw new ProviderRefusedException("Recover the exact held effect from a current human operator's admitted signing session.");
            }

            (RecordEnvelope? operation, Problem problem) = RecordHeldEffectCore(by, configuration.Product.Reference, intent,
                configuration.Destination, Prepare, replacing, model =>
                {
                    ValidateRecovery(model);
                    if (replacing is not null && replacing.By != by
                        && !CanRecoverInterruptedEffect(model, by, DispositionOf(model, replacing)))
                        throw new ProviderRefusedException("Only the author or a current human operator recovering the exact interrupted replacement can prepare this hold.");
                    if (replacing is not null && (recover is not null || EffectReviewPolicy.RequiresLocalSource(replacing)))
                    {
                        if (!ReferenceEquals(Providers.EffectHold(action), producer) || ReviewProviderFor(replacing) is not { } policy)
                            throw new ProviderRefusedException(missingPolicy);
                        if (policy.CheckRepreparation(this, model, replacing, localSource).Problem is { } unavailable)
                            throw new ProviderRefusedException(unavailable);
                    }
                    RequireCurrentChangeDeclaration(model, configuration, keepAdmittedProvider: true);
                    string ownIdentity = intent["identity"]!.GetValue<string>();
                    string? replacingIdentity = replacing is null ? null : EstateModel.BodyString(replacing, "identity");
                    if (UnresolvedChange(model, configuration, action, branch, ownIdentity, replacingIdentity) is not null)
                        throw new ProviderRefusedException("An earlier effect still holds this branch. Check its recorded operation before requesting a new head.");
                    if (replacing is null && settledAttempt is null && model.Current("operation")
                        .Any(operation => EstateModel.BodyString(operation, "identity") == ownIdentity))
                        throw new ProviderRefusedException("The same effect was recorded during preparation. Refresh its held operation.");
                }, settledAttempt, renderOnly: renderOnly, exactRecovery: recover is not null, validateRecovery: ValidateRecovery, initialHold: true);
            if (operation is null) return ChangeProblem(problem.Code, problem.Message) with { Problem = problem };
            BeforeHeldChangeResponse?.Invoke(operation);
            ChangeResponse response = HeldChangeResponse(session.Load(), operation);
            if (response.Operation is { } current)
                ClientOperationActivity.Wrote(current.Id, response.Message);
            return response;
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
