// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubTargetHistoryTests
{
    private const string Repository = "Example/widget";
    private const string Route = "repos/" + Repository;
    private const string BranchRoute = Route + "/branches/main";
    private static readonly string Head = new('a', 40), Older = new('b', 40), Baseline = new('c', 40), Side = new('d', 40), PriorTip = new('e', 40);
    private static readonly string OldRoot = new('1', 40), NewRoot = new('2', 40);
    private static readonly string OldGitHub = new('4', 40), NewGitHub = new('5', 40);
    private static readonly string OldWorkflows = new('6', 40), NewWorkflows = new('7', 40);
    private static readonly string OldWorkflow = new('8', 40), NewWorkflow = new('9', 40);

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
            Assert.Equal(new[] { "api", Route, "--hostname", "github.com" }, info.ArgumentList);
            return Reply(new { full_name = observedRepository, visibility });
        });

        Assert.Equal(expected, provider.ObserveVisibility(Repository));
    }

    [Fact]
    public void ReadsThePinnedFirstParentLinksAndDetectsLandedWorkflowChanges()
    {
        List<string> requests = [];
        GitHubPullRequestProvider provider = HistoryHost(requests);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Baseline,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete);
        Assert.Equal(Head, observed.Head);
        Assert.Collection(observed.Commits,
            commit => Assert.Equal(new TargetHistoryCommit(Older, false, Baseline), commit),
            commit => Assert.Equal(new TargetHistoryCommit(Head, true, Older), commit));
        Assert.DoesNotContain(CommitRoute(Side), requests);
        Assert.Single(requests, route => route == TreeRoute(OldRoot));
    }

    [Fact]
    public void LimitsTheIntervalToALandingVerifiedOnTheTargetsFirstParents()
    {
        GitHubPullRequestProvider provider = HistoryHost([]);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Baseline, Older,
            TestContext.Current.CancellationToken);
        TargetHistoryObservation outside = provider.ObserveTargetHistory(Repository, "main", Baseline, Side,
            TestContext.Current.CancellationToken);

        Assert.True(observed.Complete);
        Assert.Equal(Older, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Older, false, Baseline), Assert.Single(observed.Commits));
        Assert.False(outside.Complete);
        Assert.Null(outside.Head);
        Assert.Empty(outside.Commits);
        Assert.Contains("selected landing", outside.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ARewrittenTargetRetainsTheNewLandingAndStopsAtTheProvedCommonFirstParent()
    {
        GitHubPullRequestProvider provider = HistoryHost([]);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", PriorTip,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Head, true, Older), Assert.Single(observed.Commits));
        Assert.Equal("The audit baseline is absent from the target's first-parent history.", observed.Reason);
    }

    [Fact]
    public void AnUnreadablePriorBaselineKeepsTheVerifiedTargetHistoryAndTheReasonForTheGap()
    {
        GitHubPullRequestProvider provider = HistoryHost([], route => route == CommitRoute(PriorTip) ? Unavailable : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", PriorTip,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new[] { Baseline, Older, Head }, observed.Commits.Select(commit => commit.Commit));
        Assert.Contains("common first parent", observed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AGapRetainsVerifiedLinksButDoesNotEstablishCoverageOrProveARewrite()
    {
        GitHubPullRequestProvider provider = HistoryHost([], route => route == CommitRoute(Older) ? Unavailable : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Baseline,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.False(observed.BaselineMissing);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Head, false, Older), Assert.Single(observed.Commits));
        Assert.Contains("first-parent history could not be read completely", observed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ATruncatedWorkflowTreeLeavesTheRangeIncompleteAndKeepsTheObservedCommits()
    {
        GitHubPullRequestProvider provider = HistoryHost([], route => route == TreeRoute(NewWorkflows)
            ? Tree(NewWorkflows, "vericairn-checked-push.yml", "blob", NewWorkflow, truncated: true) : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Baseline,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal(new[] { Older, Head }, observed.Commits.Select(commit => commit.Commit));
        Assert.Contains("queue workflow could not be read", observed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AStopDuringTheWalkRetainsTheObservedLinkWithoutContinuingHostReads()
    {
        using var stop = new CancellationTokenSource();
        List<string> requests = [];
        GitHubPullRequestProvider provider = HistoryHost(requests, route =>
        {
            if (route == CommitRoute(Older)) stop.Cancel();
            return null;
        });

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Baseline, cancellationToken: stop.Token);

        Assert.False(observed.Complete);
        Assert.Equal(new TargetHistoryCommit(Head, false, Older), Assert.Single(observed.Commits));
        Assert.Contains("canceled", observed.Reason, StringComparison.Ordinal);
        Assert.Equal(new[] { BranchRoute, CommitRoute(Head), CommitRoute(Older) }, requests);
    }

    private static GitHubPullRequestProvider HistoryHost(List<string> requests, Func<string, ProcessResult?>? response = null) => new(info =>
    {
        string route = info.ArgumentList[1];
        Assert.Equal(new[] { "api", route, "--hostname", "github.com" }, info.ArgumentList);
        requests.Add(route);
        return response?.Invoke(route) ?? HistoryReply(route);
    });

    private static ProcessResult HistoryReply(string route) => route switch
    {
        BranchRoute => Reply(new { name = "main", commit = new { sha = Head } }),
        _ when route == CommitRoute(Head) => GitCommit(Head, NewRoot, Older, Side),
        _ when route == CommitRoute(Older) => GitCommit(Older, OldRoot, Baseline),
        _ when route == CommitRoute(Baseline) => GitCommit(Baseline, OldRoot),
        _ when route == CommitRoute(PriorTip) => GitCommit(PriorTip, OldRoot, Older),
        _ when route == TreeRoute(OldRoot) => Tree(OldRoot, ".github", "tree", OldGitHub),
        _ when route == TreeRoute(NewRoot) => Tree(NewRoot, ".github", "tree", NewGitHub),
        _ when route == TreeRoute(OldGitHub) => Tree(OldGitHub, "workflows", "tree", OldWorkflows),
        _ when route == TreeRoute(NewGitHub) => Tree(NewGitHub, "workflows", "tree", NewWorkflows),
        _ when route == TreeRoute(OldWorkflows) => Tree(OldWorkflows, "vericairn-checked-push.yml", "blob", OldWorkflow),
        _ when route == TreeRoute(NewWorkflows) => Tree(NewWorkflows, "vericairn-checked-push.yml", "blob", NewWorkflow),
        _ => throw new ArgumentException("Unexpected provider request."),
    };

    private static string CommitRoute(string sha) => Route + "/git/commits/" + sha;

    private static string TreeRoute(string sha) => Route + "/git/trees/" + sha;

    private static ProcessResult GitCommit(string sha, string tree, params string[] parents) =>
        Reply(new { sha, tree = new { sha = tree }, parents = parents.Select(parent => new { sha = parent }) });

    private static ProcessResult Tree(string sha, string path, string type, string entrySha, bool truncated = false) =>
        Reply(new { sha, truncated, tree = new[] { new { path, type, sha = entrySha, mode = type == "tree" ? "040000" : "100644" } } });

    private static ProcessResult Unavailable => new(ProcessOutcome.Exited, true, 1, string.Empty, string.Empty);

    private static ProcessResult Reply<T>(T body) => new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(body), string.Empty);
}
