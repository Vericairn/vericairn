// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubCheckedPushTests
{
    private const string Repository = "Example/widget";
    private const string Route = "repos/" + Repository;
    private static readonly string[] ClassicContexts = ["classic"];
    private static readonly string[] ClassicAndQueueContexts = ["classic", CheckedPushStatus.QueueCheck];
    private static readonly string Head = new('a', 40), Older = new('b', 40), Baseline = new('c', 40), Side = new('d', 40);
    private static readonly string OldRoot = new('1', 40), NewRoot = new('2', 40), EmptyRoot = new('3', 40);
    private static readonly string OldGitHub = new('4', 40), NewGitHub = new('5', 40);
    private static readonly string OldWorkflows = new('6', 40), NewWorkflows = new('7', 40);
    private static readonly string OldWorkflow = new('8', 40), NewWorkflow = new('9', 40);

    [Fact]
    public void PostsOnlyTheFixedSuccessStatusToTheExactCommit()
    {
        int requests = 0;
        var provider = new GitHubPullRequestProvider(info =>
        {
            requests++;
            Assert.Equal(new[] { "api", Route + "/statuses/" + Head, "--method", "POST", "--raw-field", "state=success",
                "--raw-field", "context=vericairn/checked-push", "--raw-field", "description=Complete Vericairn checked push." }, info.ArgumentList);
            return Reply(new { });
        });

        provider.SetCheckedPushStatus(Repository, Head);
        Assert.Throws<ProviderRefusedException>(() => provider.SetCheckedPushStatus(Repository, "main"));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void ReportsTheStatusSourceSeparatelyFromACheckRunOfTheSameName()
    {
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            "view" => PullRequest(Head),
            var route when route == Route + $"/commits/{Head}/check-runs?filter=latest&per_page=100" => Reply(new[]
            {
                new { total_count = 1, check_runs = new[]
                {
                    new { name = CheckedPushStatus.Context, head_sha = Head, status = "completed", conclusion = "success" },
                } },
            }),
            var route when route == Route + $"/commits/{Head}/status?per_page=100" => Reply(new[]
            {
                new { total_count = 1, sha = Head, statuses = new[] { new { context = CheckedPushStatus.Context, state = "pending" } } },
            }),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        PullRequestObservation pull = Assert.IsType<PullRequestObservation>(provider.Observe(Repository, "1"));
        Assert.Collection(pull.Checks,
            check => Assert.Equal((false, "success"), (check.IsCommitStatus, check.Conclusion)),
            status => Assert.Equal((true, Head, "in_progress"), (status.IsCommitStatus, status.Head, status.Status)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheQueueJobMustComeFromTheDeclaredWorkflowOnTheMergeGroup(bool expectedWorkflow)
    {
        string groupPath = expectedWorkflow ? GitHubPullRequestProvider.CheckedPushQueueWorkflow : ".github/workflows/other.yml";
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            var route when route == Route + $"/actions/runs?head_sha={Head}&branch=main&event=push&per_page=100" =>
                QueueWorkflowRun(1, Head, "push", "main", GitHubPullRequestProvider.CheckedPushQueueWorkflow),
            var route when route == Route + $"/actions/runs?head_sha={Head}&event=merge_group&per_page=100" =>
                QueueWorkflowRun(2, Head, "merge_group", "gh-readonly-queue/main/one", groupPath),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" or Route + "/actions/runs/2/jobs?filter=latest&per_page=100" =>
                QueueJob(CheckedPushStatus.QueueCheck, Head),
            Route + "/activity?ref=refs%2Fheads%2Fmain&activity_type=merge_queue_merge&per_page=20" =>
                Reply(Array.Empty<object>()),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        TargetObservation observed = provider.ObserveQueuedTarget(Repository, "main", Head, requireCheckedPushJob: true);

        Assert.True(observed.Complete);
        Assert.Equal(expectedWorkflow ? 1 : 0, observed.Checks.Count(check => check.Name == CheckedPushStatus.QueueCheck));
    }

    [Fact]
    public void AQueueWithoutHostStatusKeepsAnOrdinaryCheckWithTheSameName()
    {
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            var route when route == Route + $"/actions/runs?head_sha={Head}&branch=main&event=push&per_page=100" =>
                QueueWorkflowRun(1, Head, "push", "main", ".github/workflows/ordinary.yml"),
            var route when route == Route + $"/actions/runs?head_sha={Head}&event=merge_group&per_page=100" =>
                QueueWorkflowRun(2, Head, "merge_group", "gh-readonly-queue/main/one", ".github/workflows/ordinary.yml"),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" or Route + "/actions/runs/2/jobs?filter=latest&per_page=100" =>
                QueueJob(CheckedPushStatus.QueueCheck, Head),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        TargetObservation observed = provider.ObserveQueuedTarget(Repository, "main", Head);

        Assert.True(observed.Complete);
        Assert.Equal(2, observed.Checks.Count(check => check.Name == CheckedPushStatus.QueueCheck && check.Head == Head));
    }

    [Fact]
    public void PushChecksOnAnInteriorCommitDoNotHideTheRequiredQueueJobOnItsGroup()
    {
        string group = new('d', 40);
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            var route when route == Route + $"/actions/runs?head_sha={Head}&branch=main&event=push&per_page=100" =>
                QueueWorkflowRun(1, Head, "push", "main", ".github/workflows/ordinary.yml"),
            var route when route == Route + $"/actions/runs?head_sha={Head}&event=merge_group&per_page=100"
                || route == Route + $"/actions/runs?head_sha={group}&branch=main&event=push&per_page=100" =>
                Reply(new[] { new { total_count = 0, workflow_runs = Array.Empty<object>() } }),
            var route when route == Route + $"/actions/runs?head_sha={group}&event=merge_group&per_page=100" =>
                QueueWorkflowRun(2, group, "merge_group", "gh-readonly-queue/main/one", GitHubPullRequestProvider.CheckedPushQueueWorkflow),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" => QueueJob("ordinary", Head),
            Route + "/actions/runs/2/jobs?filter=latest&per_page=100" => QueueJob(CheckedPushStatus.QueueCheck, group),
            Route + "/activity?ref=refs%2Fheads%2Fmain&activity_type=merge_queue_merge&per_page=20" =>
                Reply(new[] { new { before = Older, after = group, @ref = "refs/heads/main", activity_type = "merge_queue_merge" } }),
            var route when route == Route + $"/compare/{Head}...{Older}" => new(ProcessOutcome.Exited, true, 0, "behind", string.Empty),
            var route when route == Route + $"/compare/{Head}...{group}" => new(ProcessOutcome.Exited, true, 0, "ahead", string.Empty),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        TargetObservation observed = provider.ObserveQueuedTarget(Repository, "main", Head, requireCheckedPushJob: true);

        Assert.True(observed.Complete);
        Assert.Equal((Head, group), (observed.Head, observed.Group));
        Assert.All(observed.Checks, check => Assert.Equal(group, check.Head));
        ChangeCheck job = Assert.Single(observed.Checks, check => check.Name == CheckedPushStatus.QueueCheck);
        Assert.Equal("success", job.Conclusion);
    }

    private static ProcessResult QueueWorkflowRun(long id, string head, string @event, string branch, string path) =>
        Reply(new[]
        {
            new { total_count = 1, workflow_runs = new[] { new { id, @event, head_branch = branch, head_sha = head, path, name = "Workflow", status = "completed", conclusion = "success" } } },
        });

    private static ProcessResult QueueJob(string name, string head) =>
        Reply(new[] { new { total_count = 1, jobs = new[] { new { name, head_sha = head, status = "completed", conclusion = "success" } } } });

    [Fact]
    public void ObservesClassicContextsAndAllPagesOfActiveRules()
    {
        var provider = new GitHubPullRequestProvider(info =>
        {
            if (info.ArgumentList[1] == Route + "/branches/release%2Fone")
                return Reply(new
                {
                    name = "release/one", commit = new { sha = Head },
                    protection = new { enabled = true, required_status_checks = new { contexts = ClassicContexts } },
                });
            Assert.Equal(new[] { "api", Route + "/rules/branches/release%2Fone?per_page=100", "--paginate", "--slurp" }, info.ArgumentList);
            return Reply(new object[][]
            {
                [new { type = "merge_queue" }],
                [new { type = "required_status_checks", parameters = new { required_status_checks = new[] { new { context = CheckedPushStatus.QueueCheck } } } }],
            });
        });

        CheckedPushRulesObservation rules = provider.ObserveCheckedPushRules(Repository, "release/one");
        Assert.True(rules.Complete);
        Assert.True(rules.MergeQueueRequired);
        Assert.Equal(ClassicAndQueueContexts, rules.RequiredChecks);
    }

    [Fact]
    public void UnreadableRulesDoNotBecomeAnEmptyCompleteRuleSet()
    {
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1].Contains("/rules/", StringComparison.Ordinal)
            ? Reply(new object[][] { [new { type = "required_status_checks" }] }) : Branch());

        Assert.False(provider.ObserveCheckedPushRules(Repository, "main").Complete);
    }

    [Fact]
    public void DisabledClassicProtectionDoesNotRequireItsPreviousContext()
    {
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1].Contains("/rules/", StringComparison.Ordinal)
            ? Reply(new object[][] { [] })
            : Reply(new
            {
                name = "main", commit = new { sha = Head },
                protection = new { enabled = false, required_status_checks = new { contexts = new[] { CheckedPushStatus.Context } } },
            }));

        CheckedPushRulesObservation rules = provider.ObserveCheckedPushRules(Repository, "main");
        Assert.True(rules.Complete);
        Assert.Empty(rules.RequiredChecks);
    }

    [Theory]
    [InlineData("example/WIDGET", "public", "public")]
    [InlineData("Example/widget", "private", "private")]
    [InlineData("Example/widget", "internal", "internal")]
    [InlineData("Example/widget", "unreadable", null)]
    [InlineData("Example/other", "public", null)]
    public void VisibilityBelongsToTheDeclaredRepository(string observedRepository, string visibility, string? expected)
    {
        var provider = new GitHubPullRequestProvider(info =>
        {
            Assert.Equal(new[] { "api", Route }, info.ArgumentList);
            return Reply(new { full_name = observedRepository, visibility });
        });

        Assert.Equal(expected, provider.ObserveVisibility(Repository));
    }

    [Fact]
    public void ReadsOnlyThePinnedFirstParentsAndDetectsLandedWorkflowChanges()
    {
        List<string> requests = [];
        GitHubPullRequestProvider provider = HistoryHost(requests);

        TargetHistoryObservation history = provider.ObserveTargetHistory(Repository, "main", Baseline, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(history.Complete);
        Assert.Equal(Head, history.Head);
        Assert.Collection(history.Commits,
            commit => Assert.Equal(new TargetHistoryCommit(Older, false), commit),
            commit => Assert.Equal(new TargetHistoryCommit(Head, true), commit));
        Assert.DoesNotContain(Route + "/git/commits/" + Side, requests);
        Assert.Single(requests, route => route == Route + "/git/trees/" + OldRoot);
    }

    [Fact]
    public void AuditsOnlyThroughAVerifiedLandingOnTheTargetsFirstParents()
    {
        GitHubPullRequestProvider provider = HistoryHost([]);

        TargetHistoryObservation history = provider.ObserveTargetHistory(Repository, "main", Baseline, Older, TestContext.Current.CancellationToken);

        Assert.True(history.Complete);
        Assert.Equal(Older, history.Head);
        Assert.Equal(new TargetHistoryCommit(Older, false), Assert.Single(history.Commits));
        Assert.False(provider.ObserveTargetHistory(Repository, "main", Baseline, Side, TestContext.Current.CancellationToken).Complete);
        Assert.False(provider.ObserveTargetHistory(Repository, "main", Side, cancellationToken: TestContext.Current.CancellationToken).Complete);
    }

    [Fact]
    public void ATruncatedWorkflowTreeMakesTheAuditIncomplete()
    {
        GitHubPullRequestProvider provider = HistoryHost([], truncated: true);

        TargetHistoryObservation history = provider.ObserveTargetHistory(Repository, "main", Baseline, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(history.Complete);
        Assert.Empty(history.Commits);
    }

    [Fact]
    public void AStopDuringTheWalkEndsTheReadWithoutCompletingTheAudit()
    {
        using var stop = new CancellationTokenSource();
        List<string> requests = [];
        var provider = new GitHubPullRequestProvider(info =>
        {
            string route = info.ArgumentList[1];
            requests.Add(route);
            if (route == Route + "/git/commits/" + Head) stop.Cancel();
            return HistoryReply(route);
        });

        TargetHistoryObservation history = provider.ObserveTargetHistory(Repository, "main", Baseline, cancellationToken: stop.Token);

        Assert.False(history.Complete);
        Assert.Empty(history.Commits);
        Assert.Equal(new[] { Route + "/branches/main", Route + "/git/commits/" + Head }, requests);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ComparesTheQueueWorkflowFromThePullRequestsPinnedMergeBase(bool changed, bool expected)
    {
        List<string> requests = [];
        var provider = new GitHubPullRequestProvider(info =>
        {
            string route = info.ArgumentList[1];
            requests.Add(route);
            return route switch
            {
                "view" => PullRequest(Head),
                var compare when compare == Route + $"/compare/{Older}...{Head}?per_page=1"
                    => Reply(new { base_commit = new { sha = Older }, merge_base_commit = new { sha = Baseline } }),
                var read when read == Route + "/git/commits/" + Head => GitCommit(Head, changed ? NewRoot : OldRoot, Baseline),
                _ => HistoryReply(route),
            };
        });

        Assert.Equal(expected, provider.ObserveQueueWorkflowChange(Repository, "1", Head));
        Assert.Contains(Route + "/git/commits/" + Baseline, requests);
        Assert.DoesNotContain(Route + "/git/commits/" + Older, requests);
    }

    [Fact]
    public void AMovedPullRequestHeadDoesNotConfirmItsWorkflowDiff()
    {
        var provider = new GitHubPullRequestProvider(info =>
        {
            Assert.Equal("view", info.ArgumentList[1]);
            return PullRequest(Older);
        });

        Assert.Null(provider.ObserveQueueWorkflowChange(Repository, "1", Head));
    }

    private static GitHubPullRequestProvider HistoryHost(List<string> requests, bool truncated = false) => new(info =>
    {
        string route = info.ArgumentList[1];
        requests.Add(route);
        return HistoryReply(route, truncated);
    });

    private static ProcessResult HistoryReply(string route, bool truncated = false) => route switch
    {
        Route + "/branches/main" => Branch(),
        var commit when commit == Route + "/git/commits/" + Head => GitCommit(Head, NewRoot, Older, Side),
        var commit when commit == Route + "/git/commits/" + Older => GitCommit(Older, OldRoot, Baseline),
        var commit when commit == Route + "/git/commits/" + Baseline => GitCommit(Baseline, OldRoot),
        var commit when commit == Route + "/git/commits/" + Side => GitCommit(Side, EmptyRoot),
        var tree when tree == Route + "/git/trees/" + OldRoot => Tree(OldRoot, ".github", "tree", OldGitHub),
        var tree when tree == Route + "/git/trees/" + NewRoot => Tree(NewRoot, ".github", "tree", NewGitHub),
        var tree when tree == Route + "/git/trees/" + OldGitHub => Tree(OldGitHub, "workflows", "tree", OldWorkflows),
        var tree when tree == Route + "/git/trees/" + NewGitHub => Tree(NewGitHub, "workflows", "tree", NewWorkflows),
        var tree when tree == Route + "/git/trees/" + OldWorkflows => Tree(OldWorkflows, "vericairn-checked-push.yml", "blob", OldWorkflow),
        var tree when tree == Route + "/git/trees/" + NewWorkflows => Tree(NewWorkflows, "vericairn-checked-push.yml", "blob", NewWorkflow, truncated),
        _ => throw new ArgumentException("Unexpected provider request."),
    };

    private static ProcessResult Branch() => Reply(new { name = "main", commit = new { sha = Head } });

    private static ProcessResult GitCommit(string sha, string tree, params string[] parents) =>
        Reply(new { sha, tree = new { sha = tree }, parents = parents.Select(parent => new { sha = parent }) });

    private static ProcessResult Tree(string sha, string path, string type, string entrySha, bool truncated = false) =>
        Reply(new { sha, truncated, tree = new[] { new { path, type, sha = entrySha, mode = type == "tree" ? "040000" : "100644" } } });

    private static ProcessResult PullRequest(string head) => Reply(new
    {
        number = 1, headRefOid = head, headRefName = "feature", baseRefName = "main", baseRefOid = Older,
        state = "OPEN", isCrossRepository = false,
    });

    private static ProcessResult Reply<T>(T data) => new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(data), string.Empty);
}
