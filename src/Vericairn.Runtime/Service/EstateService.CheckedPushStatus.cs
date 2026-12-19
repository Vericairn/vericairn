// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string PushStatusObservation = "push-status";
    private const string StatusEvidence = "Request success for vericairn/checked-push on this push's exact head.";

    private static bool RequiresCheckedPushStatus(ChangeConfiguration configuration) => RequiresCheckedPushStatus(configuration.Declaration);

    private static bool RequiresCheckedPushStatus(ProductChangeDeclaration declaration) =>
        declaration.IsLegacy
            ? declaration.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal)
            : !CheckedPushStatusRelaxed(declaration);

    private static bool CheckedPushStatusRelaxed(ProductChangeDeclaration declaration) =>
        declaration.Entry.TryGetProperty("settings", out JsonElement settings) && ChangeText(settings, "hostStatus") == "none";

    private static void RecordCheckedPushRelaxation(ChangeClaim claim)
    {
        if (!CheckedPushStatusRelaxed(claim.Configuration.Declaration)) return;
        JsonElement relaxation = claim.Configuration.Declaration.Entry.GetProperty("relaxations").EnumerateArray()
            .Single(item => ChangeText(item, "setting") == "hostStatus");
        AddCheckedPushEvidence(claim, ChangeText(relaxation, "reason")!, "hostStatus:none under decision " + ChangeText(relaxation, "decision"));
    }

    private void RecordCheckedPushRequest(ChangeClaim claim)
    {
        if (!RequiresCheckedPushStatus(claim.Configuration)) return;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (model.ById.TryGetValue(claim.Written.Id, out var current)
                && ChangeText(current.Body.GetProperty("target"), "branch") != claim.Configuration.Target
                && PushCoverage.CompleteWhenObserved(model, current, claim.Configuration.Target)
                && PushCoverage.DispatchedRange(model, current))
                AddCheckedPushEvidence(claim, StatusEvidence);
        }
    }

    private static void AddCheckedPushEvidence(ChangeClaim claim, string summary, string? location = null)
    {
        JsonArray evidence = claim.Body["evidence"]!.AsArray();
        if (evidence.Any(entry => entry?["summary"]?.GetValue<string>() == summary && entry?["location"]?.GetValue<string>() == location)) return;
        var item = new JsonObject { ["summary"] = summary };
        if (location is not null) item["location"] = location;
        evidence.Add(item);
    }

    private string? SetObservedCheckedPushStatus(ChangeClaim claim)
    {
        if (!RequiresCheckedPushStatus(claim.Configuration)) return null;
        const string unconfirmed = " The checked-push host status was not confirmed. Observe the push again to set it.";
        lock (gate)
        {
            EstateModel model = session.Load();
            if (!model.ById.TryGetValue(claim.Written.Id, out var push)
                || ChangeText(push.Body.GetProperty("target"), "branch") == claim.Configuration.Target
                || !PushCoverage.Complete(model, push, claim.Configuration.Target) || !PushCoverage.DispatchedRange(model, push)) return null;
        }

        // Publish only after the exact head and the complete push are both recorded. A lost or refused
        // status request has its own recorded outcome and leaves the original push settled.
        if (ClientOperationActivity.StopRequested) return unconfirmed;
        try
        {
            ExpectPresence(claim.By, ObservationPresence(OperationKey(EstateServiceValues.Element(claim.Body)), PushStatusObservation),
                "the complete push is recorded, so its checked-push status is set on the exact head");
            PresenceEffectAhead();
            bool set = ObserveChange(claim, PushStatusObservation, observation =>
            {
                AddCheckedPushEvidence(observation, StatusEvidence);
                try
                {
                    lock (gate)
                    {
                        RequireChangeAuthority(claim.By);
                        RequireCurrentChangeDeclaration(session.Load(), claim.Configuration);
                    }
                    claim.Configuration.Provider.SetCheckedPushStatus(claim.Configuration.Destination, claim.Head);
                    AddCheckedPushEvidence(observation, "The host confirmed success for vericairn/checked-push.");
                    observation.Body["target"]!["state"] = "set";
                    return true;
                }
                catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
                    or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException)
                {
                    AddCheckedPushEvidence(observation, "The host status request could not be confirmed.");
                    observation.Body["target"]!["state"] = "unconfirmed";
                    observation.Body["target"]!["complete"] = "false";
                    return false;
                }
            }, out _);
            return set ? null : unconfirmed;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or ChangeWriteException
            or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            return unconfirmed;
        }
    }

    private static IReadOnlyList<ChangeCheck> MergeHeadChecks(ChangeConfiguration configuration, string head, IReadOnlyList<ChangeCheck> checks, bool queued)
    {
        bool skipQueueJob = queued && RequiresCheckedPushStatus(configuration);
        bool ignoreStatus = CheckedPushStatusRelaxed(configuration.Declaration) && !configuration.Required.Contains(CheckedPushStatus.Context, StringComparer.Ordinal);
        if (!ignoreStatus && !skipQueueJob) return checks;
        return [.. checks.Where(check => !(skipQueueJob && check.Name == CheckedPushStatus.QueueCheck
                && check.Head == head && check.Status == "completed" && check.Conclusion == "skipped")
            && !(ignoreStatus && check.Name == CheckedPushStatus.Context && check.IsCommitStatus))];
    }

    private static void RequireCheckedPushStatusDeclaration(ChangeConfiguration configuration)
    {
        if (RequiresCheckedPushStatus(configuration) && !configuration.Required.Contains(CheckedPushStatus.Context, StringComparer.Ordinal))
            throw new ProviderRefusedException("The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks.");
    }

    private static IReadOnlyList<string> MergeHeadRefusals(ChangeConfiguration configuration, string head, IReadOnlyList<ChangeCheck> checks, bool complete)
    {
        IReadOnlyList<string> refused = ChangeGate.Refusals(head, configuration.Required, checks, complete);
        if (!RequiresCheckedPushStatus(configuration) || checks.Any(check => check.Name == CheckedPushStatus.Context
            && check.IsCommitStatus && check.Head == head && check.Status == "completed" && check.Conclusion == "success")) return refused;
        return [.. refused, "The host has no successful vericairn/checked-push commit status for the exact pull-request head."];
    }

    private static void ValidateCheckedPushHost(ChangeClaim claim, bool queued)
    {
        if (!RequiresCheckedPushStatus(claim.Configuration)) return;
        JsonElement declaration = claim.Configuration.Declaration.Entry;
        if (!queued && ChangeText(declaration, "mergeQueue") == "required")
            throw new ProviderRefusedException("The declaration requires a merge queue with the checked-push job, but the target rules do not require a queue.");
        if (queued && (!declaration.TryGetProperty("queueChecks", out JsonElement names)
            || !names.EnumerateArray().Any(name => name.ValueEquals(CheckedPushStatus.QueueCheck))))
            throw new ProviderRefusedException($"The repository requires the checked-push status in its merge queue. Add {CheckedPushStatus.QueueCheck} to the declaration's queueChecks.");
        CheckedPushRulesObservation rules = claim.Configuration.Provider.ObserveCheckedPushRules(claim.Configuration.Destination, claim.Configuration.Target);
        string context = queued ? CheckedPushStatus.QueueCheck : CheckedPushStatus.Context;
        if (!rules.Complete || rules.MergeQueueRequired != queued || !rules.RequiredChecks.Contains(context, StringComparer.Ordinal))
            throw new ProviderRefusedException($"The observed target rules must require '{context}' on this merge route. No merge was requested.");
        if (queued && rules.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal))
            throw new ProviderRefusedException("The target rules require vericairn/checked-push on the merge group itself. The queue job must verify that status at each pull request's head. No merge was requested.");
        AddCheckedPushEvidence(claim, $"The observed target rules require '{context}' on this merge route.");
    }

    private static IReadOnlyList<string> TargetRunRefusals(ProductChangeDeclaration declaration, bool queued, string head, IReadOnlyList<ChangeCheck> checks)
    {
        bool hostStatus = RequiresCheckedPushStatus(declaration);
        IReadOnlyList<string> required = hostStatus ? [.. declaration.RequiredChecks.Where(name => name != CheckedPushStatus.Context)] : declaration.RequiredChecks;
        if (!queued) return ChangeGate.Refusals(head, required, checks, complete: true, requireDeclared: !hostStatus);
        if (hostStatus && !required.Contains(CheckedPushStatus.QueueCheck, StringComparer.Ordinal)) required = [.. required, CheckedPushStatus.QueueCheck];
        return ChangeGate.QueuedRefusals(head, required, checks, complete: true);
    }

    private static void RecordQueueWorkflowChange(ChangeClaim merge, string pullRequest)
    {
        bool? changed = TryObserveChangeFact(() => merge.Configuration.Provider.ObserveQueueWorkflowChange(merge.Configuration.Destination, pullRequest, merge.Head));
        string? summary = changed switch
        {
            true => $"Pull request {pullRequest} at `{merge.Head}` changes the checked-push queue workflow.",
            null => "Whether the pinned pull request changes the checked-push queue workflow could not be observed.",
            false => null,
        };
        if (summary is not null) merge.Body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = summary });
    }

    private static T TryObserveChangeFact<T>(Func<T> observe)
    {
        try { return observe(); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
            or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException) { return default!; }
    }
}
