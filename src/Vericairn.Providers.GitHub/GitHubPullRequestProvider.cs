// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

/// <summary>Pull requests over bounded gh processes using the user's own login. No credential or diagnostic output is retained.</summary>
public sealed partial class GitHubPullRequestProvider : ICheckedPushProvider, ITargetHistoryProvider
{
    private const string GitHubHost = "github.com";
    private readonly Func<ProcessStartInfo, CancellationToken, ProcessResult> run;
    private readonly TimeSpan targetHistoryRetryDelay;

    /// <summary>Each invocation has a two-minute deadline and bounded output.</summary>
    public GitHubPullRequestProvider() : this((info, cancellationToken) =>
        BoundedProcess.Run(info, TimeSpan.FromMinutes(2), cancellationToken: cancellationToken), TimeSpan.FromSeconds(1)) { }

    internal GitHubPullRequestProvider(Func<ProcessStartInfo, ProcessResult> run, TimeSpan targetHistoryRetryDelay = default)
        : this((info, _) => run(info), targetHistoryRetryDelay) { }

    private GitHubPullRequestProvider(Func<ProcessStartInfo, CancellationToken, ProcessResult> run, TimeSpan targetHistoryRetryDelay)
    {
        this.run = run;
        this.targetHistoryRetryDelay = targetHistoryRetryDelay;
    }

    /// <inheritdoc />
    public string Provider => "github-pull-requests";

    /// <inheritdoc />
    public ProviderDescriptor Descriptor { get; } = new("github-pull-requests-gh", IPullRequestProvider.Contract, "implemented",
        ["open", "observe", "merge", "observe-target", "enqueue", "observe-queue", "set-checked-push-status", "observe-target-history", "observe-visibility"],
        ["Requires the user's own gh login. Fork pull requests are refused. Check names, including matrix jobs, must be declared.",
         "Observes once per request; pending runs require another observation. An unconfirmed merge remains uncertain.",
         "Where the target branch requires a merge queue, enqueues the pinned head and observes the queue's outcome and its merge_group run of the merge commit."], Locations: ["github"]);

    // The pull request's node and own head, and its target branch's merge queue with the pull request's entry in it. The entry's head
    // commit is the commit of the merge group the queue built, not the pull request's head, and is null before a group is built.
    private const string QueueQuery = "query($owner:String!,$name:String!,$number:Int!){repository(owner:$owner,name:$name){pullRequest(number:$number)"
        + "{id number headRefOid isMergeQueueEnabled mergeQueueEntry{state headCommit{oid}}}}}";

    // The pull request's latest removal from a merge queue, with when it happened, read only when it has no entry; an unreadable
    // answer gives no removal.
    private const string RemovalQuery = "query($owner:String!,$name:String!,$number:Int!){repository(owner:$owner,name:$name){pullRequest(number:$number)"
        + "{number timelineItems(last:1,itemTypes:[REMOVED_FROM_MERGE_QUEUE_EVENT]){nodes{...on RemovedFromMergeQueueEvent{createdAt reason}}}}}}";

    // The pushes a merge queue made to a branch, newest first, read to find the group that landed a commit; at most this many are read.
    private const int LandingPushes = 20;

    // Enqueues the pull request only while its head is the expected one.
    private const string EnqueueMutation = "mutation($id:ID!,$head:GitObjectID!){enqueuePullRequest(input:{pullRequestId:$id,expectedHeadOid:$head}){mergeQueueEntry{state}}}";

    // Removal reasons, read upper-cased, as GitHub sends them (FIX-173): the timeline's RemovedFromMergeQueueEvent gives words such as
    // failed_checks, merge_conflict and merged, and the dequeued webhook's documented reasons are words such as CI_FAILURE and MERGE.
    // These mean the change itself could not merge, as against a person or the queue taking it out.
    private static readonly HashSet<string> FailureReasons = new(StringComparer.Ordinal)
    {
        "FAILED_CHECKS", "MERGE_CONFLICT", "CI_FAILURE", "CI_TIMEOUT", "BRANCH_PROTECTIONS", "GIT_TREE_INVALID", "INVALID_MERGE_COMMIT",
    };

    // These mean the queue merged the change: GitHub records such a removal beside each merge it makes, and it takes nothing out unmerged.
    private static readonly HashSet<string> MergedReasons = new(StringComparer.Ordinal) { "MERGED", "MERGE", "ALREADY_MERGED" };

    /// <inheritdoc />
    public string PushRemote(string destination)
    {
        Destination(destination);
        return $"https://{GitHubHost}/{destination}.git";
    }

    /// <inheritdoc />
    public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default)
    {
        Destination(destination);
        using JsonDocument document = Read(cancellationToken, "repo", "view", $"{GitHubHost}/{destination}", "--json", "nameWithOwner,visibility");
        JsonElement repository = document.RootElement;
        if (repository.ValueKind != JsonValueKind.Object
            || repository.EnumerateObject().Count(property => property.NameEquals("nameWithOwner")) != 1
            || repository.EnumerateObject().Count(property => property.NameEquals("visibility")) != 1
            || !string.Equals(Text(repository, "nameWithOwner"), destination, StringComparison.OrdinalIgnoreCase))
            throw new ProviderRefusedException("GitHub returned an incomplete repository visibility observation.");
        return Text(repository, "visibility") switch
        {
            "PUBLIC" => RepositoryVisibility.Public,
            "PRIVATE" => RepositoryVisibility.Private,
            "INTERNAL" => RepositoryVisibility.Internal,
            _ => throw new ProviderRefusedException("GitHub returned an incomplete repository visibility observation."),
        };
    }

    /// <inheritdoc />
    public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body)
    {
        Destination(destination);
        Commit(head);
        using JsonDocument resolved = Read("api", $"repos/{destination}/commits/{Uri.EscapeDataString(branch)}");
        if (Text(resolved.RootElement, "sha") != head) throw new ProviderRefusedException("The pushed branch is not at the expected head.");
        Effect("pr", "create", "--repo", $"{GitHubHost}/{destination}", "--head", branch, "--base", target, "--title", title, "--body", body);
        try
        {
            PullRequestObservation? pull = Observe(destination, branch);
            if (pull is null || !pull.Complete || pull.State != "open" || pull.Head != head || pull.Branch != branch || pull.Target != target)
                throw new ProviderUncertainException("The opening was sent but its exact pull request was not confirmed.");
            return new(pull.Number);
        }
        catch (ProviderRefusedException)
        {
            throw new ProviderUncertainException("The opening was sent but its receipt could not be observed.");
        }
    }

    /// <inheritdoc />
    public PullRequestObservation? Observe(string destination, string numberOrBranch)
    {
        PullRequestObservation pull = ObserveOutcome(destination, numberOrBranch);
        try
        {
            return pull with { Checks = CommitChecks(destination, pull.Head) };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ProviderRefusedException("The pull-request check inventory was incomplete.");
        }
    }

    /// <inheritdoc />
    public PullRequestObservation ObserveOutcome(string destination, string numberOrBranch)
    {
        Destination(destination);
        using JsonDocument document = Read("pr", "view", numberOrBranch, "--repo", $"{GitHubHost}/{destination}", "--json",
            "number,headRefOid,headRefName,baseRefName,baseRefOid,state,mergeCommit,isCrossRepository,title,body");
        try
        {
            JsonElement p = document.RootElement;
            string head = Text(p, "headRefOid");
            Commit(head);
            string? merged = p.TryGetProperty("mergeCommit", out JsonElement m) && m.ValueKind == JsonValueKind.Object ? Text(m, "oid") : null;
            return new(p.GetProperty("number").GetInt64().ToString(CultureInfo.InvariantCulture), Text(p, "headRefName"), Text(p, "baseRefName"),
                head, Text(p, "state").ToLowerInvariant(), merged, [], !p.GetProperty("isCrossRepository").GetBoolean())
            {
                TargetHead = p.TryGetProperty("baseRefOid", out JsonElement basis) && basis.ValueKind == JsonValueKind.String
                    && Patterns.Commit.IsMatch(basis.GetString()!) ? basis.GetString() : null,
                Title = p.TryGetProperty("title", out JsonElement title) && title.ValueKind == JsonValueKind.String ? title.GetString() : null,
                Body = p.TryGetProperty("body", out JsonElement body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null,
            };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ProviderRefusedException("The pull-request observation was incomplete.");
        }
    }

    /// <inheritdoc />
    public ChangeReceipt Merge(string destination, string number, string head) => MergeWith(destination, number, head, null);

    /// <inheritdoc />
    public ChangeReceipt Merge(string destination, string number, string head, string message) =>
        MergeWith(destination, number, head, message ?? throw new ArgumentNullException(nameof(message)));

    private ChangeReceipt MergeWith(string destination, string number, string head, string? message)
    {
        Destination(destination);
        Commit(head);
        if (!long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n <= 0)
            throw new ProviderRefusedException("The pull request must be named by its positive number.");
        // The synchronous merge endpoint compares sha atomically. Unlike the interactive merge command,
        // it cannot turn this request into auto-merge or enqueue a later merge; a required queue goes through Enqueue instead.
        // A given message is the merge commit's whole message, its first line the title and the rest the body, so the repository's
        // default message, which may add the pull request's description, never replaces the message the runtime checked (CODE-81).
        List<string> arguments = ["api", $"repos/{destination}/pulls/{number}/merge", "--method", "PUT", "--raw-field", "sha=" + head,
            "--raw-field", "merge_method=merge"];
        if (message is not null)
        {
            string[] parts = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', 2);
            if (parts[0].Trim().Length == 0) throw new ProviderRefusedException("A merge commit's message needs a title line; nothing was merged.");
            arguments.AddRange(["--raw-field", "commit_title=" + parts[0], "--raw-field", "commit_message=" + (parts.Length > 1 ? parts[1].TrimStart('\n') : string.Empty)]);
        }
        Effect([.. arguments]);
        try
        {
            PullRequestObservation observed = ObserveOutcome(destination, number);
            return observed is { State: "merged", MergeCommit: { } commit, Complete: true }
                && observed.Number == number && observed.Head == head && Patterns.Commit.IsMatch(commit)
                && !string.IsNullOrWhiteSpace(observed.Target) ? new(number, commit) { Target = observed.Target } : new(number);
        }
        catch (ProviderRefusedException)
        {
            throw new ProviderUncertainException("The merge was requested but its commit could not be confirmed.");
        }
    }

    /// <inheritdoc />
    public TargetObservation ObserveTarget(string destination, string branch, string commit)
    {
        Destination(destination);
        Commit(commit);
        using JsonDocument pages = Pages($"repos/{destination}/actions/runs?head_sha={commit}&branch={Uri.EscapeDataString(branch)}&event=push&per_page=100");
        List<ChangeCheck> checks = [];
        try
        {
            foreach (JsonElement workflow in Items(pages, "workflow_runs"))
            {
                string head = Text(workflow, "head_sha");
                if (Text(workflow, "head_branch") != branch || Text(workflow, "event") != "push")
                    return new(branch, commit, checks, false);
                checks.Add(Check("workflow:" + Text(workflow, "name"), head, Status(Text(workflow, "status")), Conclusion(Text(workflow, "conclusion"))));
                string? source = head == commit ? WorkflowPath(workflow) : null;
                string id = workflow.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
                using JsonDocument jobs = Pages($"repos/{destination}/actions/runs/{id}/jobs?filter=latest&per_page=100");
                foreach (JsonElement job in Items(jobs, "jobs"))
                    checks.Add(WorkflowJob(job, commit, source));
            }
            return new(branch, commit, checks);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ProviderRefusedException("The target run observation was incomplete.");
        }
    }

    /// <inheritdoc />
    public MergeQueueObservation ObserveQueue(string destination, string number)
    {
        Destination(destination);
        long n = Number(number);
        using JsonDocument document = Read(Graph(destination, n, QueueQuery));
        try
        {
            JsonElement pull = PullRequestNode(document, n);
            bool required = pull.GetProperty("isMergeQueueEnabled").GetBoolean();
            // The place is the pull request's own: its head is read with the entry, never taken from the entry's group commit.
            string head = Text(pull, "headRefOid");
            Commit(head);
            JsonElement entry = pull.GetProperty("mergeQueueEntry");
            if (entry.ValueKind == JsonValueKind.Object)
            {
                string? group = null;
                if (entry.TryGetProperty("headCommit", out JsonElement built) && built.ValueKind == JsonValueKind.Object)
                {
                    group = built.GetProperty("oid").GetString() ?? string.Empty;
                    Commit(group);
                }
                else if (built.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) throw new InvalidOperationException("The merge group commit is unreadable.");
                return Text(entry, "state") switch
                {
                    "QUEUED" or "AWAITING_CHECKS" or "MERGEABLE" or "LOCKED" => new(required, "queued", head) { Group = group },
                    "UNMERGEABLE" => new(required, "unmergeable", head) { Group = group },
                    _ => new(required, "queued", head, Complete: false) { Group = group },
                };
            }
            if (entry.ValueKind != JsonValueKind.Null) throw new InvalidOperationException("The merge queue entry is unreadable.");
            if (!required) return new(false, "absent", head);
            if (Removal(destination, n) is not { } removed) return new(required, "absent", head);
            // A removal because the queue merged the change leaves it absent, with that reason, until its pull request reads merged.
            string state = MergedReasons.Contains(removed.Reason) ? "absent" : FailureReasons.Contains(removed.Reason) ? "failed" : "removed";
            return new(required, state, head, removed.Reason) { RemovedAt = removed.At };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ProviderRefusedException("The merge queue observation was incomplete.");
        }
    }

    /// <inheritdoc />
    public ChangeReceipt Enqueue(string destination, string number, string head)
    {
        Destination(destination);
        Commit(head);
        long n = Number(number);
        string id;
        using (JsonDocument document = Read(Graph(destination, n, QueueQuery)))
        {
            try
            {
                JsonElement pull = PullRequestNode(document);
                if (Text(pull, "headRefOid") != head) throw new ProviderRefusedException("The pull request's head moved; nothing was enqueued.");
                if (!pull.GetProperty("isMergeQueueEnabled").GetBoolean()) throw new ProviderRefusedException("The target branch has no merge queue; nothing was enqueued.");
                id = Text(pull, "id");
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                throw new ProviderRefusedException("The pull request could not be read before enqueueing; nothing was requested.");
            }
        }
        if (id.Length is 0 or > 100 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '='))
            throw new ProviderRefusedException("The pull request's node identity is unreadable; nothing was requested.");
        // The mutation compares expectedHeadOid atomically, so a moved head is never enqueued, and nothing is merged now.
        Effect("api", "graphql", "-f", "query=" + EnqueueMutation, "-f", "id=" + id, "-f", "head=" + head);
        return new(number);
    }

    /// <inheritdoc />
    public TargetObservation ObserveQueuedTarget(string destination, string branch, string commit) =>
        ReadQueuedTarget(destination, branch, commit, requireCheckedPushJob: false).Observation;

    /// <inheritdoc />
    public CheckedPushQueueObservation ObserveCheckedPushQueueTarget(string destination, string branch, string commit) =>
        ReadQueuedTarget(destination, branch, commit, requireCheckedPushJob: true);

    private CheckedPushQueueObservation ReadQueuedTarget(string destination, string branch, string commit, bool requireCheckedPushJob)
    {
        CheckedPushQueueObservation exact = QueuedRuns(destination, branch, commit, requireCheckedPushJob);
        if (!exact.Observation.Complete) return exact;
        bool hasRun = requireCheckedPushJob ? exact.QualifiedChecks.Count > 0 : exact.Observation.Checks.Count > 0;
        if (hasRun) return exact;
        // An interior commit can have a push run while the required queue job is still on the group's head.
        // If the landing cannot be established, the exact commit's own observations remain the only evidence.
        if (LandingGroup(destination, branch, commit) is not string group || group == commit) return exact;
        CheckedPushQueueObservation landed = QueuedRuns(destination, branch, group, requireCheckedPushJob);
        return new(new(branch, commit, landed.Observation.Checks, landed.Observation.Complete) { Group = group }, landed.QualifiedChecks);
    }

    // The branch's push runs and the queue's merge_group runs of exactly one commit, with their jobs.
    private CheckedPushQueueObservation QueuedRuns(string destination, string branch, string commit, bool requireCheckedPushJob)
    {
        TargetObservation pushed = ObserveTarget(destination, branch, commit);
        if (!pushed.Complete) return new(pushed, []);
        List<ChangeCheck> checks = [.. pushed.Checks];
        List<ChangeCheck> qualified = [];
        string queuePrefix = "gh-readonly-queue/" + branch + "/";
        using JsonDocument pages = Pages($"repos/{destination}/actions/runs?head_sha={commit}&event=merge_group&per_page=100");
        try
        {
            foreach (JsonElement workflow in Items(pages, "workflow_runs"))
            {
                // A queue's group runs on its own read-only branch for the target branch, at the commit the queue moves the branch to.
                string groupBranch = Text(workflow, "head_branch");
                if (Text(workflow, "event") != "merge_group" || !groupBranch.StartsWith(queuePrefix, StringComparison.Ordinal)
                    || groupBranch.Length == queuePrefix.Length || groupBranch.AsSpan(queuePrefix.Length).Contains('/'))
                    return new(new(branch, commit, checks, Complete: false), []);
                string workflowHead = Text(workflow, "head_sha");
                checks.Add(Check("workflow:" + Text(workflow, "name"), workflowHead, Status(Text(workflow, "status")), Conclusion(Text(workflow, "conclusion"))));
                bool qualifiedWorkflow = requireCheckedPushJob && workflowHead == commit && Text(workflow, "path") == CheckedPushQueueWorkflow;
                string? source = workflowHead == commit ? WorkflowPath(workflow) : null;
                string id = workflow.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
                using JsonDocument jobs = Pages($"repos/{destination}/actions/runs/{id}/jobs?filter=latest&per_page=100");
                foreach (JsonElement job in Items(jobs, "jobs"))
                {
                    ChangeCheck check = WorkflowJob(job, commit, source);
                    checks.Add(check);
                    if (qualifiedWorkflow && check.Name == CheckedPushStatus.QueueCheck && check.Head == commit)
                        qualified.Add(check);
                }
            }
            return new(new(branch, commit, checks), qualified);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ProviderRefusedException("The merge queue's run observation was incomplete.");
        }
    }

    // The latest removal's reason as an upper-case token, with when the host recorded it, or null when there is none or it cannot be read.
    private (string Reason, DateTimeOffset? At)? Removal(string destination, long number)
    {
        try
        {
            using JsonDocument document = Read(Graph(destination, number, RemovalQuery));
            JsonElement nodes = PullRequestNode(document, number).GetProperty("timelineItems").GetProperty("nodes");
            if (nodes.ValueKind != JsonValueKind.Array || nodes.GetArrayLength() == 0) return null;
            JsonElement latest = nodes[nodes.GetArrayLength() - 1];
            string reason = Text(latest, "reason").Trim().ToUpperInvariant().Replace(' ', '_').Replace('-', '_');
            DateTimeOffset? at = DateTimeOffset.TryParse(Text(latest, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed)
                ? parsed : null;
            return (reason.Length is > 0 and <= 64 && reason.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') && char.IsAsciiLetter(reason[0]) ? reason : "UNKNOWN", at);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    // The head commit of the group that landed a commit on the branch: the merge queue's push to the branch whose range holds it, the
    // commit after that push being the group's head. Null when no such push is found among the latest ones or any read fails.
    private string? LandingGroup(string destination, string branch, string commit)
    {
        try
        {
            using JsonDocument pushes = Read("api", $"repos/{destination}/activity?ref={Uri.EscapeDataString("refs/heads/" + branch)}&activity_type=merge_queue_merge&per_page={LandingPushes}");
            if (pushes.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (JsonElement push in pushes.RootElement.EnumerateArray().Take(LandingPushes))
            {
                string before = Text(push, "before"), after = Text(push, "after");
                // Only the merge queue's own pushes can name a group: a host that ignored the filter establishes none.
                if (Text(push, "activity_type") != "merge_queue_merge" || Text(push, "ref") != "refs/heads/" + branch
                    || !Patterns.Commit.IsMatch(before) || !Patterns.Commit.IsMatch(after)) return null;
                if (after == commit) return after;
                if (Contains(destination, after, commit) && !Contains(destination, before, commit)) return after;
            }
            return null;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    // Whether a commit's history holds another commit, as the host compares them.
    private bool Contains(string destination, string head, string commit)
    {
        ProcessResult result = Invoke(["api", $"repos/{destination}/compare/{commit}...{head}", "--jq", ".status"]);
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0) throw new ProviderRefusedException("The host could not compare the commits.");
        return result.StandardOutput.Trim() switch
        {
            "ahead" or "identical" => true,
            "behind" or "diverged" => false,
            _ => throw new ProviderRefusedException("The host's comparison was unreadable."),
        };
    }

    private static string[] Graph(string destination, long number, string query)
    {
        string[] parts = destination.Split('/');
        return ["api", "graphql", "-f", "query=" + query, "-f", "owner=" + parts[0], "-f", "name=" + parts[1], "-F", "number=" + number.ToString(CultureInfo.InvariantCulture)];
    }

    private static JsonElement PullRequestNode(JsonDocument document, long? number = null)
    {
        if (document.RootElement.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("The host reported errors.");
        JsonElement pull = document.RootElement.GetProperty("data").GetProperty("repository").GetProperty("pullRequest");
        if (pull.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("The pull request is absent.");
        if (number is not null && pull.GetProperty("number").GetInt64() != number)
            throw new InvalidOperationException("The host returned another pull request.");
        return pull;
    }

    private static long Number(string number) => long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n > 0
        ? n : throw new ProviderRefusedException("The pull request must be named by its positive number.");

    private List<ChangeCheck> CommitChecks(string destination, string head)
    {
        List<ChangeCheck> checks = [];
        using JsonDocument runs = Pages($"repos/{destination}/commits/{head}/check-runs?filter=latest&per_page=100");
        List<JsonElement> reports = Items(runs, "check_runs");
        var urls = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement report in reports)
        {
            if (Text(report, "head_sha") == head && Text(report, "url") is { Length: > 0 } url)
                urls.Add(url);
            checks.Add(Check(Text(report, "name"), Text(report, "head_sha"), Status(Text(report, "status")), Conclusion(Text(report, "conclusion"))));
        }
        using JsonDocument statuses = Pages($"repos/{destination}/commits/{head}/status?per_page=100");
        _ = Items(statuses, "statuses");
        foreach (JsonElement page in statuses.RootElement.EnumerateArray())
            foreach (JsonElement check in page.GetProperty("statuses").EnumerateArray())
            {
                string state = Text(check, "state");
                checks.Add(Check(Text(check, "context"), Text(page, "sha"), state == "pending" ? "in_progress" : "completed",
                    state == "success" ? "success" : state is "failure" or "error" ? "failure" : "unknown") with { IsCommitStatus = true });
            }
        if (urls.Count > 0)
        {
            Dictionary<string, string?> sources = CommitCheckSources(destination, head, urls);
            for (int i = 0; i < reports.Count; i++)
                if (checks[i].Head == head && sources.TryGetValue(Text(reports[i], "url"), out string? source) && source is not null)
                    checks[i] = checks[i] with { SourceIdentity = source };
        }
        return checks;
    }

    // GitHub links each Actions job to its check run by URL. Display names can be shared by jobs in different workflows.
    private Dictionary<string, string?> CommitCheckSources(string destination, string head, HashSet<string> urls)
    {
        var sources = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            using JsonDocument workflows = Pages($"repos/{destination}/actions/runs?head_sha={head}&per_page=100");
            foreach (JsonElement workflow in Items(workflows, "workflow_runs"))
            {
                if (Text(workflow, "head_sha") != head) continue;
                string? source = WorkflowPath(workflow);
                long id = workflow.GetProperty("id").GetInt64();
                using JsonDocument jobs = Pages($"repos/{destination}/actions/runs/{id.ToString(CultureInfo.InvariantCulture)}/jobs?filter=latest&per_page=100");
                foreach (JsonElement job in Items(jobs, "jobs"))
                {
                    string url = Text(job, "check_run_url");
                    if (Text(job, "head_sha") != head || !urls.Contains(url)
                        || !job.TryGetProperty("run_id", out JsonElement run) || run.ValueKind != JsonValueKind.Number
                        || !run.TryGetInt64(out long runId) || runId != id) continue;
                    if (!sources.TryAdd(url, source)) sources[url] = null;
                }
            }
            return sources;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // The check inventory was already read completely. Keep every report if optional source evidence could not be read.
            return [];
        }
    }

    private static ChangeCheck WorkflowJob(JsonElement job, string head, string? source)
    {
        string jobHead = Text(job, "head_sha");
        return Check(Text(job, "name"), jobHead, Status(Text(job, "status")), Conclusion(Text(job, "conclusion")))
            with { SourceIdentity = jobHead == head ? source : null };
    }

    private static string? WorkflowPath(JsonElement workflow)
    {
        string path = Text(workflow, "path");
        if (path.Length == 0) return null;
        // GitHub can append a ref with an @ separator. A valid filename containing @ is already a path.
        int refStart = path.IndexOf('@');
        return refStart > 0 && refStart < path.Length - 1 && refStart == path.LastIndexOf('@')
            && !IsWorkflowFile(path) && IsWorkflowFile(path.AsSpan(0, refStart)) ? path[..refStart] : path;
    }

    private static bool IsWorkflowFile(ReadOnlySpan<char> path)
    {
        const string directory = ".github/workflows/";
        return path.StartsWith(directory, StringComparison.Ordinal) && !path[directory.Length..].Contains('/')
            && (path.EndsWith(".yml", StringComparison.Ordinal) || path.EndsWith(".yaml", StringComparison.Ordinal));
    }

    private static List<JsonElement> Items(JsonDocument pages, string property)
    {
        if (pages.RootElement.ValueKind != JsonValueKind.Array || pages.RootElement.GetArrayLength() == 0)
            throw new ProviderRefusedException("The host's paginated inventory is incomplete.");
        var items = new List<JsonElement>();
        int expected = 0;
        foreach (JsonElement page in pages.RootElement.EnumerateArray())
        {
            if (!page.TryGetProperty("total_count", out JsonElement total) || !total.TryGetInt32(out int count) || count < 0
                || !page.TryGetProperty(property, out JsonElement list) || list.ValueKind != JsonValueKind.Array)
                throw new ProviderRefusedException("The host's paginated inventory is incomplete.");
            expected = Math.Max(expected, count);
            items.AddRange(list.EnumerateArray());
        }
        if (items.Count != expected) throw new ProviderRefusedException("The host's inventory changed or pagination was incomplete.");
        return items;
    }

    private JsonDocument Pages(string route) => Read("api", route, "--paginate", "--slurp");

    private static ChangeCheck Check(string name, string head, string status, string? conclusion)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || !Patterns.Commit.IsMatch(head))
            throw new ProviderRefusedException("GitHub returned incomplete check metadata; no successful check is inferred.");
        return new(name, head, status, conclusion);
    }

    private JsonDocument Read(params string[] arguments) => Read(CancellationToken.None, arguments);

    private JsonDocument Read(CancellationToken cancellationToken, params string[] arguments)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProcessResult result = Invoke(arguments, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("GitHub could not be observed completely; check gh installation, login and repository access.");
        try { return JsonDocument.Parse(result.StandardOutput); }
        catch (JsonException) { throw new ProviderRefusedException("GitHub returned an unreadable observation."); }
    }

    private void Effect(params string[] arguments)
    {
        ProcessResult result = Invoke(arguments);
        if (!result.Started) throw new ProviderRefusedException("The GitHub CLI could not be started; no request was sent.");
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderUncertainException("The GitHub request may have taken effect; observe it before any retry.");
    }

    private ProcessResult Invoke(string[] arguments, CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo("gh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        if (arguments[0] == "api")
        {
            info.ArgumentList.Add("--hostname");
            info.ArgumentList.Add(GitHubHost);
        }
        info.Environment["GH_PROMPT_DISABLED"] = "1";
        return run(info, cancellationToken);
    }

    private static void Destination(string destination)
    {
        if (!Patterns.GitHubRepository.IsMatch(destination)) throw new ProviderRefusedException("The destination must be a GitHub owner/name.");
    }

    private static void Commit(string head)
    {
        if (!Patterns.Commit.IsMatch(head)) throw new ProviderRefusedException("An exact commit is required.");
    }

    private static string Text(JsonElement element, string key) => element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
    private static string Status(string value) => value is "queued" or "in_progress" or "completed" ? value : "unknown";
    private static string? Conclusion(string value) => value.Length == 0 ? null : value is "success" or "failure" or "cancelled" or "skipped" or "neutral" or "timed_out" or "action_required" or "stale" or "startup_failure" ? value : "unknown";
}
