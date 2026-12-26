// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Packs.Software;

/// <summary>The host commit status and the queue job that checks it for each pull request in a group.</summary>
public static class CheckedPushStatus
{
    /// <summary>The context written to the exact checked-push head.</summary>
    public const string Context = CheckedChangeFacade.LegacyStatusContext;

    /// <summary>The exact check name of the job that verifies queue members.</summary>
    public const string QueueCheck = "vericairn-checked-push";

    /// <summary>The workflow that produces the queue's status verification job.</summary>
    public const string QueueWorkflow = ".github/workflows/vericairn-checked-push.yml";
}

/// <summary>The observed active rules relevant to checked-push status.</summary>
public sealed record CheckedPushRulesObservation(bool Complete, IReadOnlyList<string> RequiredChecks, bool MergeQueueRequired);

/// <summary>The complete reported inventory and the independently source-qualified queue job reports.</summary>
public sealed record CheckedPushQueueObservation(TargetObservation Observation, IReadOnlyList<ChangeCheck> QualifiedChecks);

/// <summary>Software Domain Pack provider operations for checked-push status.</summary>
public interface ICheckedPushProvider : IPullRequestProvider
{
    ICheckedChangeCheckPolicy? IPullRequestProvider.CheckedChangePolicy => CheckedPushPolicy.Instance;

    /// <summary>Sets the fixed success status on the exact observed commit.</summary>
    void SetCheckedPushStatus(string destination, string head);

    /// <summary>Observes the required checks and queue rule on the exact target branch.</summary>
    CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch);

    /// <summary>Reads the exact landing with independently qualified job evidence.</summary>
    CheckedPushQueueObservation ObserveCheckedPushQueueTarget(string destination, string branch, string commit) =>
        new(new(branch, commit, [], Complete: false), []);

    /// <summary>Compares the queue workflow under the admitted pull request's exact head, target and base.</summary>
    bool? ObserveQueueWorkflowChange(string destination, string number, string head, string target, string? targetHead) => null;
}

internal sealed class CheckedPushPolicy : ICheckedChangeCheckPolicy, ICheckedChangeAdviser
{
    internal static CheckedPushPolicy Instance { get; } = new();

    private static readonly CheckedChangeObservation StatusObservation = new(
        PresenceSessionProtocol.CheckedPushStatusObservation,
        PresenceSessionProtocol.CheckedPushStatusLabel,
        PresenceSessionProtocol.CheckedPushStatusObservedAction,
        "push-head", 3,
        "Request success for vericairn/checked-push on this push's exact head.",
        "The host confirmed success for vericairn/checked-push.",
        "The host status request could not be confirmed.",
        " The checked-push host status was not confirmed. Observe the push again to set it.",
        (provider, destination, head) => CheckedProvider(provider).SetCheckedPushStatus(destination, head));

    public CheckedChangeObservation? PushObservation(ProductChangeDeclaration declaration) =>
        RequiresStatus(declaration) ? StatusObservation : null;

    public bool RequiresPushHandoff(ProductChangeDeclaration declaration) =>
        !declaration.IsLegacy || declaration.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal);

    public CheckedChangeRelaxation? CheckRelaxation(ProductChangeDeclaration declaration) =>
        SoftwareCheckedChangeSettings.From(declaration.Settings).HostStatusRequired ? null
            : declaration.Settings.Relaxations.Single(approval => approval.Setting == SoftwareCheckedChangeSettings.HostStatusSetting);

    private bool RequiresStatus(ProductChangeDeclaration declaration) =>
        RequiresPushHandoff(declaration) && CheckRelaxation(declaration) is null;

    private static IReadOnlyList<ChangeCheck> WithoutHostStatus(ProductChangeDeclaration declaration, string head,
        IReadOnlyList<ChangeCheck> checks, bool queued)
    {
        // Only the status verifier from its known workflow is covered by the job waiver.
        bool waiveQueueJob = queued && !declaration.RequiredChecks.Contains(CheckedPushStatus.QueueCheck, StringComparer.Ordinal)
            && !(declaration.Entry.TryGetProperty("queueChecks", out JsonElement names)
                && names.EnumerateArray().Any(name => name.ValueEquals(CheckedPushStatus.QueueCheck)));
        return [.. checks.Where(check => check.IsCommitStatus
            ? check.Name != CheckedPushStatus.Context
            : !(waiveQueueJob && check.Name == CheckedPushStatus.QueueCheck && check.Head == head
                && check.SourceIdentity == CheckedPushStatus.QueueWorkflow))];
    }

    public void RequireDeclaration(ProductChangeDeclaration declaration)
    {
        if (RequiresStatus(declaration) && !NamesStatus(declaration))
            throw new ProviderRefusedException("The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks.");
    }

    private static bool NamesStatus(ProductChangeDeclaration declaration) => declaration.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal);
    private static bool DeclaresQueue(JsonElement declaration) => declaration.TryGetProperty("mergeQueue", out JsonElement queue) && queue.ValueEquals("required");
    private static bool NamesQueueJob(JsonElement declaration) => declaration.TryGetProperty("queueChecks", out JsonElement names)
        && names.EnumerateArray().Any(name => name.ValueEquals(CheckedPushStatus.QueueCheck));

    // From FIX-273: refuses what no host can satisfy, before anything is signed: a required status that the entry does not name, and a declared
    // queue without the job that verifies the status there, which a direct route does not satisfy either. Nobody reads the host here, and an
    // earlier record cannot show that it still has its queue, so the words cover a target with a merge queue and one without. What they say of
    // the queue stands in rows of its own, since it holds for each way.
    public CheckedChangeAdvice Advise(ProductChangeDeclaration declaration)
    {
        bool relaxed = CheckRelaxation(declaration) is not null;
        if (!relaxed && !RequiresStatus(declaration)) return new(true);
        bool status = NamesStatus(declaration), queue = DeclaresQueue(declaration.Entry), job = NamesQueueJob(declaration.Entry);
        bool passes = relaxed || status && (!queue || job), unmarked = !passes && LacksOnlyTheMarker(declaration.Entry);
        const string queueNeeds = $"- A merge queue also needs mergeQueue: required, and its job, {CheckedPushStatus.QueueCheck}, ";
        string? withoutQueue = queue ? "- Without a merge queue take mergeQueue and queueChecks out." : null;
        if (relaxed || unmarked)
        {
            // The job reports itself as skipped on a pull request. A relaxed entry accepts that only where it declares the queue and not the job.
            string change = Rows(unmarked ? $"- Add {ReaderMarker}: true to settings." : null, queue && !job ? null : queueNeeds + "taken out of queueChecks.", withoutQueue);
            return new(relaxed, unmarked ? $"{ReaderMarker}: true, without which {HostStatus}: none does not count" : null, change);
        }
        string host = $" the status, make the host's rules for {declaration.Target} require it. With a queue: the job, once a workflow you add (see guide) reports it.";
        if (passes) return new(true, Change: Rows(queueNeeds + "in queueChecks.", withoutQueue), HostStep: "If you added" + host);
        return new(false, (status ? "the queue's job for the" : "the commit") + $" status {CheckedPushStatus.Context}",
            Rows($"- {(status ? "Keep that status in" : "Add that status to")} requiredChecks. Other pull requests get blocked.",
                $"- Or relax it: {HostStatus}: none and {ReaderMarker}: true in settings, a decision in relaxations (guide, step 1). Unchecked changes can land.",
                queueNeeds + "in queueChecks, or taken out if you relax.", withoutQueue),
            (status ? "If you keep" : "If you added") + host);

        static string Rows(params string?[] rows) => string.Join('\n', rows.Where(row => row is not null));
    }

    private const string HostStatus = SoftwareCheckedChangeSettings.HostStatusSetting;
    private const string ReaderMarker = CommitMessages.ReaderMarker;

    // Whether the entry relaxes the status with its reason and decision, and only the marker that puts a relaxation into effect is missing.
    private static bool LacksOnlyTheMarker(JsonElement entry) =>
        entry.TryGetProperty("settings", out JsonElement settings) && Text(settings, HostStatus) == "none" && !settings.TryGetProperty(ReaderMarker, out _)
        && entry.TryGetProperty("relaxations", out JsonElement relaxations)
        && relaxations.EnumerateArray().Any(item => Text(item, "setting") == HostStatus && Text(item, "reason") is not null && Text(item, "decision") is not null);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public IReadOnlyList<ChangeCheck> FilterHeadChecks(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool queued) =>
        CheckRelaxation(declaration) is not null ? WithoutHostStatus(declaration, head, checks, queued)
            : queued && RequiresStatus(declaration)
            ? [.. checks.Where(check => !(check.Name == CheckedPushStatus.QueueCheck && check.Head == head
                && check.Status == "completed" && check.Conclusion == "skipped"))]
            : checks;

    public IReadOnlyList<string> RefuseHead(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool complete)
    {
        IReadOnlyList<string> refused = ChangeGate.Refusals(head, declaration.RequiredChecks, checks, complete);
        if (!RequiresStatus(declaration) || checks.Any(check => check.Name == CheckedPushStatus.Context
            && check.IsCommitStatus && Passed(check, head))) return refused;
        return [.. refused, "The host has no successful vericairn/checked-push commit status for the exact pull-request head."];
    }

    public string? ValidateTarget(EstateService.ChangeConfiguration configuration, bool queued)
    {
        bool status = RequiresStatus(configuration.Declaration);
        JsonElement declaration = configuration.Declaration.Entry;
        if (!queued && DeclaresQueue(declaration))
            throw new ProviderRefusedException((status
                ? "The declaration requires a merge queue with the checked-push job, but the target rules do not require a queue."
                : "The declaration requires a merge queue, but the target rules do not require a queue.")
                + " Require the queue on the host, which also helps an action that has begun. For a later action you can instead take mergeQueue and queueChecks out of the declaration.");
        if (!status) return null;
        if (queued && !NamesQueueJob(declaration))
            throw new ProviderRefusedException($"The repository requires the checked-push status in its merge queue. Add {CheckedPushStatus.QueueCheck} to the declaration's queueChecks.");
        CheckedPushRulesObservation rules = CheckedProvider(configuration.Provider).ObserveCheckedPushRules(configuration.Destination, configuration.Target);
        string context = queued ? CheckedPushStatus.QueueCheck : CheckedPushStatus.Context;
        if (!rules.Complete || rules.MergeQueueRequired != queued || !rules.RequiredChecks.Contains(context, StringComparer.Ordinal))
            throw new ProviderRefusedException($"The observed target rules must require '{context}' on this merge route. No merge was requested.");
        if (queued && rules.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal))
            throw new ProviderRefusedException("The target rules require vericairn/checked-push on the merge group itself. The queue job must verify that status at each pull request's head. No merge was requested.");
        return $"The observed target rules require '{context}' on this merge route.";
    }

    public string? QueueEvidence(EstateService.ChangeConfiguration configuration, PullRequestObservation pull, string? targetHead)
    {
        if (!RequiresStatus(configuration.Declaration)) return null;
        bool? changed = null;
        try
        {
            if (configuration.Provider is ICheckedPushProvider provider)
                changed = provider.ObserveQueueWorkflowChange(configuration.Destination, pull.Number, pull.Head, configuration.Target, targetHead);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
            or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            // Missing workflow evidence is recorded with the merge.
        }
        return changed switch
        {
            true => $"Pull request {pull.Number} at `{pull.Head}` changes the checked-push queue workflow.",
            null => "Whether the pinned pull request changes the checked-push queue workflow could not be observed.",
            false => null,
        };
    }

    public CheckedChangeTargetObservation ObserveTarget(EstateService.ChangeConfiguration configuration, bool queued, string commit)
    {
        bool status = RequiresStatus(configuration.Declaration);
        CheckedPushQueueObservation? qualified = queued && status
            ? CheckedProvider(configuration.Provider).ObserveCheckedPushQueueTarget(configuration.Destination, configuration.Target, commit)
            : null;
        TargetObservation target = qualified?.Observation ?? (queued
            ? configuration.Provider.ObserveQueuedTarget(configuration.Destination, configuration.Target, commit)
            : configuration.Provider.ObserveTarget(configuration.Destination, configuration.Target, commit));
        string tested = queued ? target.Group ?? commit : commit;
        if (CheckRelaxation(configuration.Declaration) is not null)
            target = target with { Checks = WithoutHostStatus(configuration.Declaration, tested, target.Checks, queued) };
        string? qualifiedCheck = qualified?.QualifiedChecks.Any(check => check.Name == CheckedPushStatus.QueueCheck && Passed(check, tested)) == true
            ? CheckedPushStatus.QueueCheck : null;
        return new(target, qualifiedCheck);
    }

    public IReadOnlyList<string> RefuseTarget(ProductChangeDeclaration declaration, bool queued, string head,
        IReadOnlyList<ChangeCheck> checks, string? qualifiedCheck)
    {
        bool status = RequiresStatus(declaration);
        IReadOnlyList<string> required = status
            ? [.. declaration.RequiredChecks.Where(name => name != CheckedPushStatus.Context)] : declaration.RequiredChecks;
        if (!queued)
            return ChangeGate.Refusals(head, required, checks, complete: true, requireDeclared: !status);
        if (status && !required.Contains(CheckedPushStatus.QueueCheck, StringComparer.Ordinal)) required = [.. required, CheckedPushStatus.QueueCheck];
        IReadOnlyList<string> refused = ChangeGate.QueuedRefusals(head, required, checks, complete: true);
        if (status && qualifiedCheck != CheckedPushStatus.QueueCheck)
            refused = [.. refused, "The queue has no successful source-qualified checked-push job at the exact group head."];
        return refused;
    }

    private static bool Passed(ChangeCheck check, string head) =>
        check.Head == head && check.Status == "completed" && check.Conclusion == "success";

    private static ICheckedPushProvider CheckedProvider(IPullRequestProvider provider) => provider is ICheckedPushProvider checkedPush
        ? checkedPush : throw new ProviderRefusedException("This pull-request provider cannot verify the checked-push status.");
}
