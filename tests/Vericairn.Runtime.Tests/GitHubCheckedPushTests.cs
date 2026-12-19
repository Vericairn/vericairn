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
    private static readonly string Head = new('a', 40), Older = new('b', 40), Baseline = new('c', 40);
    private static readonly string OldRoot = new('1', 40), NewRoot = new('2', 40);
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
        string groupPath = expectedWorkflow ? CheckedPushStatus.QueueWorkflow : ".github/workflows/other.yml";
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            var route when route == Route + $"/actions/runs?head_sha={Head}&branch=main&event=push&per_page=100" =>
                Runs(1, "push", "main", CheckedPushStatus.QueueWorkflow),
            var route when route == Route + $"/actions/runs?head_sha={Head}&event=merge_group&per_page=100" =>
                Runs(2, "merge_group", "gh-readonly-queue/main/one", groupPath),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" or Route + "/actions/runs/2/jobs?filter=latest&per_page=100" =>
                Reply(new[] { new { total_count = 1, jobs = new[] { new { name = CheckedPushStatus.QueueCheck, head_sha = Head, status = "completed", conclusion = "success" } } } }),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        TargetObservation observed = provider.ObserveQueuedTarget(Repository, "main", Head);

        Assert.True(observed.Complete);
        Assert.Equal(expectedWorkflow ? 1 : 0, observed.Checks.Count(check => check.Name == CheckedPushStatus.QueueCheck));

        static ProcessResult Runs(long id, string @event, string branch, string path) => Reply(new[]
        {
            new { total_count = 1, workflow_runs = new[] { new { id, @event, head_branch = branch, head_sha = Head, path, name = "Workflow", status = "completed", conclusion = "success" } } },
        });
    }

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
                var read when read == Route + "/git/commits/" + Head => GitCommit(Head, changed ? NewRoot : OldRoot),
                _ => WorkflowReply(route),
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

    private static ProcessResult WorkflowReply(string route) => route switch
    {
        var commit when commit == Route + "/git/commits/" + Baseline => GitCommit(Baseline, OldRoot),
        var tree when tree == Route + "/git/trees/" + OldRoot => Tree(OldRoot, ".github", "tree", OldGitHub),
        var tree when tree == Route + "/git/trees/" + NewRoot => Tree(NewRoot, ".github", "tree", NewGitHub),
        var tree when tree == Route + "/git/trees/" + OldGitHub => Tree(OldGitHub, "workflows", "tree", OldWorkflows),
        var tree when tree == Route + "/git/trees/" + NewGitHub => Tree(NewGitHub, "workflows", "tree", NewWorkflows),
        var tree when tree == Route + "/git/trees/" + OldWorkflows => Tree(OldWorkflows, "vericairn-checked-push.yml", "blob", OldWorkflow),
        var tree when tree == Route + "/git/trees/" + NewWorkflows => Tree(NewWorkflows, "vericairn-checked-push.yml", "blob", NewWorkflow),
        _ => throw new ArgumentException("Unexpected provider request."),
    };

    private static ProcessResult Branch() => Reply(new { name = "main", commit = new { sha = Head } });

    private static ProcessResult GitCommit(string sha, string tree) => Reply(new { sha, tree = new { sha = tree } });

    private static ProcessResult Tree(string sha, string path, string type, string entrySha) =>
        Reply(new { sha, truncated = false, tree = new[] { new { path, type, sha = entrySha, mode = type == "tree" ? "040000" : "100644" } } });

    private static ProcessResult PullRequest(string head) => Reply(new
    {
        number = 1, headRefOid = head, headRefName = "feature", baseRefName = "main", baseRefOid = Older,
        state = "OPEN", isCrossRepository = false,
    });

    private static ProcessResult Reply<T>(T data) => new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(data), string.Empty);
}
