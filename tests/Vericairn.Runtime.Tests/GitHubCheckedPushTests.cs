// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubCheckedPushTests
{
    private const string Repository = "Example/widget";
    private const string Route = "repos/" + Repository;
    private const string OrdinaryWorkflow = ".github/workflows/ordinary.yml";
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
        string providerRemote = "";
        var provider = new GitHubPullRequestProvider(info =>
        {
            requests++;
            info.Environment["GH_HOST"] = "other.example.invalid";
            Assert.Equal(new[] { "api", Route + "/statuses/" + Head, "--method", "POST", "--raw-field", "state=success",
                "--raw-field", "context=vericairn/checked-push", "--raw-field", "description=Complete Vericairn checked push.",
                "--hostname", new Uri(providerRemote).Host }, info.ArgumentList);
            return Reply(new { });
        });

        providerRemote = provider.PushRemote(Repository);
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
    public void PullRequestReportsCarryWorkflowSourcesAndDefaultAdmissionStillAcceptsTheSkippedJob(bool relaxed)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            "view" => PullRequest(Head),
            var route when route == Route + $"/commits/{Head}/check-runs?filter=latest&per_page=100" => Reply(new[]
            {
                new { total_count = 2 + ChangesFlowTests.Required.Length, check_runs = new[]
                {
                    CommitCheck(CheckedPushStatus.QueueCheck, 101, "skipped"),
                    CommitCheck(CheckedPushStatus.QueueCheck, 102, "success"),
                }.Concat(ChangesFlowTests.Required.Select(name => CommitCheck(name, null, "success"))) },
            }),
            var route when route == Route + $"/commits/{Head}/status?per_page=100" => CommitStatus(relaxed),
            var route when route == Route + $"/actions/runs?head_sha={Head}&per_page=100" =>
                QueueWorkflowRuns(Workflow(1, Head, "pull_request", "feature", CheckedPushStatus.QueueWorkflow + "@refs/pull/1/merge"),
                    Workflow(2, Head, "pull_request", "feature", OrdinaryWorkflow)),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" =>
                QueueJob(CheckedPushStatus.QueueCheck, Head, "skipped", runId: 1, checkId: 101),
            Route + "/actions/runs/2/jobs?filter=latest&per_page=100" =>
                QueueJob(CheckedPushStatus.QueueCheck, Head, runId: 2, checkId: 102),
            _ => throw new ArgumentException("Unexpected provider request."),
        });
        EstateService.ChangeConfiguration configuration = QueueConfiguration(fixture, provider, relaxed);
        CheckedPushPolicy policy = CheckedPushPolicy.Instance;

        PullRequestObservation pull = Assert.IsType<PullRequestObservation>(provider.Observe(Repository, "1"));
        IReadOnlyList<ChangeCheck> filtered = policy.FilterHeadChecks(configuration.Declaration, Head, pull.Checks, queued: true);

        Assert.True(pull.Complete);
        Assert.Empty(policy.RefuseHead(configuration.Declaration, Head, filtered, pull.Complete));
        Assert.Equal(OrdinaryWorkflow, Assert.Single(filtered, check => check.Name == CheckedPushStatus.QueueCheck).SourceIdentity);
        Assert.Collection(pull.Checks.Where(check => check.Name == CheckedPushStatus.QueueCheck),
            check => Assert.Equal((CheckedPushStatus.QueueWorkflow, "skipped"), (check.SourceIdentity, check.Conclusion)),
            check => Assert.Equal((OrdinaryWorkflow, "success"), (check.SourceIdentity, check.Conclusion)));
    }

    [Theory]
    [InlineData("other run head")]
    [InlineData("other job head")]
    [InlineData("other job run")]
    [InlineData("different check URL")]
    [InlineData("incomplete job page")]
    [InlineData("unavailable workflow listing")]
    [InlineData("ambiguous filename")]
    [InlineData("ambiguous ref separator")]
    public void PullRequestReportsKeepTheirOriginalInventoryWhenTheHostDoesNotEstablishTheVerifier(string evidence)
    {
        string? ambiguousPath = evidence switch
        {
            "ambiguous filename" => CheckedPushStatus.QueueWorkflow + "@ordinary.yml",
            "ambiguous ref separator" => CheckedPushStatus.QueueWorkflow + "@ordinary.yml@main",
            _ => null,
        };
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            "view" => PullRequest(Head),
            var route when route == Route + $"/commits/{Head}/check-runs?filter=latest&per_page=100" => Reply(new[]
            {
                new { total_count = 1, check_runs = new[] { CommitCheck(CheckedPushStatus.QueueCheck, 101, "failure") } },
            }),
            var route when route == Route + $"/commits/{Head}/status?per_page=100" => CommitStatus(relaxed: true),
            var route when route == Route + $"/actions/runs?head_sha={Head}&per_page=100" => evidence == "unavailable workflow listing"
                ? new(ProcessOutcome.Exited, true, 1, string.Empty, string.Empty)
                : QueueWorkflowRun(1, evidence == "other run head" ? Older : Head, "pull_request", "feature",
                    ambiguousPath ?? CheckedPushStatus.QueueWorkflow),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" when evidence == "incomplete job page" =>
                Reply(new[] { new { total_count = 2, jobs = Array.Empty<object>() } }),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" when evidence != "other run head" =>
                QueueJob(CheckedPushStatus.QueueCheck, evidence == "other job head" ? Older : Head, "failure",
                    runId: evidence == "other job run" ? 2 : 1, checkId: evidence == "different check URL" ? 102 : 101),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        PullRequestObservation pull = Assert.IsType<PullRequestObservation>(provider.Observe(Repository, "1"));

        Assert.True(pull.Complete);
        ChangeCheck check = Assert.Single(pull.Checks);
        Assert.Equal((CheckedPushStatus.QueueCheck, Head, "failure"), (check.Name, check.Head, check.Conclusion));
        Assert.Equal(ambiguousPath, check.SourceIdentity);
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

        CheckedPushQueueObservation observed = provider.ObserveCheckedPushQueueTarget(Repository, "main", Head);

        Assert.True(observed.Observation.Complete);
        Assert.Equal(2, observed.Observation.Checks.Count(check => check.Name == CheckedPushStatus.QueueCheck));
        Assert.Equal(expectedWorkflow ? 1 : 0, observed.QualifiedChecks.Count);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LandingJobsCarryWorkflowSourcesAndDefaultObservationStillFailsTheFailedVerifier(bool relaxed)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        const string groupBranch = "gh-readonly-queue/main/one";
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            var route when route == Route + $"/actions/runs?head_sha={Head}&branch=main&event=push&per_page=100" =>
                QueueWorkflowRun(1, Head, "push", "main", OrdinaryWorkflow),
            var route when route == Route + $"/actions/runs?head_sha={Head}&event=merge_group&per_page=100" =>
                QueueWorkflowRuns(Workflow(2, Head, "merge_group", groupBranch, CheckedPushStatus.QueueWorkflow),
                    Workflow(3, Head, "merge_group", groupBranch, OrdinaryWorkflow)),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" =>
                Reply(new[] { new { total_count = ChangesFlowTests.Required.Length, jobs = ChangesFlowTests.Required
                    .Select(name => new { name, head_sha = Head, status = "completed", conclusion = "success" }) } }),
            Route + "/actions/runs/2/jobs?filter=latest&per_page=100" => QueueJob(CheckedPushStatus.QueueCheck, Head, "failure"),
            Route + "/actions/runs/3/jobs?filter=latest&per_page=100" => QueueJob(CheckedPushStatus.QueueCheck, Head),
            _ => throw new ArgumentException("Unexpected provider request."),
        });
        EstateService.ChangeConfiguration configuration = QueueConfiguration(fixture, provider, relaxed);
        CheckedPushPolicy policy = CheckedPushPolicy.Instance;

        TargetObservation raw = provider.ObserveQueuedTarget(Repository, "main", Head);
        CheckedChangeTargetObservation observed = policy.ObserveTarget(configuration, queued: true, Head);
        IReadOnlyList<string> refused = policy.RefuseTarget(configuration.Declaration, queued: true, Head,
            observed.Observation.Checks, observed.QualifiedCheck);

        Assert.True(raw.Complete);
        Assert.True(observed.Observation.Complete);
        if (relaxed)
            Assert.Empty(refused);
        else
            Assert.Contains($"Check '{CheckedPushStatus.QueueCheck}' has not completed successfully.", refused);
        string?[] expected = relaxed ? [OrdinaryWorkflow] : [CheckedPushStatus.QueueWorkflow, OrdinaryWorkflow];
        Assert.Equal(expected, observed.Observation.Checks.Where(check => check.Name == CheckedPushStatus.QueueCheck).Select(check => check.SourceIdentity));
        Assert.Collection(raw.Checks.Where(check => check.Name == CheckedPushStatus.QueueCheck),
            check => Assert.Equal((CheckedPushStatus.QueueWorkflow, "failure"), (check.SourceIdentity, check.Conclusion)),
            check => Assert.Equal((OrdinaryWorkflow, "success"), (check.SourceIdentity, check.Conclusion)));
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

        CheckedPushQueueObservation observed = provider.ObserveCheckedPushQueueTarget(Repository, "main", Head);

        Assert.True(observed.Observation.Complete);
        Assert.Equal((Head, group), (observed.Observation.Head, observed.Observation.Group));
        Assert.All(observed.Observation.Checks, check => Assert.Equal(group, check.Head));
        ChangeCheck job = Assert.Single(observed.QualifiedChecks);
        Assert.Equal((CheckedPushStatus.QueueCheck, group, "success"), (job.Name, job.Head, job.Conclusion));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUnrelatedFailureWithTheReservedNameStillFailsTheLandedQueueRun(bool pushFailure)
    {
        const string unrelatedWorkflow = ".github/workflows/ordinary.yml";
        const string groupBranch = "gh-readonly-queue/main/one";
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[1] switch
        {
            var route when route == Route + $"/actions/runs?head_sha={Head}&branch=main&event=push&per_page=100" =>
                QueueWorkflowRun(1, Head, "push", "main", unrelatedWorkflow),
            var route when route == Route + $"/actions/runs?head_sha={Head}&event=merge_group&per_page=100" =>
                QueueWorkflowRuns(Workflow(2, Head, "merge_group", groupBranch, GitHubPullRequestProvider.CheckedPushQueueWorkflow),
                    Workflow(3, Head, "merge_group", groupBranch, unrelatedWorkflow)),
            Route + "/actions/runs/1/jobs?filter=latest&per_page=100" => QueueJob(CheckedPushStatus.QueueCheck, Head, pushFailure ? "failure" : "success"),
            Route + "/actions/runs/2/jobs?filter=latest&per_page=100" => QueueJob(CheckedPushStatus.QueueCheck, Head),
            Route + "/actions/runs/3/jobs?filter=latest&per_page=100" => QueueJob(CheckedPushStatus.QueueCheck, Head, pushFailure ? "success" : "failure"),
            _ => throw new ArgumentException("Unexpected provider request."),
        });

        CheckedPushQueueObservation observed = provider.ObserveCheckedPushQueueTarget(Repository, "main", Head);

        Assert.True(observed.Observation.Complete);
        Assert.Contains($"Check '{CheckedPushStatus.QueueCheck}' has not completed successfully.",
            ChangeGate.QueuedRefusals(Head, [CheckedPushStatus.QueueCheck], observed.Observation.Checks, observed.Observation.Complete));
        Assert.Single(observed.Observation.Checks, check => check.Name == CheckedPushStatus.QueueCheck && check.Conclusion == "failure");
        Assert.Equal("success", Assert.Single(observed.QualifiedChecks).Conclusion);
    }

    private static ProcessResult QueueWorkflowRun(long id, string head, string @event, string branch, string path) =>
        QueueWorkflowRuns(Workflow(id, head, @event, branch, path));

    private static object Workflow(long id, string head, string @event, string branch, string path) =>
        new { id, @event, head_branch = branch, head_sha = head, path, name = "Workflow", status = "completed", conclusion = "success" };

    private static ProcessResult QueueWorkflowRuns(params object[] workflows) =>
        Reply(new[] { new { total_count = workflows.Length, workflow_runs = workflows } });

    private static ProcessResult QueueJob(string name, string head, string conclusion = "success", long? runId = null, long? checkId = null) =>
        Reply(new[] { new { total_count = 1, jobs = new[] { new { name, head_sha = head, status = "completed", conclusion,
            run_id = runId, check_run_url = CheckUrl(checkId) } } } });

    private static object CommitCheck(string name, long? id, string conclusion) =>
        new { name, head_sha = Head, status = "completed", conclusion, url = CheckUrl(id) };

    private static string? CheckUrl(long? id) => id is null ? null : $"https://api.github.com/{Route}/check-runs/{id}";

    private static ProcessResult CommitStatus(bool relaxed) => Reply(new[]
    {
        new { total_count = relaxed ? 0 : 1, sha = Head,
            statuses = relaxed ? [] : new[] { new { context = CheckedPushStatus.Context, state = "success" } } },
    });

    private static EstateService.ChangeConfiguration QueueConfiguration(ChangesFlowTests.Fixture fixture, GitHubPullRequestProvider provider, bool relaxed)
    {
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        JsonObject entry = fixture.Entry("code");
        entry["mergeQueue"] = "required";
        string productId;
        if (relaxed)
            productId = CheckedPushStatusTests.DeclareHostStatusRelaxation(fixture, fixture.Product, signing.Signer, out _, entry);
        else
        {
            entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
            entry["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
            productId = fixture.Declare(fixture.Product, signing.Signer, entry);
        }
        var model = fixture.Estate.Load();
        var product = model.ById[productId];
        ProductChangeDeclaration declaration = Assert.Single(ProductChanges.Read(product.Body)!);
        var repository = model.ById[declaration.Repository];
        return new(product, repository, repository, provider, Repository, declaration, ["github"], [repository.Id]);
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
            Assert.Equal(new[] { "api", Route + "/rules/branches/release%2Fone?per_page=100", "--paginate", "--slurp", "--hostname", "github.com" }, info.ArgumentList);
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

        Assert.Equal(expected, provider.ObserveQueueWorkflowChange(Repository, "1", Head, "main", Older));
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

        Assert.Null(provider.ObserveQueueWorkflowChange(Repository, "1", Head, "main", Older));
    }

    [Theory]
    [InlineData("release", false)]
    [InlineData("main", true)]
    public void AChangedPullRequestTargetOrBaseDoesNotConfirmItsWorkflowDiff(string newTarget, bool moveBase)
    {
        string newTargetHead = moveBase ? OldWorkflow : Older;
        int pullReads = 0;
        List<string> requests = [];
        var provider = new GitHubPullRequestProvider(info =>
        {
            string route = info.ArgumentList[1];
            requests.Add(route);
            return route switch
            {
                "view" => ++pullReads == 1 ? PullRequest(Head) : PullRequest(Head, newTarget, newTargetHead),
                var compare when compare == Route + $"/compare/{Older}...{Head}?per_page=1"
                    => Reply(new { base_commit = new { sha = Older }, merge_base_commit = new { sha = Baseline } }),
                var compare when compare == Route + $"/compare/{newTargetHead}...{Head}?per_page=1"
                    => Reply(new { base_commit = new { sha = newTargetHead }, merge_base_commit = new { sha = Baseline } }),
                var read when read == Route + "/git/commits/" + Head => GitCommit(Head, OldRoot),
                _ => HistoryReply(route),
            };
        });
        PullRequestObservation admitted = provider.ObserveOutcome(Repository, "1");
        Assert.Equal(("main", Older), (admitted.Target, admitted.TargetHead));

        Assert.Null(provider.ObserveQueueWorkflowChange(Repository, admitted.Number, admitted.Head, admitted.Target, admitted.TargetHead));
        Assert.Collection(requests, route => Assert.Equal("view", route), route => Assert.Equal("view", route));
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

    private static ProcessResult PullRequest(string head, string target = "main", string? targetHead = null) => Reply(new
    {
        number = 1, headRefOid = head, headRefName = "feature", baseRefName = target, baseRefOid = targetHead ?? Older,
        state = "OPEN", isCrossRepository = false,
    });

    private static ProcessResult Reply<T>(T data) => new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(data), string.Empty);
}
