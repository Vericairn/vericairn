// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;

namespace Vericairn.Runtime.Providers;

/// <summary>A named check as the host observed it, bound to the commit it tested.</summary>
public sealed record ChangeCheck(string Name, string Head, string Status, string? Conclusion)
{
    /// <summary>Whether the host reported a commit status rather than a check run.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCommitStatus { get; init; }
}

/// <summary>The host commit status and the queue job that checks it for each pull request in a group.</summary>
public static class CheckedPushStatus
{
    /// <summary>The context written to an exact checked-push head.</summary>
    public const string Context = "vericairn/checked-push";

    /// <summary>The exact check name of the job that verifies queue members.</summary>
    public const string QueueCheck = "vericairn-checked-push";
}

/// <summary>The active target rules relevant to the ordinary checked-push status.</summary>
public sealed record CheckedPushRulesObservation(bool Complete, IReadOnlyList<string> RequiredChecks, bool MergeQueueRequired);

/// <summary>One first-parent commit on the target, with the queue workflow compared to its first parent.</summary>
public sealed record TargetHistoryCommit(string Commit, bool QueueWorkflowChanged);

/// <summary>A pinned first-parent interval, oldest first, with the baseline excluded and <see cref="Head"/> included.</summary>
public sealed record TargetHistoryObservation(string Head, IReadOnlyList<TargetHistoryCommit> Commits, bool Complete = true);

/// <summary>The repository host's observed visibility, or an incomplete observation.</summary>
public enum RepositoryVisibility
{
    /// <summary>The provider could not establish visibility.</summary>
    Unavailable,
    /// <summary>The host reports a private repository.</summary>
    Private,
    /// <summary>The host restricts access to its organization or enterprise.</summary>
    Internal,
    /// <summary>The host reports a public repository.</summary>
    Public,
}

/// <summary>A pull request and the check inventory when requested. Incomplete observations never authorize a merge.</summary>
public sealed record PullRequestObservation(string Number, string Branch, string Target, string Head, string State,
    string? MergeCommit, IReadOnlyList<ChangeCheck> Checks, bool Complete = true)
{
    /// <summary>
    /// The pull request's title as the host reports it, which the message of its merge commit carries (CODE-81); null when the provider
    /// does not report it.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>The exact commit the target branch holds when the host observes the pull request.</summary>
    public string? TargetHead { get; init; }

    /// <summary>
    /// The pull request's description as the host reports it, which a merge queue's merge commit may carry where the repository's
    /// setting adds it (CODE-81); null when the provider does not report it.
    /// </summary>
    public string? Body { get; init; }
}

/// <summary>The target branch's push runs at the exact merge commit, including their jobs.</summary>
public sealed record TargetObservation(string Branch, string Head, IReadOnlyList<ChangeCheck> Checks, bool Complete = true)
{
    /// <summary>
    /// For a commit a merge queue landed inside a group of changes without a run of its own: the head commit of the group that
    /// landed it, the commit the queue moved the branch to, whose runs <see cref="Checks"/> then are (CODE-71). Null otherwise.
    /// </summary>
    public string? Group { get; init; }
}

/// <summary>The provider's receipt. Missing identities remain uncertain until observed.</summary>
public sealed record ChangeReceipt(string? PullRequest = null, string? MergeCommit = null)
{
    /// <summary>The observed target branch of the merge commit, or null when the receipt does not confirm it.</summary>
    public string? Target { get; init; }
}

/// <summary>
/// Whether the target branch requires every merge to go through its merge queue, and the pull request's place in that queue, as the
/// host observed it (CODE-71). An incomplete observation never authorizes a merge or settles a queued one.
/// </summary>
/// <param name="Required">The target branch requires merging through its merge queue.</param>
/// <param name="State">
/// <c>absent</c> when the pull request is not in the queue and the host reports no removal that took it out unmerged: none, or, from
/// 0.9.5 (FIX-173), one the host records because the queue merged it, while its pull request may not read merged yet; <c>queued</c>
/// while it waits or its group runs; <c>unmergeable</c> while it is still listed but the queue found it cannot merge; <c>failed</c> when
/// the queue took it out for a failure, as of checks or a conflict; <c>removed</c> when it left the queue unmerged otherwise.
/// </param>
/// <param name="Head">The pull request's own head commit, read together with its place in the queue; never the queue's group commit.</param>
/// <param name="Reason">The host's reason for its latest removal from the queue, as a short upper-case token, when the host gives one.</param>
/// <param name="Complete">False when the host could not be observed completely.</param>
public sealed record MergeQueueObservation(bool Required, string State, string? Head = null, string? Reason = null, bool Complete = true)
{
    /// <summary>The states a pull request can have in a merge queue.</summary>
    public static readonly IReadOnlyList<string> States = ["absent", "queued", "unmergeable", "failed", "removed"];

    /// <summary>The head commit of the merge group the queue built for the pull request, when it has built one; it is not the pull request's head.</summary>
    public string? Group { get; init; }

    /// <summary>When the host recorded the latest removal from the queue that <see cref="State"/> reports, when it says.</summary>
    public DateTimeOffset? RemovedAt { get; init; }
}

/// <summary>
/// Pull requests, contract version 1. Every observation is complete or explicitly incomplete. Implementations merge with an
/// atomic expected-head condition, never auto-merge later, and never read credentials. The host records intent before calling.
/// </summary>
public interface IPullRequestProvider
{
    /// <summary>The version implemented by every provider.</summary>
    const string Contract = "vericairn.provider.pull-request/1";

    /// <summary>The stable provider id recorded with each operation.</summary>
    string Provider { get; }

    /// <summary>The capabilities and repository location keys this provider serves.</summary>
    ProviderDescriptor Descriptor { get; }

    /// <summary>The credential-free git transport address for the declared destination.</summary>
    string PushRemote(string destination);

    /// <summary>Reads the host's visibility. An unsupported or incomplete observation never permits a checked push.</summary>
    RepositoryVisibility ObserveRepositoryVisibility(string destination) => RepositoryVisibility.Unavailable;

    /// <summary>Opens a pull request from an already pushed branch at the expected head.</summary>
    ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body);

    /// <summary>Observes the pull request, or null when it is absent. A branch may be used to reconcile an unacknowledged opening.</summary>
    PullRequestObservation? Observe(string destination, string numberOrBranch);

    /// <summary>Reads the pull request's facts to reconcile a merge already attempted. The check inventory may be omitted.</summary>
    PullRequestObservation? ObserveOutcome(string destination, string numberOrBranch) => Observe(destination, numberOrBranch);

    /// <summary>Merges immediately only if the pull request still has this head; an ambiguous receipt throws uncertainty.</summary>
    ChangeReceipt Merge(string destination, string number, string head);

    /// <summary>
    /// As <see cref="Merge(string, string, string)"/>, creating the merge commit with exactly this message, its first line the commit's
    /// title and the rest its body (CODE-81): the message the runtime checked against the estate's blocked terms. A provider that does
    /// not override this merges with the host's own message, which the runtime composes the same way but cannot hold the host to.
    /// </summary>
    ChangeReceipt Merge(string destination, string number, string head, string message) => Merge(destination, number, head);

    /// <summary>Observes push runs on the target branch at the merge commit, never the branch's latest commit.</summary>
    TargetObservation ObserveTarget(string destination, string branch, string commit);

    /// <summary>
    /// Observes whether the pull request's target branch requires a merge queue, and the pull request's place in it (CODE-71). A
    /// provider that does not override this reports that no queue is required, so merges go through <see cref="Merge(string, string, string)"/> as before.
    /// </summary>
    MergeQueueObservation ObserveQueue(string destination, string number) => new(false, "absent");

    /// <summary>
    /// Enqueues the pull request into its target branch's required merge queue only if it still has this head, never a later or
    /// automatic merge of another head; an ambiguous receipt throws uncertainty. The queue merges it later; its outcome is observed
    /// with <see cref="ObserveQueue"/> and <see cref="Observe"/>. A provider that does not override this refuses before any request.
    /// </summary>
    ChangeReceipt Enqueue(string destination, string number, string head) =>
        throw new ProviderRefusedException("This pull-request provider cannot enqueue into a merge queue; nothing was requested.");

    /// <summary>
    /// Observes the runs of exactly the commit a merge queue merged: the queue's own runs of that commit (event merge_group) as well as
    /// the branch's push runs, never a newer commit's run. A commit the queue landed inside a group has no run of its own; then the
    /// runs are those of the group's head commit, the commit the queue moved the branch to, named as <see cref="TargetObservation.Group"/>,
    /// or none when that group cannot be established. A provider that does not override this reads the push runs alone.
    /// </summary>
    TargetObservation ObserveQueuedTarget(string destination, string branch, string commit) => ObserveTarget(destination, branch, commit);

    /// <summary>
    /// When the checked-push queue job is required, its evidence must come from the declared queue workflow at the exact landing
    /// or its verified group head. Providers without this observation cannot confirm that job.
    /// </summary>
    TargetObservation ObserveQueuedTarget(string destination, string branch, string commit, bool requireCheckedPushJob) =>
        requireCheckedPushJob ? new(branch, commit, [], Complete: false) : ObserveQueuedTarget(destination, branch, commit);

    /// <summary>Sets the fixed success status on the exact commit of an observed complete checked push.</summary>
    void SetCheckedPushStatus(string destination, string head) =>
        throw new ProviderRefusedException("This pull-request provider cannot set the checked-push status.");

    /// <summary>Observes the host's relevant required checks and queue rule on the exact target branch.</summary>
    CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) => new(false, [], false);

    /// <summary>Observes the repository's own public, private or internal visibility, or null if unavailable.</summary>
    string? ObserveVisibility(string destination) => null;

    /// <summary>Observes whether the given pull request at its exact head changes the queue workflow. Null means unavailable.</summary>
    bool? ObserveQueueWorkflowChange(string destination, string number, string head) => null;

    /// <summary>
    /// Reads the target's first-parent history from the exclusive baseline to the target's observed tip or the named commit on that
    /// history. An incomplete read establishes no audited interval.
    /// </summary>
    TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
        CancellationToken cancellationToken = default) =>
        new(through ?? baseline, [], false);
}

/// <summary>An independent in-memory implementation for conformance tests; qualifies no external service.</summary>
public sealed class MemoryPullRequestProvider : IPullRequestProvider
{
    private readonly object gate = new();
    private readonly Dictionary<string, PullRequestObservation> pulls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TargetObservation> targets = new(StringComparer.Ordinal);
    private readonly HashSet<(string Destination, string Head)> publishedStatuses = [];
    private readonly Dictionary<(string Destination, string Branch, string Baseline, string? Through), TargetHistoryObservation> histories = [];
    private int nextNumber;

    /// <inheritdoc />
    public string Provider => "memory-pull-requests";

    /// <inheritdoc />
    public ProviderDescriptor Descriptor { get; } = new("memory-pull-requests", IPullRequestProvider.Contract, "implemented",
        ["open", "observe", "merge", "observe-target", "enqueue", "observe-queue", "set-checked-push-status", "observe-target-history", "observe-visibility"],
        ["In-memory conformance implementation; no external effects."], Locations: ["github"]);

    private readonly Dictionary<string, MergeQueueObservation> queue = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TargetObservation> queuedTargets = new(StringComparer.Ordinal);

    /// <summary>Whether every target branch requires its merge queue, refusing a direct merge (CODE-71).</summary>
    public bool QueueRequired { get; set; }

    /// <summary>The checks assigned to the next opening.</summary>
    public IReadOnlyList<ChangeCheck> Checks { get; set; } = [];

    /// <summary>The current target head reported in pull request observations, when known.</summary>
    public string? TargetHead { get; set; }

    /// <summary>The visibility reported by this stand-in.</summary>
    public RepositoryVisibility HostVisibility { get; set; } = RepositoryVisibility.Private;

    /// <summary>The commit produced by the next merge.</summary>
    public string MergeCommit { get; set; } = new('b', 40);

    /// <summary>The number of pull-request openings, merges and enqueues requested.</summary>
    public int Effects { get; private set; }

    /// <summary>The number of requests to set the checked-push commit status.</summary>
    public int StatusRequests { get; private set; }

    /// <summary>The target rules supplied by the fixture, or null when they are unavailable.</summary>
    public CheckedPushRulesObservation? CheckedPushRules { get; set; }

    /// <summary>The visibility supplied by the fixture, or null when it is unavailable.</summary>
    public string? Visibility { get; set; }

    /// <summary>Whether the fixture reports a queue workflow change at the observed pull request's exact head.</summary>
    public bool? QueueWorkflowChanged { get; set; }

    /// <inheritdoc />
    public string PushRemote(string destination) => "https://example.invalid/" + destination;

    /// <inheritdoc />
    public RepositoryVisibility ObserveRepositoryVisibility(string destination) => HostVisibility;

    /// <inheritdoc />
    public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body)
    {
        lock (gate)
        {
            if (Observe(destination, branch) is not null) throw new ProviderRefusedException("A pull request already exists for this branch.");
            string number = (++nextNumber).ToString(System.Globalization.CultureInfo.InvariantCulture);
            pulls[destination + "#" + number] = new(number, branch, target, head, "open", null, Checks.ToArray()) { Title = title, Body = body };
            Effects++;
            return new(number);
        }
    }

    /// <inheritdoc />
    public PullRequestObservation? Observe(string destination, string numberOrBranch)
    {
        lock (gate)
        {
            PullRequestObservation? observation = pulls.TryGetValue(destination + "#" + numberOrBranch, out PullRequestObservation? pull) ? pull
                : pulls.Where(p => p.Key.StartsWith(destination + "#", StringComparison.Ordinal)).Select(p => p.Value)
                    .SingleOrDefault(p => p.Branch == numberOrBranch);
            if (observation is null) return null;
            if (TargetHead is not null) observation = observation with { TargetHead = TargetHead };
            if (!publishedStatuses.Contains((destination, observation.Head))) return observation;
            return observation with { Checks = PublishedChecks(observation) };
        }
    }

    private static ChangeCheck[] PublishedChecks(PullRequestObservation observation) =>
        [.. observation.Checks.Where(check => !(check.IsCommitStatus && check.Name == CheckedPushStatus.Context && check.Head == observation.Head)),
            new(CheckedPushStatus.Context, observation.Head, "completed", "success") { IsCommitStatus = true }];

    /// <summary>Supplies an observation, including a moved head or a failure.</summary>
    public void Set(string destination, PullRequestObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        lock (gate)
        {
            pulls[destination + "#" + observation.Number] = observation;
            if (int.TryParse(observation.Number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number))
                nextNumber = Math.Max(nextNumber, number);
        }
    }

    /// <summary>Supplies the target branch's observed run.</summary>
    public void SetTarget(string destination, TargetObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        lock (gate) targets[destination + "#" + observation.Branch + "#" + observation.Head] = observation;
    }

    /// <inheritdoc />
    public ChangeReceipt Merge(string destination, string number, string head)
    {
        lock (gate)
        {
            if (QueueRequired) throw new ProviderRefusedException("The target branch requires its merge queue; nothing was merged.");
            PullRequestObservation? pull = Observe(destination, number);
            if (pull is null || pull.State != "open" || pull.Head != head)
                throw new ProviderRefusedException("The pull request is absent, closed or its head moved.");
            pulls[destination + "#" + number] = pull with { State = "merged", MergeCommit = MergeCommit };
            Effects++;
            return new(number, MergeCommit) { Target = pull.Target };
        }
    }

    /// <summary>The message the last merge with a message created its merge commit with, or null (CODE-81).</summary>
    public string? MergeMessage { get; private set; }

    /// <inheritdoc />
    public ChangeReceipt Merge(string destination, string number, string head, string message)
    {
        lock (gate)
        {
            ChangeReceipt receipt = Merge(destination, number, head);
            MergeMessage = message;
            return receipt;
        }
    }

    /// <inheritdoc />
    public TargetObservation ObserveTarget(string destination, string branch, string commit)
    {
        lock (gate) return targets.GetValueOrDefault(destination + "#" + branch + "#" + commit) ?? new(branch, commit, []);
    }

    /// <inheritdoc />
    public MergeQueueObservation ObserveQueue(string destination, string number)
    {
        lock (gate)
        {
            string? head = pulls.GetValueOrDefault(destination + "#" + number)?.Head;
            return queue.GetValueOrDefault(destination + "#" + number) is { } place ? place with { Required = QueueRequired, Head = head } : new(QueueRequired, "absent", head);
        }
    }

    /// <inheritdoc />
    public ChangeReceipt Enqueue(string destination, string number, string head)
    {
        lock (gate)
        {
            PullRequestObservation? pull = Observe(destination, number);
            if (!QueueRequired) throw new ProviderRefusedException("The target branch has no merge queue; nothing was enqueued.");
            if (pull is null || pull.State != "open" || pull.Head != head)
                throw new ProviderRefusedException("The pull request is absent, closed or its head moved.");
            if (queue.GetValueOrDefault(destination + "#" + number) is { State: "queued" or "unmergeable" })
                throw new ProviderRefusedException("The pull request is already in the merge queue.");
            // As a host reports it, the entry's group commit is the commit the queue would move the branch to, not the pull request's head.
            queue[destination + "#" + number] = new(true, "queued", head) { Group = MergeCommit };
            Effects++;
            return new(number);
        }
    }

    /// <summary>
    /// Settles a queued pull request as its merge queue would (CODE-71): <c>merged</c> merges it at <see cref="MergeCommit"/>;
    /// <c>unmergeable</c> keeps it listed as unable to merge; <c>failed</c> or <c>removed</c> takes it out unmerged, with an optional host
    /// reason, the removal dated <paramref name="at"/> or now; <c>absent</c> takes it out with no removal reported, as a host shows a
    /// change it has just merged before its pull request reads merged.
    /// </summary>
    public void SettleQueue(string destination, string number, string outcome, string? reason = null, DateTimeOffset? at = null)
    {
        lock (gate)
        {
            string key = destination + "#" + number;
            if (queue.GetValueOrDefault(key) is not { State: "queued" or "unmergeable" } place) throw new InvalidOperationException("The pull request is not in the merge queue.");
            PullRequestObservation pull = pulls[key];
            switch (outcome)
            {
                case "merged":
                    pulls[key] = pull with { State = "merged", MergeCommit = MergeCommit };
                    queue.Remove(key);
                    break;
                case "unmergeable":
                    queue[key] = place with { State = "unmergeable" };
                    break;
                case "failed" or "removed":
                    queue[key] = new(true, outcome, null, reason) { RemovedAt = at ?? DateTimeOffset.UtcNow };
                    break;
                case "absent":
                    queue.Remove(key);
                    break;
                default:
                    throw new ArgumentException("A merge queue merges, finds unmergeable, fails or removes a pull request, or drops it unreported.", nameof(outcome));
            }
        }
    }

    /// <summary>Supplies the runs of a commit a merge queue moved the target branch to, its queue's runs among them.</summary>
    public void SetQueuedTarget(string destination, TargetObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        lock (gate) queuedTargets[destination + "#" + observation.Branch + "#" + observation.Head] = observation;
    }

    /// <inheritdoc />
    public TargetObservation ObserveQueuedTarget(string destination, string branch, string commit)
    {
        lock (gate) return queuedTargets.GetValueOrDefault(destination + "#" + branch + "#" + commit) ?? ObserveTarget(destination, branch, commit);
    }

    /// <inheritdoc />
    public void SetCheckedPushStatus(string destination, string head)
    {
        if (!Patterns.Commit.IsMatch(head)) throw new ProviderRefusedException("An exact commit is required.");
        lock (gate)
        {
            publishedStatuses.Add((destination, head));
            StatusRequests++;
        }
    }

    /// <inheritdoc />
    public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) =>
        CheckedPushRules ?? new(false, [], false);

    /// <inheritdoc />
    public string? ObserveVisibility(string destination) => Visibility;

    /// <inheritdoc />
    public bool? ObserveQueueWorkflowChange(string destination, string number, string head) =>
        Observe(destination, number) is { Complete: true } pull && pull.Number == number && pull.Head == head ? QueueWorkflowChanged : null;

    /// <summary>Supplies a first-parent observation for the exact destination, branch and range.</summary>
    public void SetTargetHistory(string destination, string branch, string baseline, TargetHistoryObservation observation, string? through = null)
    {
        ArgumentNullException.ThrowIfNull(observation);
        lock (gate) histories[(destination, branch, baseline, through)] = observation;
    }

    /// <inheritdoc />
    public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
        CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!cancellationToken.IsCancellationRequested && histories.TryGetValue((destination, branch, baseline, through), out TargetHistoryObservation? history))
                return history;
            return new(through ?? baseline, [], false);
        }
    }
}
