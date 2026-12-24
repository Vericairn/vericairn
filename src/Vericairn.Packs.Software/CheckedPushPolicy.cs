// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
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
        if (RequiresStatus(declaration) && !NamesStatus(declaration)) throw new ProviderRefusedException(StatusMissing + ".");
    }

    private const string StatusMissing = "The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks";
    private const string QueueJobMissing = $"The repository requires the checked-push status in its merge queue. Add {CheckedPushStatus.QueueCheck} to the declaration's queueChecks.";

    private static bool NamesStatus(ProductChangeDeclaration declaration) => declaration.RequiredChecks.Contains(CheckedPushStatus.Context, StringComparer.Ordinal);
    private static bool DeclaresQueue(JsonElement declaration) => declaration.TryGetProperty("mergeQueue", out JsonElement queue) && queue.ValueEquals("required");
    private static bool NamesQueueJob(JsonElement declaration) => declaration.TryGetProperty("queueChecks", out JsonElement names)
        && names.EnumerateArray().Any(name => name.ValueEquals(CheckedPushStatus.QueueCheck));

    // From FIX-273: refuses what no host can satisfy, before anything is signed: a required status that the entry does not name, and a declared
    // queue without the job that verifies the status there, which a direct route does not satisfy either. Nobody has read the host yet, so the
    // words cover a target with a merge queue and one without. A merge reads the host and answers for that one.
    public CheckedChangeAdvice Advise(ProductChangeDeclaration declaration, bool queueSeen)
    {
        if (!RequiresStatus(declaration)) return new(true);
        const string job = CheckedPushStatus.QueueCheck, takeOut = "If the target has no merge queue, take mergeQueue and queueChecks out";
        bool status = NamesStatus(declaration), queue = DeclaresQueue(declaration.Entry), covered = !queue || NamesQueueJob(declaration.Entry);
        string? missing = !status ? StatusMissing + (covered ? "" : $" and {job} to its queueChecks") + ", or relax its hostStatus with an earlier decision."
            : covered ? null : QueueJobMissing;
        string? route = !queue ? (queueSeen ? "The target has a merge queue, so" : "If the target has a merge queue,") + $" the status also needs mergeQueue: required, and {job} in queueChecks."
            : queueSeen ? null : takeOut + (covered ? "." : " instead.");
        string rule = queueSeen ? "the queue job " + job
            : queue ? $"the queue job {job}, or {CheckedPushStatus.Context} without a merge queue" : $"{CheckedPushStatus.Context}, or with a merge queue the job {job}";
        string words = string.Join(' ', new[] { missing, route }.Where(text => text is not null));
        return new(missing is null, words.Length == 0 ? null : words, rule);
    }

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
                + " Take mergeQueue and queueChecks out of the declaration, or require the queue on the host.");
        if (!status) return null;
        if (queued && !NamesQueueJob(declaration)) throw new ProviderRefusedException(QueueJobMissing);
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
