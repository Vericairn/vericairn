// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitHubTargetHistoryTests
{
    private sealed record HistoryNode(string Sha, string Tree, string[] Parents)
    {
        public object?[] ComparisonRow => [Sha, Tree, Parents];
    }

    [Theory]
    [InlineData("tip", 1)]
    [InlineData("tip", 2)]
    [InlineData("comparison", 1)]
    [InlineData("comparison", 2)]
    public void RetriesAFailedTargetHistoryRequestOnce(string request, int failures)
    {
        HistoryNode basis = Node(1);
        HistoryNode tip = Node(2, basis.Sha);
        string target = request == "tip" ? BranchRoute : CompareRoute(basis.Sha, tip.Sha);
        List<string> requests = [];
        int attempts = 0;
        GitHubPullRequestProvider provider = PagedHost([basis, tip], tip.Sha, requests,
            (route, _) => route == target && ++attempts <= failures ? Unavailable : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, attempts);
        Assert.Equal(2, requests.Count(route => route == target));
        Assert.Equal(failures == 1, observed.Complete);
        if (failures == 2)
        {
            Assert.Empty(observed.Commits);
            Assert.Contains("not known", observed.Reason, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(tip.Sha, Assert.Single(observed.Commits).Commit);
        }
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("missing")]
    [InlineData("canceled")]
    public void RetainsOnlyCommitsThatCanBePlacedAfterAnInterruptedPageList(string ending)
    {
        HistoryNode basis = Node(1);
        HistoryNode side = Node(2, basis.Sha);
        HistoryNode tip = Node(3, basis.Sha, side.Sha);
        HistoryNode unplaced = Node(4, basis.Sha);
        using var stop = new CancellationTokenSource();
        List<string> requests = [];
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        GitHubPullRequestProvider provider = PagedHost([basis, side, tip, unplaced], tip.Sha, requests, (route, _) =>
        {
            if (route != comparison) return null;
            string page = ComparisonPage(3, basis.Sha, [side.ComparisonRow, tip.ComparisonRow]);
            if (ending == "canceled") stop.Cancel();
            return new(ending == "canceled" ? ProcessOutcome.Canceled : ProcessOutcome.Exited, true,
                ending == "missing" ? 0 : 1, page + "\n", string.Empty);
        });

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", basis.Sha, cancellationToken: stop.Token);

        Assert.False(observed.Complete);
        Assert.False(observed.BaselineMissing);
        Assert.Equal(tip.Sha, observed.Head);
        Assert.Equal(tip.Sha, Assert.Single(observed.Commits).Commit);
        TargetHistoryAddition addition = Assert.Single(observed.AdditionalCommits);
        Assert.Equal((side.Sha, tip.Sha), (addition.Commit, addition.Landing));
        Assert.Contains("reported 3 commits", observed.Reason, StringComparison.Ordinal);
        Assert.Equal(ending == "canceled" ? 1 : 2, requests.Count(route => route == comparison));
        if (ending == "canceled")
            Assert.Equal([BranchRoute, comparison], requests);
    }

    [Fact]
    public void ThePinnedTipCanBePlacedWhenOnlyTheOldestComparisonPageArrives()
    {
        HistoryNode basis = Node(1);
        HistoryNode earlier = Node(2, basis.Sha);
        HistoryNode unread = Node(3, earlier.Sha);
        HistoryNode tip = Node(4, unread.Sha);
        List<string> requests = [];
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        GitHubPullRequestProvider provider = PagedHost([basis, earlier, unread, tip], tip.Sha, requests, (route, _) => route switch
        {
            BranchRoute => Reply(new { name = "main", commit = new
            {
                sha = tip.Sha, commit = new { tree = new { sha = tip.Tree } },
                parents = tip.Parents.Select(sha => new { sha }),
            } }),
            _ when route == comparison =>
                new(ProcessOutcome.Exited, true, 1, ComparisonPage(3, basis.Sha, [earlier.ComparisonRow]) + "\n", string.Empty),
            _ => null,
        });

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal(new TargetHistoryCommit(tip.Sha, false, unread.Sha), Assert.Single(observed.Commits));
        Assert.Empty(observed.AdditionalCommits);
        Assert.Contains("reported 3 commits", observed.Reason, StringComparison.Ordinal);
        Assert.Equal(2, requests.Count(route => route == comparison));
    }

    [Fact]
    public void APartialListCannotAssignASideCommitPastAnUnreadEarlierLanding()
    {
        HistoryNode basis = Node(1);
        HistoryNode side = Node(2, basis.Sha);
        HistoryNode earlier = Node(3, basis.Sha, side.Sha);
        HistoryNode tip = Node(4, earlier.Sha, side.Sha);
        List<string> requests = [];
        GitHubPullRequestProvider provider = PagedHost([basis, side, earlier, tip], tip.Sha, requests, (route, _) =>
            route == CompareRoute(basis.Sha, tip.Sha)
                ? new(ProcessOutcome.Exited, true, 1, ComparisonPage(3, basis.Sha, [side.ComparisonRow, tip.ComparisonRow]), string.Empty)
                : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal(tip.Sha, Assert.Single(observed.Commits).Commit);
        Assert.Empty(observed.AdditionalCommits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetriesTheWholeComparisonWhenItsTotalChangesBetweenPages(bool changesAgain)
    {
        HistoryNode basis = Node(1);
        HistoryNode earlier = Node(2, basis.Sha);
        HistoryNode tip = Node(3, earlier.Sha);
        List<string> requests = [];
        int attempts = 0;
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        GitHubPullRequestProvider provider = PagedHost([basis, earlier, tip], tip.Sha, requests, (route, _) =>
        {
            if (route != comparison || ++attempts > 1 && !changesAgain) return null;
            string pages = ComparisonPage(2, basis.Sha, [earlier.ComparisonRow]) + "\n"
                + ComparisonPage(3, basis.Sha, [tip.ComparisonRow]);
            return new(ProcessOutcome.Exited, true, 0, pages, string.Empty);
        });

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, attempts);
        Assert.Equal(2, requests.Count(route => route == comparison));
        Assert.Equal(!changesAgain, observed.Complete);
        if (!changesAgain)
            Assert.Equal([earlier.Sha, tip.Sha], observed.Commits.Select(commit => commit.Commit));
    }

    [Fact]
    public void RepeatedPartialReadsReuseTheAskWhenOnlyTheHostsCountChanges()
    {
        HistoryNode basis = Node(1);
        HistoryNode missing = Node(2, basis.Sha);
        HistoryNode tip = Node(3, missing.Sha);
        List<string> requests = [];
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        int total = 2;
        GitHubPullRequestProvider host = PagedHost([basis, missing, tip], tip.Sha, requests, (route, _) =>
            route == comparison
                ? new(ProcessOutcome.Exited, true, 1, ComparisonPage(total, basis.Sha, [tip.ComparisonRow]) + "\n", string.Empty)
                : null);
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, through) => host.ObserveTargetHistory(Repository, "main", baseline, through),
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId) { From = basis.Sha };

        ChangeResponse initial = fixture.Service.ChangesAudit(request);
        ChangeResponse same = fixture.Service.ChangesAudit(request);
        total = 3;
        ChangeResponse counted = fixture.Service.ChangesAudit(request);

        Assert.Equal("uncertain", initial.Status);
        Assert.Equal(initial.Observation, same.Observation);
        Assert.Equal(initial.Ask, same.Ask);
        Assert.Equal(same.Observation, counted.Observation);
        Assert.Equal(same.Ask, counted.Ask);
        Assert.Contains("reported 2 commits", Question(fixture, counted), StringComparison.Ordinal);
        Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(6, requests.Count(route => route == comparison));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void StopDuringTheWaitPreventsTheSecondRequest()
    {
        HistoryNode basis = Node(1);
        HistoryNode tip = Node(2, basis.Sha);
        List<string> requests = [];
        using var stop = new CancellationTokenSource();
        GitHubPullRequestProvider provider = PagedHost([basis, tip], tip.Sha, requests, (route, _) =>
        {
            if (route != BranchRoute) return null;
            stop.CancelAfter(TimeSpan.FromMilliseconds(100));
            return Unavailable;
        }, retryDelay: TimeSpan.FromSeconds(20));

        Stopwatch elapsed = Stopwatch.StartNew();
        TargetHistoryObservation observation = provider.ObserveTargetHistory(Repository, "main", basis.Sha, cancellationToken: stop.Token);

        Assert.True(stop.IsCancellationRequested);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal([BranchRoute], requests);
        Assert.False(observation.Complete);
        Assert.Contains("canceled", observation.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARewriteOrPushFromAnOldCopyReadsOnlyTheNewRange(bool oldCopy)
    {
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 300; i++) nodes.Add(Node(i, nodes[^1].Sha));
        HistoryNode fork = nodes[^1];
        HistoryNode baseline = Node(301, fork.Sha);
        HistoryNode fresh = Node(302, fork.Sha);
        HistoryNode tip = oldCopy ? Node(303, fresh.Sha, baseline.Sha) : fresh;
        nodes.AddRange(oldCopy ? [baseline, fresh, tip] : [baseline, fresh]);
        List<string> requests = [];
        GitHubPullRequestProvider provider = PagedHost(nodes, tip.Sha, requests, mergeBase: oldCopy ? baseline.Sha : fork.Sha);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.Contains("absent from", observed.Reason, StringComparison.Ordinal);
        Assert.Equal(oldCopy ? [fresh.Sha, tip.Sha] : new[] { fresh.Sha }, observed.Commits.Select(commit => commit.Commit));
        Assert.Empty(observed.AdditionalCommits);
        Assert.Equal([BranchRoute, CompareRoute(baseline.Sha, tip.Sha), CommitRoute(fork.Sha)],
            requests.Where(route => route != "graphql" && !route.Contains("/git/trees/", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACrissCrossMergeBaseNeedNotBeTheTargetsFirstParentBoundary(bool selectsFirstParent)
    {
        HistoryNode root = Node(1);
        HistoryNode left = Node(2, root.Sha);
        HistoryNode right = Node(3, root.Sha);
        HistoryNode basis = Node(4, left.Sha, right.Sha);
        HistoryNode tip = Node(5, right.Sha, left.Sha);
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost([root, left, right, basis, tip], tip.Sha, requests,
            mergeBase: selectsFirstParent ? right.Sha : left.Sha);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.Equal(new TargetHistoryCommit(tip.Sha, false, right.Sha), Assert.Single(observed.Commits));
        Assert.Empty(observed.AdditionalCommits);
        Assert.Equal([CommitRoute(right.Sha)], requests.Where(route => route.Contains("/git/commits/", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("baseline")]
    [InlineData("unreachable")]
    [InlineData("invalid ID")]
    public void RefusesInvalidComparisonEvidenceWithoutRetrying(string fault)
    {
        HistoryNode basis = Node(1);
        HistoryNode stray = Node(2, basis.Sha);
        HistoryNode tip = Node(3, basis.Sha);
        object?[] invalid = fault switch
        {
            "duplicate" => stray.ComparisonRow,
            "baseline" => basis.ComparisonRow,
            "unreachable" => stray.ComparisonRow,
            _ => ["invalid", OldRoot, new[] { basis.Sha }],
        };
        List<string> requests = [];
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        object?[][] rows = fault == "duplicate" ? [tip.ComparisonRow, invalid, invalid] : [tip.ComparisonRow, invalid];
        GitHubPullRequestProvider host = PagedHost([basis, stray, tip], tip.Sha, requests, (route, _) =>
            route == comparison
                ? new(ProcessOutcome.Exited, true, 0, ComparisonPage(2, basis.Sha, rows), string.Empty)
                : null);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal(tip.Sha, Assert.Single(observed.Commits).Commit);
        Assert.Empty(observed.AdditionalCommits);
        Assert.Single(requests, route => route == comparison);
    }

    [Fact]
    public void AContradictoryMergeBaseCannotMoveSideCreditToALaterLanding()
    {
        HistoryNode basis = Node(1);
        HistoryNode side = Node(2, basis.Sha);
        HistoryNode earlier = Node(3, basis.Sha, side.Sha);
        HistoryNode tip = Node(4, earlier.Sha, side.Sha);
        List<string> requests = [];
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        GitHubPullRequestProvider host = PagedHost([basis, side, earlier, tip], tip.Sha, requests, (route, _) =>
            route == comparison
                ? new(ProcessOutcome.Exited, true, 0,
                    ComparisonPage(3, earlier.Sha, [side.ComparisonRow, earlier.ComparisonRow, tip.ComparisonRow]), string.Empty)
                : null);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.DoesNotContain(observed.AdditionalCommits, addition => addition.Landing == tip.Sha);
        Assert.Single(requests, route => route == comparison);
    }

    [Fact]
    public void AComparisonThatReachesItsOwnTimeLimitKeepsReceivedPagesAndIsNotAskedAgain()
    {
        HistoryNode basis = Node(1);
        HistoryNode missing = Node(2, basis.Sha);
        HistoryNode tip = Node(3, missing.Sha);
        List<string> requests = [];
        string comparison = CompareRoute(basis.Sha, tip.Sha);
        GitHubPullRequestProvider host = PagedHost([basis, missing, tip], tip.Sha, requests, (route, _) =>
            route == comparison
                ? new(ProcessOutcome.TimedOut, true, null, ComparisonPage(2, basis.Sha, [tip.ComparisonRow]) + "\n", string.Empty)
                : null);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        // The two minutes are the limit of one call and not of the audit, so the branch's own list is asked instead.
        Assert.Equal([BranchRoute, comparison, ListRoute(tip.Sha, 1), ListRoute(tip.Sha, 1)], requests.Take(4));
        Assert.Single(requests, route => route == comparison);
        Assert.False(observed.Complete);
        Assert.Equal(tip.Sha, Assert.Single(observed.Commits).Commit);
        Assert.Contains("reported 2 commits", observed.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EstateSizeRangeUsesTwentySixPagesAndBatchesEachWorkflowTreeLevel(bool comparisonAnswered)
    {
        const int landings = 1116;
        const int sideCommits = 1404;
        HistoryNode basis = Node(1) with { Tree = Id(6000) };
        var nodes = new List<HistoryNode> { basis };
        HistoryNode tip = basis;
        int id = 2;
        for (int i = 0; i < landings; i++)
        {
            HistoryNode side = Node(id++, tip.Sha);
            nodes.Add(side);
            if (i < sideCommits - landings)
            {
                side = Node(id++, side.Sha);
                nodes.Add(side);
            }
            tip = Node(id++, tip.Sha, side.Sha) with { Tree = Id(6000 + i + 1) };
            nodes.Add(tip);
        }

        List<string> requests = [];
        int comparisonPages = 0;
        GitHubPullRequestProvider provider = PagedHost(nodes, tip.Sha, requests, (route, info) =>
        {
            if (route == "graphql") return SharedWorkflowTreeBatch(info);
            if (route == CompareRoute(basis.Sha, tip.Sha))
            {
                if (!comparisonAnswered) return Unavailable;
                ProcessResult result = CompareNodes(nodes, basis.Sha, tip.Sha, basis.Sha, LegacyComparison(info));
                comparisonPages += result.StandardOutput.Count(character => character == '\n') + 1;
                return result;
            }
            if (route.StartsWith(Route + "/git/trees/", StringComparison.Ordinal)
                && route != TreeRoute(OldGitHub) && route != TreeRoute(OldWorkflows))
                return Tree(route[^40..], ".github", "tree", OldGitHub);
            return null;
        }, commitList: true);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete, observed.Reason);
        Assert.Equal(landings, observed.Commits.Count);
        Assert.Equal(sideCommits, observed.AdditionalCommits.Count);
        Assert.Equal(comparisonAnswered ? 26 : 0, comparisonPages);
        Assert.Equal(comparisonAnswered ? 1 : 2, requests.Count(route => route == CompareRoute(basis.Sha, tip.Sha)));
        // The start is on the branch's last page. Until then every four pages are followed by one of the start's own list, which ends at its first.
        Assert.Equal(comparisonAnswered ? 0 : 27, requests.Count(route => route.StartsWith(CommitList, StringComparison.Ordinal)));
        // One branch, the comparison's pages or its two failures and the list's pages, 14 queries and one boundary commit.
        Assert.Equal(comparisonAnswered ? 42 : 45, requests.Count + Math.Max(0, comparisonPages - 1));
        Assert.Equal(14, requests.Count(route => route == "graphql"));
        Assert.Equal([CommitRoute(basis.Sha)], requests.Where(route => route.Contains("/git/commits/", StringComparison.Ordinal)));
        Assert.DoesNotContain(requests, route => route.Contains("/git/trees/", StringComparison.Ordinal));
    }

    [Fact]
    public void MoreThanOnePageKeepsTheFirstLandingThatBroughtACommitThroughAMergeBack()
    {
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 104; i++) nodes.Add(Node(i, nodes[^1].Sha));
        HistoryNode earlier = nodes[^1];
        HistoryNode side = Node(105, nodes[0].Sha);
        HistoryNode mergeBack = Node(106, side.Sha, earlier.Sha);
        HistoryNode landing = Node(107, earlier.Sha, mergeBack.Sha);
        HistoryNode extraSide = Node(108, nodes[80].Sha);
        HistoryNode tip = Node(109, landing.Sha, mergeBack.Sha, extraSide.Sha);
        nodes.AddRange([side, mergeBack, landing, extraSide, tip]);
        AssertMatchesPrevious(nodes, nodes[0].Sha, tip.Sha);
        List<string> requests = [];
        GitHubPullRequestProvider provider = PagedHost(nodes, tip.Sha, requests);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", nodes[0].Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(landing.Sha, observed.AdditionalCommits.Single(commit => commit.Commit == side.Sha).Landing);
        Assert.Equal(landing.Sha, observed.AdditionalCommits.Single(commit => commit.Commit == mergeBack.Sha).Landing);
        Assert.Equal(tip.Sha, observed.AdditionalCommits.Single(commit => commit.Commit == extraSide.Sha).Landing);
        Assert.Single(requests, route => route == CompareRoute(nodes[0].Sha, tip.Sha));
        Assert.DoesNotContain(requests, route => route == CommitRoute(side.Sha) || route == CommitRoute(mergeBack.Sha));
    }

    [Fact]
    public void PagedHistoryAgreesWithThePreviousReadingAcrossTwoHundredFortySeededGraphs()
    {
        var random = new Random(269097);
        for (int trial = 0; trial < 240; trial++)
        {
            var nodes = new List<HistoryNode> { Node(1) };
            var firstParents = new List<HistoryNode> { nodes[0] };
            int size = random.Next(10, 160);
            for (int i = 2; i <= size; i++)
            {
                bool lands = random.Next(3) != 0 || i == size;
                var parents = new List<string> { lands ? firstParents[^1].Sha : nodes[random.Next(nodes.Count)].Sha };
                for (int side = 0, count = random.Next(4); side < count; side++)
                    parents.Add(nodes[random.Next(nodes.Count)].Sha);
                var node = new HistoryNode(Id(i), random.Next(3) == 0 ? NewRoot : OldRoot, [.. parents]);
                nodes.Add(node);
                if (lands) firstParents.Add(node);
            }
            int start = random.Next(firstParents.Count);
            int end = random.Next(start, firstParents.Count);
            AssertMatchesPrevious(nodes, firstParents[start].Sha, firstParents[^1].Sha, firstParents[end].Sha);
        }
    }

    private static void AssertMatchesPrevious(List<HistoryNode> nodes, string baseline, string tip, string? through = null)
    {
        var bySha = nodes.ToDictionary(node => node.Sha, StringComparer.Ordinal);
        string head = through ?? tip;
        List<string> line = [];
        for (string sha = head; sha != baseline; sha = bySha[sha].Parents[0]) line.Add(sha);
        line.Reverse();

        // The previous reader measured the reachable difference at the selected landing, then assigned
        // each side commit to the first first-parent landing whose ancestry contained it.
        HashSet<string> alreadyReachable = Ancestors(bySha, baseline);
        var previousLandings = new List<TargetHistoryCommit>();
        var previousAdditions = new List<TargetHistoryAddition>();
        foreach (string sha in line)
        {
            HistoryNode node = bySha[sha];
            string first = node.Parents[0];
            previousLandings.Add(new(sha, node.Tree != bySha[first].Tree, first));
            foreach (string addition in Ancestors(bySha, sha))
                if (alreadyReachable.Add(addition) && addition != sha)
                    previousAdditions.Add(new(addition, sha, bySha[addition].Parents));
        }

        TargetHistoryObservation expected = new(head, previousLandings)
        {
            AdditionalCommits = [.. previousAdditions.OrderBy(commit => commit.Commit, StringComparer.Ordinal)],
            CommitHistoryRead = true,
        };
        TargetHistoryObservation observed = PagedHost(nodes, tip, []).ObserveTargetHistory(Repository, "main", baseline, through,
            TestContext.Current.CancellationToken);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(observed));
    }

    private static GitHubPullRequestProvider PagedHost(IReadOnlyList<HistoryNode> nodes, string tip, List<string> requests,
        Func<string, ProcessStartInfo, ProcessResult?>? response = null, string? mergeBase = null, TimeSpan retryDelay = default,
        bool commitList = false)
    {
        var commits = nodes.ToDictionary(node => node.Sha, StringComparer.Ordinal);
        return new(info =>
        {
            string route = info.ArgumentList[1];
            requests.Add(route);
            if (response?.Invoke(route, info) is { } replacement) return replacement;
            if (route == BranchRoute) return Reply(new { name = "main", commit = new { sha = tip } });
            if (route == "graphql") return Reply(new { data = new { repository = (object?)null } });
            // A host that answers neither the comparison nor the list, unless the test asks for the list.
            if (route.StartsWith(CommitList, StringComparison.Ordinal)) return commitList ? ListNodes(nodes, route) : Unavailable;
            if (route.StartsWith(Route + "/compare/", StringComparison.Ordinal))
            {
                string[] bounds = route[(Route.Length + "/compare/".Length)..].Split("...", StringSplitOptions.None);
                string head = bounds[1][..40];
                return CompareNodes(nodes, bounds[0], head, mergeBase ?? bounds[0], LegacyComparison(info));
            }
            if (route.StartsWith(Route + "/git/commits/", StringComparison.Ordinal) && commits.TryGetValue(route[^40..], out HistoryNode? node))
                return GitCommit(node.Sha, node.Tree, node.Parents);
            return HistoryReply(route);
        }, retryDelay);
    }

    private static bool LegacyComparison(ProcessStartInfo info) =>
        info.ArgumentList.Contains("[.total_commits, (.commits[].sha)] | @tsv");

    private static ProcessResult CompareNodes(IReadOnlyList<HistoryNode> nodes, string baseline, string head, string mergeBase, bool legacy)
    {
        var commits = nodes.ToDictionary(node => node.Sha, StringComparer.Ordinal);
        HashSet<string> newRange = Ancestors(commits, head);
        newRange.ExceptWith(Ancestors(commits, baseline));
        HistoryNode[][] pages = nodes.Where(node => newRange.Contains(node.Sha)).Chunk(100).ToArray();
        if (pages.Length == 0) pages = [[]];
        return new(ProcessOutcome.Exited, true, 0, string.Join('\n', pages.Select(page => legacy
            ? string.Join('\t', new[] { newRange.Count.ToString(CultureInfo.InvariantCulture) }.Concat(page.Select(node => node.Sha)))
            : ComparisonPage(newRange.Count, mergeBase, page.Select(node => node.ComparisonRow)))), string.Empty);
    }

    private static HashSet<string> Ancestors(Dictionary<string, HistoryNode> commits, string head)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(head);
        while (pending.TryPop(out string? current))
            if (reached.Add(current))
                foreach (string parent in commits[current].Parents) pending.Push(parent);
        return reached;
    }

    private static string ComparisonPage(int total, string mergeBase, IEnumerable<object?[]> commits) =>
        JsonSerializer.Serialize<object[]>([total, mergeBase, commits]);

    private static HistoryNode Node(int id, params string[] parents) => new(Id(id), OldRoot, parents);

    private static string Id(int id) => id.ToString("x40", CultureInfo.InvariantCulture);

    private static ProcessResult SharedWorkflowTreeBatch(ProcessStartInfo info)
    {
        string query = Assert.Single(info.ArgumentList, argument => argument.StartsWith("query=", StringComparison.Ordinal));
        var repository = new Dictionary<string, object>();
        foreach (Match alias in Regex.Matches(query, "([a-zA-Z]+[0-9]+):object\\(expression:\"([0-9a-f]+)\""))
        {
            string oid = alias.Groups[2].Value;
            (string Name, string Oid, int Mode, string Type) entry = oid == OldGitHub
                ? ("workflows", OldWorkflows, 16384, "tree")
                : oid == OldWorkflows
                    ? ("vericairn-checked-push.yml", OldWorkflow, 33188, "blob")
                    : (".github", OldGitHub, 16384, "tree");
            repository.Add(alias.Groups[1].Value, new
            {
                __typename = "Tree", oid, entries = new[] { new { name = entry.Name, oid = entry.Oid, mode = entry.Mode, type = entry.Type } },
            });
        }
        Assert.NotEmpty(repository);
        return Reply(new { data = new { repository } });
    }
}
