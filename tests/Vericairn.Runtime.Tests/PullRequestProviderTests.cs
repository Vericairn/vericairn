// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class PullRequestProviderTests
{
    private static readonly string Head = new('a', 40);
    private static readonly string MergeCommit = new('b', 40);
    private static readonly string TargetHead = new('c', 40);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothImplementationsOpenObserveMergeAndObserveTheExactTargetCommit(bool github)
    {
        var recorded = new RecordedGitHub();
        var memory = new MemoryPullRequestProvider { Checks = [new("tests", Head, "completed", "success")] };
        memory.SetTarget("Example/widget", new("main", MergeCommit, [new("tests", MergeCommit, "completed", "success")]));
        IPullRequestProvider provider = github ? new GitHubPullRequestProvider(recorded.Run) : memory;
        Assert.Equal(IPullRequestProvider.Contract, provider.Descriptor.Contract);
        ChangeReceipt opened = provider.Open("Example/widget", "work/change", "main", Head, "Checked change", "Review it.");
        Assert.Equal("1", opened.PullRequest);
        PullRequestObservation pull = provider.Observe("Example/widget", "1")!;
        Assert.Equal(Head, pull.Head);
        Assert.Equal("main", pull.Target);
        Assert.Equal(github ? TargetHead : null, pull.TargetHead);
        Assert.Empty(ChangeGate.Refusals(Head, ["tests"], pull.Checks, pull.Complete));
        ChangeReceipt merged = provider.Merge("Example/widget", "1", Head);
        Assert.Equal(MergeCommit, merged.MergeCommit);
        TargetObservation target = provider.ObserveTarget("Example/widget", "main", MergeCommit);
        Assert.Empty(ChangeGate.Refusals(MergeCommit, ["tests"], target.Checks, target.Complete));
        if (github)
        {
            string[] merge = recorded.Calls.Single(c => c[0] == "api" && c[1] == "repos/Example/widget/pulls/1/merge");
            Assert.Equal("PUT", merge[Array.IndexOf(merge, "--method") + 1]);
            Assert.Contains("sha=" + Head, merge);
            Assert.Contains("merge_method=merge", merge);
            Assert.DoesNotContain(merge, a => a.StartsWith("commit_", StringComparison.Ordinal));
            Assert.DoesNotContain("--auto", merge);
            Assert.Contains(recorded.Calls, c => c.Any(a => a.Contains("head_sha=" + MergeCommit, StringComparison.Ordinal) && a.Contains("event=push", StringComparison.Ordinal)));
            Assert.DoesNotContain(recorded.Calls, c => c.Contains("auth"));
        }
    }

    [Theory]
    [InlineData("NotStarted", false)]
    [InlineData("TimedOut", true)]
    [InlineData("OutputLimitExceeded", true)]
    [InlineData("Canceled", true)]
    [InlineData("Failed", true)]
    public void IncompleteProviderReadsNeverBecomeSuccessfulChecks(string outcome, bool started)
    {
        var provider = new GitHubPullRequestProvider(_ => new(Enum.Parse<ProcessOutcome>(outcome), started, null, "{}", "untrusted diagnostics"));
        ProviderRefusedException error = Assert.Throws<ProviderRefusedException>(() => provider.Observe("Example/widget", "1"));
        Assert.DoesNotContain("untrusted", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PUBLIC", RepositoryVisibility.Public)]
    [InlineData("PRIVATE", RepositoryVisibility.Private)]
    [InlineData("INTERNAL", RepositoryVisibility.Internal)]
    public void TheProviderReadsVisibilityForTheExactRepository(string reported, RepositoryVisibility expected)
    {
        int calls = 0;
        var provider = new GitHubPullRequestProvider(info =>
        {
            calls++;
            Assert.Equal(["repo", "view", "github.com/Example/widget", "--json", "nameWithOwner,visibility"], info.ArgumentList);
            return Success(JsonSerializer.Serialize(new { nameWithOwner = "example/WIDGET", visibility = reported }));
        });
        Assert.Equal(expected, provider.ObserveRepositoryVisibility("Example/widget", TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("[]", 0)]
    [InlineData("{}", 0)]
    [InlineData("""{"nameWithOwner":"Example/widget","visibility":true}""", 0)]
    [InlineData("""{"nameWithOwner":"Example/widget","visibility":"UNKNOWN"}""", 0)]
    [InlineData("""{"nameWithOwner":"Example/widget","visibility":"PUBLIC","visibility":"PRIVATE"}""", 0)]
    [InlineData("""{"nameWithOwner":"Example/widget","visibility":"PUBLIC"}""", 1)]
    public void TheProviderRefusesAnIncompleteVisibilityObservation(string response, int exit)
    {
        var provider = new GitHubPullRequestProvider(_ => new(ProcessOutcome.Exited, true, exit, response, "untrusted diagnostics"));
        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => provider.ObserveRepositoryVisibility("Example/widget", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("untrusted", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"nameWithOwner":"Example/other","visibility":"PUBLIC"}""")]
    [InlineData("""{"visibility":"PUBLIC"}""")]
    [InlineData("""{"nameWithOwner":"Example/other","nameWithOwner":"Example/widget","visibility":"PUBLIC"}""")]
    public void TheTypedVisibilityReadRejectsAnUnboundRepository(string response)
    {
        var provider = new GitHubPullRequestProvider(_ => Success(response));

        Assert.Throws<ProviderRefusedException>(() => provider.ObserveRepositoryVisibility("Example/widget", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("NotStarted", false)]
    [InlineData("TimedOut", true)]
    [InlineData("OutputLimitExceeded", true)]
    [InlineData("Canceled", true)]
    [InlineData("Failed", true)]
    public void MergeKeepsUnknownEffectsUncertain(string outcome, bool started)
    {
        var provider = new GitHubPullRequestProvider(_ => new(Enum.Parse<ProcessOutcome>(outcome), started, null, string.Empty, "untrusted diagnostics"));
        Exception exception = started
            ? Assert.Throws<ProviderUncertainException>(() => provider.Merge("Example/widget", "1", Head))
            : Assert.Throws<ProviderRefusedException>(() => provider.Merge("Example/widget", "1", Head));
        Assert.DoesNotContain("untrusted", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondPageFailureCannotBeHiddenBySuccessfulFirstPageChecks()
    {
        var output = new RecordedGitHub();
        var provider = new GitHubPullRequestProvider(info =>
        {
            if (info.ArgumentList.Any(a => a.Contains("/check-runs?", StringComparison.Ordinal)))
            {
                Assert.Contains("--paginate", info.ArgumentList);
                Assert.Contains("--slurp", info.ArgumentList);
                return Success(JsonSerializer.Serialize(new[] {
                    new { total_count = 2, check_runs = new[] { new { name = "tests", head_sha = Head, status = "completed", conclusion = "success" } } },
                    new { total_count = 2, check_runs = new[] { new { name = "another", head_sha = Head, status = "completed", conclusion = "failure" } } },
                }));
            }
            return output.Run(info);
        });
        PullRequestObservation observed = provider.Observe("Example/widget", "1")!;
        Assert.Equal(2, observed.Checks.Count);
        Assert.NotEmpty(ChangeGate.Refusals(Head, ["tests"], observed.Checks, observed.Complete));
    }

    [Fact]
    public void ChecksForAnotherCommitAndLegacyStatusFailuresArePreserved()
    {
        var output = new RecordedGitHub();
        var provider = new GitHubPullRequestProvider(info =>
        {
            if (info.ArgumentList.Any(a => a.Contains("/status?", StringComparison.Ordinal)))
                return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, sha = MergeCommit, statuses = new[] { new { context = "legacy", state = "failure" } } } }));
            return output.Run(info);
        });
        PullRequestObservation observed = provider.Observe("Example/widget", "1")!;
        Assert.Contains(observed.Checks, c => c.Name == "legacy" && c.Head == MergeCommit && c.Conclusion == "failure");
        Assert.NotEmpty(ChangeGate.Refusals(Head, ["tests"], observed.Checks, true));
    }

    [Fact]
    public void AnOpeningRefusesAPushedHeadThatMovedBeforeTheRequest()
    {
        int calls = 0;
        var provider = new GitHubPullRequestProvider(_ => { calls++; return Success(JsonSerializer.Serialize(new { sha = MergeCommit })); });
        Assert.Throws<ProviderRefusedException>(() => provider.Open("Example/widget", "work/change", "main", Head, "Change", "Body"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void AStartedOpeningWithAnUnreadableReceiptStaysUncertain()
    {
        var output = new RecordedGitHub();
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList[0] == "pr" && info.ArgumentList[1] == "view"
            ? new(ProcessOutcome.TimedOut, true, null, string.Empty, string.Empty) : output.Run(info));
        Assert.Throws<ProviderUncertainException>(() => provider.Open("Example/widget", "work/change", "main", Head, "Change", "Body"));
        Assert.Contains(output.Calls, c => c[0] == "pr" && c[1] == "create");
    }

    // CODE-81: both implementations report the pull request's title and description and create the merge commit with exactly the message given, its
    // first line the commit's title and the rest its body, so the repository's default message never replaces the message checked.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothImplementationsReportTheTitleAndMergeWithExactlyTheGivenMessage(bool github)
    {
        var recorded = new RecordedGitHub();
        var memory = new MemoryPullRequestProvider { Checks = [new("tests", Head, "completed", "success")] };
        IPullRequestProvider provider = github ? new GitHubPullRequestProvider(recorded.Run) : memory;
        provider.Open("Example/widget", "work/change", "main", Head, "Checked change", "Review it.");
        PullRequestObservation observed = provider.Observe("Example/widget", "1")!;
        Assert.Equal(("Checked change", "Review it."), (observed.Title, observed.Body));
        ChangeReceipt merged = provider.Merge("Example/widget", "1", Head, "Merge pull request #1 from Example/work/change\n\nChecked change");
        Assert.Equal(MergeCommit, merged.MergeCommit);
        if (!github)
        {
            Assert.Equal("Merge pull request #1 from Example/work/change\n\nChecked change", memory.MergeMessage);
            return;
        }
        string[] merge = recorded.Calls.Single(c => c[0] == "api" && c[1] == "repos/Example/widget/pulls/1/merge");
        Assert.Contains("sha=" + Head, merge);
        Assert.Contains("merge_method=merge", merge);
        Assert.Contains("commit_title=Merge pull request #1 from Example/work/change", merge);
        Assert.Contains("commit_message=Checked change", merge);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothImplementationsKeepTheMergePinnedWhenTheHeadMovesAfterChecks(bool github)
    {
        var recorded = new RecordedGitHub();
        var memory = new MemoryPullRequestProvider { Checks = [new("tests", Head, "completed", "success")] };
        IPullRequestProvider provider = github ? new GitHubPullRequestProvider(recorded.Run) : memory;
        provider.Open("Example/widget", "work/change", "main", Head, "Change", "Body");
        Assert.Empty(ChangeGate.Refusals(Head, ["tests"], provider.Observe("Example/widget", "1")!.Checks, true));
        recorded.CurrentHead = MergeCommit;
        memory.Set("Example/widget", new("1", "work/change", "main", MergeCommit, "open", null, []));
        Exception error = Assert.ThrowsAny<Exception>(() => provider.Merge("Example/widget", "1", Head));
        Assert.True(error is ProviderRefusedException or ProviderUncertainException);
        Assert.Equal("open", provider.Observe("Example/widget", "1")!.State);
    }

    [Fact]
    public void TruncatedInventoriesCannotAuthorizeAMerge()
    {
        var output = new RecordedGitHub();
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList.Any(a => a.Contains("/check-runs?", StringComparison.Ordinal))
            ? Success(JsonSerializer.Serialize(new[] { new { total_count = 2, check_runs = new[] { new { name = "tests", head_sha = Head, status = "completed", conclusion = "success" } } } }))
            : output.Run(info));
        Assert.Throws<ProviderRefusedException>(() => provider.Observe("Example/widget", "1"));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("head")]
    public void MissingCheckMetadataCannotBecomeAQualifiedObservation(string missing)
    {
        var output = new RecordedGitHub();
        var provider = new GitHubPullRequestProvider(info => info.ArgumentList.Any(a => a.Contains("/check-runs?", StringComparison.Ordinal))
            ? Success(JsonSerializer.Serialize(new[] { new { total_count = 1, check_runs = new[] {
                new { name = missing == "name" ? "" : "tests", head_sha = missing == "head" ? "" : Head, status = "completed", conclusion = "success" } } } }))
            : output.Run(info));
        Assert.Throws<ProviderRefusedException>(() => provider.Observe("Example/widget", "1"));
    }

    // A merge group's commit, as a host's queue entry names it: it is never the pull request's head.
    private static readonly string GroupCommit = new('c', 40);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheGitHubProviderEnqueuesOnlyThePinnedHeadAndConfirmsThePlaceByThePullRequestsOwnHead(bool groupBuilt)
    {
        var calls = new List<string[]>();
        bool queued = false;
        var provider = new GitHubPullRequestProvider(info =>
        {
            string[] args = [.. info.ArgumentList];
            calls.Add(args);
            Assert.Equal("gh", info.FileName);
            Assert.Equal(["api", "graphql"], args[..2]);
            string query = args.Single(a => a.StartsWith("query=", StringComparison.Ordinal));
            if (query.Contains("enqueuePullRequest", StringComparison.Ordinal))
            {
                queued = true;
                return Success("""{"data":{"enqueuePullRequest":{"mergeQueueEntry":{"state":"QUEUED"}}}}""");
            }
            if (query.Contains("timelineItems", StringComparison.Ordinal)) return Success("""{"data":{"repository":{"pullRequest":{"number":1,"timelineItems":{"nodes":[]}}}}}""");
            // As the host answers: the entry's head commit is the merge group's commit, or null before a group is built.
            return Success(JsonSerializer.Serialize(new { data = new { repository = new { pullRequest = new { id = "PR_kwDOexample", number = 1, headRefOid = Head,
                isMergeQueueEnabled = true, mergeQueueEntry = queued ? new { state = "AWAITING_CHECKS", headCommit = groupBuilt ? new { oid = GroupCommit } : null } : null } } } }));
        });
        Assert.Equal(new MergeQueueObservation(true, "absent", Head), provider.ObserveQueue("Example/widget", "1"));
        Assert.Equal("1", provider.Enqueue("Example/widget", "1", Head).PullRequest);
        string[] mutation = calls.Single(c => c.Any(a => a.Contains("enqueuePullRequest", StringComparison.Ordinal)));
        Assert.Contains("id=PR_kwDOexample", mutation);
        Assert.Contains("head=" + Head, mutation);
        Assert.Contains("expectedHeadOid:$head", mutation.Single(a => a.StartsWith("query=", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(new MergeQueueObservation(true, "queued", Head) { Group = groupBuilt ? GroupCommit : null }, provider.ObserveQueue("Example/widget", "1"));
        // A head that moved is never enqueued, and nothing merges directly.
        Assert.Throws<ProviderRefusedException>(() => provider.Enqueue("Example/widget", "1", MergeCommit));
        Assert.Single(calls, c => c.Any(a => a.Contains("enqueuePullRequest", StringComparison.Ordinal)));
        Assert.DoesNotContain(calls, c => c.Any(a => a.EndsWith("/merge", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("UNMERGEABLE", null, "unmergeable")]
    [InlineData(null, "CI_FAILURE", "failed")]
    [InlineData(null, "MERGE_CONFLICT", "failed")]
    [InlineData(null, "MANUAL", "removed")]
    [InlineData(null, "something odd!", "removed")]
    [InlineData(null, null, "absent")]
    public void TheGitHubProviderReadsAQueueEntryOrItsLatestRemovalAsTheQueuesOutcome(string? entry, string? reason, string state)
    {
        var provider = new GitHubPullRequestProvider(info =>
        {
            string query = info.ArgumentList.Single(a => a.StartsWith("query=", StringComparison.Ordinal));
            if (query.Contains("timelineItems", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new { data = new { repository = new { pullRequest = new { number = 1, timelineItems = new { nodes = new[] { new { createdAt = "2026-11-13T07:15:30Z", reason } }.Where(_ => reason is not null).ToArray() } } } } }));
            return Success(JsonSerializer.Serialize(new { data = new { repository = new { pullRequest = new { id = "PR_kwDOexample", number = 1, headRefOid = Head,
                isMergeQueueEnabled = true, mergeQueueEntry = entry is null ? null : new { state = entry, headCommit = new { oid = GroupCommit } } } } } }));
        });
        MergeQueueObservation observed = provider.ObserveQueue("Example/widget", "1");
        Assert.True(observed.Complete);
        Assert.Equal(state, observed.State);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(entry is null ? null : GroupCommit, observed.Group);
        Assert.Equal(reason switch { null => null, "something odd!" => "UNKNOWN", _ => reason }, observed.Reason);
        Assert.Equal(reason is null ? null : new DateTimeOffset(2026, 11, 13, 7, 15, 30, TimeSpan.Zero), observed.RemovedAt);
    }

    // FIX-173: each removal reason GitHub's timeline recorded on real pull requests, as a read-only query of their
    // RemovedFromMergeQueueEvent answered it in November 2026, and the documented webhook reasons that mean the same. A removal for
    // failed checks is a failure, where failed_checks read as a plain removal; the removal GitHub records beside each merge the queue makes
    // takes nothing out unmerged, so the change reads absent until its pull request reads merged, where merged read as an unmerged removal.
    [Theory]
    [InlineData("failed_checks", "FAILED_CHECKS", "failed")]
    [InlineData("merge_conflict", "MERGE_CONFLICT", "failed")]
    [InlineData("merged", "MERGED", "absent")]
    [InlineData("CI_FAILURE", "CI_FAILURE", "failed")]
    [InlineData("CI_TIMEOUT", "CI_TIMEOUT", "failed")]
    [InlineData("MERGE", "MERGE", "absent")]
    [InlineData("ALREADY_MERGED", "ALREADY_MERGED", "absent")]
    [InlineData("MANUAL", "MANUAL", "removed")]
    [InlineData("QUEUE_CLEARED", "QUEUE_CLEARED", "removed")]
    public void TheGitHubProviderReadsEachRemovalReasonAsGitHubSendsIt(string sent, string token, string state)
    {
        var provider = new GitHubPullRequestProvider(info =>
        {
            string query = info.ArgumentList.Single(a => a.StartsWith("query=", StringComparison.Ordinal));
            if (query.Contains("timelineItems", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new { data = new { repository = new { pullRequest = new { number = 1, timelineItems = new { nodes = new[] { new { createdAt = "2026-11-23T06:17:21Z", reason = sent } } } } } } }));
            return Success(JsonSerializer.Serialize(new { data = new { repository = new { pullRequest = new { id = "PR_kwDOexample", number = 1, headRefOid = Head,
                isMergeQueueEnabled = true, mergeQueueEntry = (object?)null } } } }));
        });
        MergeQueueObservation observed = provider.ObserveQueue("Example/widget", "1");
        Assert.Equal(new MergeQueueObservation(true, state, Head, token) { RemovedAt = new DateTimeOffset(2026, 11, 23, 6, 17, 21, TimeSpan.Zero) }, observed);
    }

    [Theory]
    [InlineData("merge_queue_merge")]
    [InlineData("push")]
    public void TheGitHubQueuedTargetOfACommitLandedInsideAGroupReadsTheRunsOfTheGroupThatLandedIt(string kind)
    {
        string before = new('d', 40), group = new('e', 40), newer = new('f', 40);
        var calls = new List<string[]>();
        var provider = new GitHubPullRequestProvider(info =>
        {
            string[] args = [.. info.ArgumentList];
            calls.Add(args);
            string route = args[1];
            if (route.StartsWith("repos/Example/widget/activity?", StringComparison.Ordinal))
            {
                Assert.Contains("activity_type=merge_queue_merge", route, StringComparison.Ordinal);
                // A host that ignored the filter could answer with a direct push, which names no group.
                return Success(JsonSerializer.Serialize(new[] { new { before = group, after = newer, @ref = "refs/heads/main", activity_type = "merge_queue_merge" },
                    new { before, after = group, @ref = "refs/heads/main", activity_type = kind } }));
            }
            if (route.StartsWith("repos/Example/widget/compare/", StringComparison.Ordinal))
            {
                // The merge commit is in the newer push's history and in the group's head, and not in the commit before the group landed.
                string compared = route["repos/Example/widget/compare/".Length..];
                return Success(compared == MergeCommit + "..." + before ? "behind\n" : "ahead\n");
            }
            string commit = route.Contains("head_sha=" + group, StringComparison.Ordinal) ? group : MergeCommit;
            if (route.Contains("/actions/runs?", StringComparison.Ordinal) && route.Contains("event=push", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new[] { new { total_count = commit == group ? 1 : 0, workflow_runs = commit == group
                    ? new[] { new { id = 10, name = "CI", head_sha = group, head_branch = "main", @event = "push", status = "completed", conclusion = "success" } } : [] } }));
            if (route.Contains("/actions/runs?", StringComparison.Ordinal) && route.Contains("event=merge_group", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new[] { new { total_count = commit == group ? 1 : 0, workflow_runs = commit == group
                    ? new[] { new { id = 11, name = "CI", head_sha = group, head_branch = "gh-readonly-queue/main/pr-2-" + before, @event = "merge_group", status = "completed", conclusion = "success" } } : [] } }));
            if (route.Contains("/runs/10/jobs?", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, jobs = new[] { new { name = "tests", head_sha = group, status = "completed", conclusion = "skipped" } } } }));
            if (route.Contains("/runs/11/jobs?", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, jobs = new[] { new { name = "tests", head_sha = group, status = "completed", conclusion = "success" } } } }));
            throw new InvalidOperationException("Unscripted provider invocation.");
        });
        TargetObservation target = provider.ObserveQueuedTarget("Example/widget", "main", MergeCommit);
        Assert.True(target.Complete);
        if (kind == "push")
        {
            // No group is established, so the merge commit's own empty inventory stands and its checks stay pending.
            Assert.Null(target.Group);
            Assert.Empty(target.Checks);
            Assert.DoesNotContain(calls, c => c[1].Contains("head_sha=" + group, StringComparison.Ordinal));
            return;
        }
        Assert.Equal((MergeCommit, group), (target.Head, target.Group));
        Assert.All(target.Checks, c => Assert.Equal(group, c.Head));
        Assert.Empty(ChangeGate.QueuedRefusals(group, ["tests"], target.Checks, target.Complete));
        // Never a newer run: the newer push's head is compared, never observed.
        Assert.DoesNotContain(calls, c => c[1].Contains("head_sha=" + newer, StringComparison.Ordinal));
    }

    [Fact]
    public void AGroupThatCannotBeEstablishedLeavesTheCommitsOwnEmptyInventory()
    {
        var provider = new GitHubPullRequestProvider(info =>
        {
            string route = info.ArgumentList[1];
            if (route.StartsWith("repos/Example/widget/activity?", StringComparison.Ordinal)) return new(ProcessOutcome.Exited, true, 1, string.Empty, "Not found.");
            if (route.Contains("/actions/runs?", StringComparison.Ordinal))
                return Success(JsonSerializer.Serialize(new[] { new { total_count = 0, workflow_runs = Array.Empty<object>() } }));
            throw new InvalidOperationException("Unscripted provider invocation.");
        });
        TargetObservation target = provider.ObserveQueuedTarget("Example/widget", "main", MergeCommit);
        Assert.True(target.Complete);
        Assert.Null(target.Group);
        Assert.Empty(target.Checks);
        Assert.NotEmpty(ChangeGate.QueuedRefusals(MergeCommit, ["tests"], target.Checks, target.Complete));
    }

    [Fact]
    public void AGitHubQueueAnswerWithErrorsIsIncompleteAndAWrongQueueRunIsIncomplete()
    {
        var errors = new GitHubPullRequestProvider(_ => Success("""{"data":null,"errors":[{"message":"untrusted diagnostics"}]}"""));
        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => errors.ObserveQueue("Example/widget", "1"));
        Assert.DoesNotContain("untrusted", refused.Message, StringComparison.Ordinal);
        var other = new GitHubPullRequestProvider(Runs("gh-readonly-queue/release/pr-1-" + Head));
        Assert.False(other.ObserveQueuedTarget("Example/widget", "main", MergeCommit).Complete);
    }

    [Theory]
    [InlineData("main", false)]
    [InlineData("main/release", true)]
    public void AQueueGroupMustBelongToTheExactTargetBranch(string branch, bool sameTarget)
    {
        var provider = new GitHubPullRequestProvider(Runs("gh-readonly-queue/main/release/pr-1-" + Head, branch));

        TargetObservation observed = provider.ObserveQueuedTarget("Example/widget", branch, MergeCommit);

        Assert.Equal(sameTarget, observed.Complete);
        Assert.Equal(sameTarget, ChangeGate.QueuedRefusals(MergeCommit, ["tests"], observed.Checks, observed.Complete).Count == 0);
    }

    [Fact]
    public void TheGitHubQueuedTargetReadsTheQueuesRunOfTheExactCommitBesideThePushRun()
    {
        var calls = new List<string[]>();
        var provider = new GitHubPullRequestProvider(info => { calls.Add([.. info.ArgumentList]); return Runs("gh-readonly-queue/main/pr-1-" + Head)(info); });
        TargetObservation target = provider.ObserveQueuedTarget("Example/widget", "main", MergeCommit);
        Assert.True(target.Complete);
        Assert.Contains(target.Checks, c => c.Name == "tests" && c.Conclusion == "skipped");
        Assert.Empty(ChangeGate.QueuedRefusals(MergeCommit, ["tests"], target.Checks, target.Complete));
        Assert.NotEmpty(ChangeGate.Refusals(MergeCommit, ["tests"], target.Checks, target.Complete));
        Assert.Contains(calls, c => c.Any(a => a.Contains("head_sha=" + MergeCommit, StringComparison.Ordinal) && a.Contains("event=merge_group", StringComparison.Ordinal)));
        Assert.Contains(calls, c => c.Any(a => a.Contains("head_sha=" + MergeCommit, StringComparison.Ordinal) && a.Contains("event=push", StringComparison.Ordinal)));
    }

    // The runs of the merge commit: main's push run, whose job the queue's run already passed and is skipped, and the queue's own run.
    private static Func<ProcessStartInfo, ProcessResult> Runs(string queueBranch, string branch = "main") => info =>
    {
        string route = info.ArgumentList[1];
        if (route.Contains("/actions/runs?", StringComparison.Ordinal) && route.Contains("event=push", StringComparison.Ordinal))
            return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, workflow_runs = new[] { new { id = 10, name = "CI", head_sha = MergeCommit, head_branch = branch, @event = "push", status = "completed", conclusion = "success" } } } }));
        if (route.Contains("/actions/runs?", StringComparison.Ordinal) && route.Contains("event=merge_group", StringComparison.Ordinal))
            return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, workflow_runs = new[] { new { id = 11, name = "CI", head_sha = MergeCommit, head_branch = queueBranch, @event = "merge_group", status = "completed", conclusion = "success" } } } }));
        if (route.Contains("/runs/10/jobs?", StringComparison.Ordinal))
            return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, jobs = new[] { new { name = "tests", head_sha = MergeCommit, status = "completed", conclusion = "skipped" } } } }));
        if (route.Contains("/runs/11/jobs?", StringComparison.Ordinal))
            return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, jobs = new[] { new { name = "tests", head_sha = MergeCommit, status = "completed", conclusion = "success" } } } }));
        throw new InvalidOperationException("Unscripted provider invocation.");
    };

    [Fact]
    public void TheMemoryProviderRefusesADirectMergeWhereAQueueIsRequiredAndSettlesItsQueue()
    {
        var memory = new MemoryPullRequestProvider { Checks = [new("tests", Head, "completed", "success")], QueueRequired = true };
        memory.Open("Example/widget", "work/change", "main", Head, "Change", "Body");
        Assert.Throws<ProviderRefusedException>(() => memory.Merge("Example/widget", "1", Head));
        Assert.Throws<ProviderRefusedException>(() => memory.Enqueue("Example/widget", "1", MergeCommit));
        Assert.Equal("1", memory.Enqueue("Example/widget", "1", Head).PullRequest);
        Assert.Equal(new MergeQueueObservation(true, "queued", Head) { Group = MergeCommit }, memory.ObserveQueue("Example/widget", "1"));
        Assert.Throws<ProviderRefusedException>(() => memory.Enqueue("Example/widget", "1", Head));
        memory.SettleQueue("Example/widget", "1", "merged");
        Assert.Equal(("merged", MergeCommit), (memory.Observe("Example/widget", "1")!.State, memory.Observe("Example/widget", "1")!.MergeCommit));
        Assert.Equal(new MergeQueueObservation(true, "absent", Head), memory.ObserveQueue("Example/widget", "1"));
        Assert.Equal(2, memory.Effects);
    }

    private static ProcessResult Success(string output = "") => new(ProcessOutcome.Exited, true, 0, output, string.Empty);

    private sealed class RecordedGitHub
    {
        internal List<string[]> Calls { get; } = [];
        internal string CurrentHead { get; set; } = Head;
        private bool merged;

        internal ProcessResult Run(ProcessStartInfo info)
        {
            Assert.Equal("gh", info.FileName);
            string[] args = info.ArgumentList.ToArray();
            Calls.Add(args);
            if (args[0] == "pr" && args[1] == "create") return Success();
            if (args[0] == "api" && args[1] == "repos/Example/widget/pulls/1/merge")
            {
                if (!args.Contains("sha=" + CurrentHead)) return new(ProcessOutcome.Exited, true, 1, string.Empty, "Head mismatch.");
                merged = true;
                return Success();
            }
            if (args[0] == "pr" && args[1] == "view")
                return Success(JsonSerializer.Serialize(new { number = 1, headRefOid = CurrentHead, headRefName = "work/change", baseRefName = "main", baseRefOid = TargetHead,
                    state = merged ? "MERGED" : "OPEN", mergeCommit = merged ? new { oid = MergeCommit } : null, isCrossRepository = false, title = "Checked change", body = "Review it." }));
            if (args[0] == "api")
            {
                if (args[1].Contains("/check-runs?", StringComparison.Ordinal))
                    return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, check_runs = new[] { new { name = "tests", head_sha = Head, status = "completed", conclusion = "success" } } } }));
                if (args[1].Contains("/status?", StringComparison.Ordinal)) return Success(JsonSerializer.Serialize(new[] { new { total_count = 0, sha = Head, statuses = Array.Empty<object>() } }));
                if (args[1].Contains("/actions/runs?", StringComparison.Ordinal))
                    return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, workflow_runs = new[] { new { id = 10, name = "CI", head_sha = MergeCommit, head_branch = "main", @event = "push", status = "completed", conclusion = "success" } } } }));
                if (args[1].Contains("/jobs?", StringComparison.Ordinal))
                    return Success(JsonSerializer.Serialize(new[] { new { total_count = 1, jobs = new[] { new { name = "tests", head_sha = MergeCommit, status = "completed", conclusion = "success" } } } }));
                if (args[1].Contains("/commits/", StringComparison.Ordinal)) return Success(JsonSerializer.Serialize(new { sha = Head }));
            }
            throw new InvalidOperationException("Unscripted provider invocation.");
        }
    }
}
