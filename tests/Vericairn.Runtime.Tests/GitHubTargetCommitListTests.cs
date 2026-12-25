// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

/// <summary>What the audit reads when the host does not answer the comparison, and which of its texts decide whether a gap is new.</summary>
public sealed partial class GitHubTargetHistoryTests
{
    private static readonly ProcessResult NoCommonAncestor = new(ProcessOutcome.Exited, true, 1,
        """{"message":"No common ancestor between the two commits.","status":"404"}""", "gh: No common ancestor between the two commits. (HTTP 404)");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHistoryWithoutACommonCommitNamesEveryLandingAndSaysThatTheBranchMayHaveBeenRewritten(bool listUnavailable)
    {
        HistoryNode baseline = Node(1);
        HistoryNode root = new(Id(10), NewRoot, []);
        HistoryNode middle = Node(11, root.Sha);
        HistoryNode tip = new(Id(12), NewRoot, [middle.Sha]);
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost([baseline, root, middle, tip], tip.Sha, requests,
            (route, _) => route == CompareRoute(baseline.Sha, tip.Sha) ? NoCommonAncestor
                : route == BranchRoute ? Reply(new { name = "main", commit = new
                {
                    sha = tip.Sha, commit = new { tree = new { sha = tip.Tree } }, parents = tip.Parents.Select(sha => new { sha }),
                } })
                : listUnavailable && route.StartsWith(CommitList, StringComparison.Ordinal) ? Unavailable : null, commitList: true);
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (start, through) => host.ObserveTargetHistory(Repository, "main", start, through),
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);

        ChangeResponse audit = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = baseline.Sha });

        Assert.False(audit.Ok);
        string question = Question(fixture, audit);
        Assert.Contains("may have been rewritten", question, StringComparison.Ordinal);
        Assert.Contains("absent from the target's first-parent history", question, StringComparison.Ordinal);
        // The branch's own answer already gives the tip, and nothing of the branch was there at the start.
        string[] named = listUnavailable ? [tip.Sha] : [root.Sha, middle.Sha, tip.Sha];
        Assert.Equal(listUnavailable, question.Contains("newly reachable range could not be read completely", StringComparison.Ordinal));
        Assert.Equal(named.Length, question.Split("has no recorded checked merge.").Length - 1);
        Assert.All(named, sha => Assert.Contains($"Target commit `{sha}` has no recorded checked merge.", question, StringComparison.Ordinal));
        Assert.All(named, sha => Assert.Contains($"Target commit `{sha}` changed the checked-push queue workflow.", question, StringComparison.Ordinal));
        // The answer is final, so it is not asked again. One request lists the whole branch. The tip alone needs its parent's workflow.
        Assert.Equal([BranchRoute, CompareRoute(baseline.Sha, tip.Sha), ListRoute(tip.Sha, 1),
            .. listUnavailable ? [ListRoute(tip.Sha, 1), CommitRoute(middle.Sha)] : Array.Empty<string>()],
            requests.Where(route => route != "graphql" && !route.Contains("/git/trees/", StringComparison.Ordinal)));
        Assert.Equal(audit.Ask, fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = baseline.Sha }).Ask);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("server error", 5, 1)]
    [InlineData("first page only", 5, 1)]
    [InlineData("time limit", 5, 1)]
    [InlineData("cut short", 5, 1)]
    [InlineData("output limit", 5, 1)]
    [InlineData("repeated row", 5, 1)]
    [InlineData("unreadable row", 5, 1)]
    [InlineData("unreadable total", 5, 1)]
    [InlineData("nothing", 5, 1)]
    [InlineData("server error", 99, 1)]
    [InlineData("server error", 100, 1)]
    [InlineData("server error", 250, 3)]
    public void TheBranchsOwnListTakesThePlaceOfAComparisonThatIsNotAnswered(string failure, int landings, int pages)
    {
        var nodes = new List<HistoryNode> { Node(1), Node(2, Id(1)) };
        HistoryNode baseline = nodes[^1];
        for (int i = 0; i < landings; i++) nodes.Add(Node(i + 3, nodes[^1].Sha));
        string tip = nodes[^1].Sha;
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost(nodes, tip, requests, (route, _) => route != CompareRoute(baseline.Sha, tip) ? null : failure switch
        {
            "server error" => new(ProcessOutcome.Exited, true, 1, """{"message":"Server Error"}""", "gh: Server Error (HTTP 500)"),
            "first page only" => new(ProcessOutcome.Exited, true, 1, ComparisonPage(landings, baseline.Sha, [nodes[2].ComparisonRow]) + "\n", "gh: HTTP 502"),
            "cut short" => new(ProcessOutcome.Exited, true, 0, ComparisonPage(landings, baseline.Sha, [nodes[2].ComparisonRow]), string.Empty),
            "output limit" => new(ProcessOutcome.OutputLimitExceeded, true, null, ComparisonPage(landings, baseline.Sha, [nodes[2].ComparisonRow]), string.Empty),
            "repeated row" => new(ProcessOutcome.Exited, true, 0, ComparisonPage(landings, baseline.Sha,
                [.. nodes.Skip(2).Select(node => node.ComparisonRow), nodes[4].ComparisonRow]), string.Empty),
            "unreadable row" => new(ProcessOutcome.Exited, true, 0, ComparisonPage(landings, baseline.Sha,
                [.. nodes.Skip(2).SkipLast(2).Select(node => node.ComparisonRow), [], nodes[^1].ComparisonRow]), string.Empty),
            "unreadable total" => new(ProcessOutcome.Exited, true, 0,
                ComparisonPage(landings, baseline.Sha, nodes.Skip(2).Select(node => node.ComparisonRow)).Replace("[5,", "[null,", StringComparison.Ordinal), string.Empty),
            "nothing" => new(ProcessOutcome.Exited, true, 0, string.Empty, string.Empty),
            _ => new(ProcessOutcome.TimedOut, true, null, string.Empty, string.Empty),
        }, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete, observed.Reason);
        Assert.True(observed.CommitHistoryRead);
        Assert.Equal(nodes.Skip(2).Select(node => node.Sha), observed.Commits.Select(commit => commit.Commit));
        Assert.Empty(observed.AdditionalCommits);
        Assert.Equal([BranchRoute, .. Enumerable.Repeat(CompareRoute(baseline.Sha, tip), failure is "server error" or "first page only" or "cut short" ? 2 : 1),
            .. Enumerable.Range(1, pages).Select(page => ListRoute(tip, page)), CommitRoute(baseline.Sha)],
            requests.Where(route => route != "graphql" && !route.Contains("/git/trees/", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheListAgreesWithTheComparisonAndNeverNamesACommitThatTheStartHeld()
    {
        var random = new Random(1289);
        int finished = 0;
        for (int trial = 0; trial < 400; trial++)
        {
            (List<HistoryNode> nodes, List<HistoryNode> line) = RandomHistory(random, random.Next(10, 260));
            string baseline = line[random.Next(line.Count)].Sha;
            string tip = line[^1].Sha;
            string through = line[random.Next(line.FindIndex(node => node.Sha == baseline), line.Count)].Sha;
            if (tip == baseline) continue;
            // Some lists stop at a page, and some comparisons are for a start beside the branch.
            int last = random.Next(3) == 0 ? random.Next(1, 4) : int.MaxValue;
            string start = random.Next(4) == 0 ? nodes[random.Next(nodes.Count)].Sha : baseline;
            if (start == tip) start = baseline;
            var bySha = nodes.ToDictionary(node => node.Sha, StringComparer.Ordinal);
            HashSet<string> held = Ancestors(bySha, start);
            string? end = start == baseline ? through : null;

            TargetHistoryObservation compared = PagedHost(nodes, tip, [], mergeBase: MergeBase(bySha, start, tip)).ObserveTargetHistory(
                Repository, "main", start, end, TestContext.Current.CancellationToken);
            TargetHistoryObservation listed = PagedHost(nodes, tip, [], (route, _) =>
                route.StartsWith(Route + "/compare/", StringComparison.Ordinal)
                || route.StartsWith(CommitList, StringComparison.Ordinal) && int.Parse(route[(route.LastIndexOf('=') + 1)..], CultureInfo.InvariantCulture) > last
                    ? Unavailable : null, commitList: true)
                .ObserveTargetHistory(Repository, "main", start, end, TestContext.Current.CancellationToken);

            if (listed.CommitHistoryRead == true)
            {
                finished++;
                Assert.Equal(JsonSerializer.Serialize(compared), JsonSerializer.Serialize(listed));
                continue;
            }
            Assert.False(listed.Complete);
            // An unfinished list places a commit beside the line only where the whole reading places it, and never one that the start held.
            var additions = compared.AdditionalCommits.ToDictionary(row => row.Commit, row => row.Landing, StringComparer.Ordinal);
            Assert.All(listed.AdditionalCommits, row => Assert.Equal(additions[row.Commit], row.Landing));
            var firstParents = line.Select(node => node.Sha).ToHashSet(StringComparer.Ordinal);
            Assert.All(listed.Commits, row => Assert.Contains(row.Commit, firstParents));
            Assert.DoesNotContain(listed.AdditionalCommits, row => held.Contains(row.Commit));
        }
        Assert.InRange(finished, 200, 400);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void AFailedPageOfTheListIsAskedOnceMoreAndKeepsWhatCame(int failures, bool complete)
    {
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 151; i++) nodes.Add(Node(i, nodes[^1].Sha));
        string tip = nodes[^1].Sha;
        List<string> requests = [];
        int attempts = 0;
        GitHubPullRequestProvider host = PagedHost(nodes, tip, requests, (route, _) => route == CompareRoute(Id(1), tip) ? Unavailable
            : route == ListRoute(tip, 2) && ++attempts <= failures ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", Id(1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(complete, observed.Complete);
        Assert.Equal(nodes.Skip(complete ? 1 : 51).Select(node => node.Sha), observed.Commits.Select(commit => commit.Commit));
        Assert.Equal([ListRoute(tip, 1), ListRoute(tip, 2), ListRoute(tip, 2)], requests.Where(route => route.StartsWith(CommitList, StringComparison.Ordinal)));
        if (!complete) Assert.Contains("could not be read completely. The host's commit count is not known.", observed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AStopBetweenTwoPagesOfTheListKeepsTheFirstAndAsksNothingMore()
    {
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 151; i++) nodes.Add(Node(i, nodes[^1].Sha));
        string tip = nodes[^1].Sha;
        using var stop = new CancellationTokenSource();
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost(nodes, tip, requests, (route, _) =>
        {
            if (route == CompareRoute(Id(1), tip)) return Unavailable;
            if (route != ListRoute(tip, 2)) return null;
            stop.Cancel();
            return new(ProcessOutcome.Canceled, true, null, string.Empty, string.Empty);
        }, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", Id(1), cancellationToken: stop.Token);

        Assert.False(observed.Complete);
        Assert.Equal(nodes.Skip(51).Select(node => node.Sha), observed.Commits.Select(commit => commit.Commit));
        Assert.Contains("canceled", observed.Reason, StringComparison.Ordinal);
        Assert.Equal(ListRoute(tip, 2), requests[^1]);
    }

    [Fact]
    public void ABranchThatForkedBeforeTheStartIsPlacedWhenTheListShowsItsFork()
    {
        // The fork is older than the start, and the start's page does not hold it.
        var nodes = new List<HistoryNode> { Node(1) };
        HistoryNode side = Node(1000, Id(1));
        nodes.Add(side);
        for (int i = 2; i <= 120; i++) nodes.Add(Node(i, i == 2 ? Id(1) : nodes[^1].Sha));
        HistoryNode baseline = nodes[^30];
        HistoryNode tip = Node(1001, nodes[^1].Sha, side.Sha);
        nodes.Add(tip);
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost(nodes, tip.Sha, requests,
            (route, _) => route == CompareRoute(baseline.Sha, tip.Sha) ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete, observed.Reason);
        Assert.Equal(30, observed.Commits.Count);
        Assert.Equal((side.Sha, tip.Sha), (Assert.Single(observed.AdditionalCommits).Commit, observed.AdditionalCommits[0].Landing));
        Assert.Equal([ListRoute(tip.Sha, 1), ListRoute(tip.Sha, 2)], requests.Where(route => route.StartsWith(CommitList, StringComparison.Ordinal)));
    }

    [Fact]
    public void ARewriteThatTheComparisonCannotAnswerNamesOnlyWhatTheStartDidNotHold()
    {
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 40; i++) nodes.Add(Node(i, nodes[^1].Sha));
        HistoryNode fork = nodes[^1];
        HistoryNode baseline = Node(100, fork.Sha);
        HistoryNode first = Node(101, fork.Sha);
        HistoryNode tip = Node(102, first.Sha);
        nodes.AddRange([baseline, first, tip]);
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost(nodes, tip.Sha, requests,
            (route, _) => route == CompareRoute(baseline.Sha, tip.Sha) ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.True(observed.CommitHistoryRead);
        Assert.Equal([first.Sha, tip.Sha], observed.Commits.Select(commit => commit.Commit));
        Assert.Equal("The audit baseline is absent from the target's first-parent history.", observed.Reason);
        Assert.Equal([ListRoute(tip.Sha, 1), ListRoute(baseline.Sha, 1)], requests.Where(route => route.StartsWith(CommitList, StringComparison.Ordinal)));
    }

    [Fact]
    public void AStartThatIsListedLateDoesNotMakeItsOwnHistoryLookNew()
    {
        // Commit dates are not in order here: the list shows the start's parent on its first page and the start on its second.
        HistoryNode root = Node(1);
        HistoryNode held = Node(2, root.Sha);
        HistoryNode baseline = Node(3, held.Sha);
        HistoryNode[] others = [.. Enumerable.Range(100, 97).Select(id => Node(id))];
        HistoryNode tip = Node(400, [baseline.Sha, held.Sha, .. others.Select(node => node.Sha)]);
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost([baseline, .. others, root, held, tip], tip.Sha, requests,
            (route, _) => route == CompareRoute(baseline.Sha, tip.Sha) ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete, observed.Reason);
        Assert.Equal(others.Select(node => node.Sha), observed.AdditionalCommits.Select(row => row.Commit));
        Assert.Equal([ListRoute(tip.Sha, 1), ListRoute(tip.Sha, 2)], requests.Where(route => route.StartsWith(CommitList, StringComparison.Ordinal)));
    }

    [Fact]
    public void ACutListAfterARewriteNamesNoSideCommitThatTheStartMayHold()
    {
        HistoryNode root = Node(1);
        HistoryNode held = Node(2, root.Sha);
        HistoryNode baseline = Node(3, held.Sha);
        HistoryNode[] unrelated = [Node(100), .. Enumerable.Range(101, 120).Select(id => Node(id, Id(id - 1)))];
        HistoryNode tip = Node(400, root.Sha, held.Sha, unrelated[^1].Sha);
        GitHubPullRequestProvider host = PagedHost([.. unrelated, root, held, baseline, tip], tip.Sha, [], (route, _) =>
            route == CompareRoute(baseline.Sha, tip.Sha) || route == ListRoute(tip.Sha, 2) ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal([root.Sha, tip.Sha], observed.Commits.Select(commit => commit.Commit));
        Assert.Empty(observed.AdditionalCommits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AShortPageOfTheListIsNotTheEndOfTheHistory(bool goesOn)
    {
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 251; i++) nodes.Add(Node(i, nodes[^1].Sha));
        HistoryNode baseline = nodes[100];
        string tip = nodes[^1].Sha;
        List<string> requests = [];
        // The first page has 60 rows. The second goes on from there, or it begins at the 101st commit and leaves 40 out.
        GitHubPullRequestProvider host = PagedHost(nodes, tip, requests, (route, _) => route == CompareRoute(baseline.Sha, tip) ? Unavailable
            : !route.StartsWith(CommitList + tip, StringComparison.Ordinal) ? null
            : Page(int.Parse(route[(route.LastIndexOf('=') + 1)..], CultureInfo.InvariantCulture)), commitList: true);
        ProcessResult Page(int page) => Reply(nodes.AsEnumerable().Reverse().Skip(page == 1 ? 0 : (page - 1) * 100 - (goesOn ? 40 : 0)).Take(page == 1 ? 60 : 100)
            .Select(node => node.ComparisonRow));

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.BaselineMissing);
        Assert.Equal(goesOn, observed.Complete);
        Assert.Equal(nodes.TakeLast(goesOn ? 150 : 60).Select(node => node.Sha), observed.Commits.Select(commit => commit.Commit));
        if (!goesOn) Assert.Equal("The target's pinned newly reachable range could not be read completely. The host's commit count is not known.", observed.Reason);
        Assert.InRange(requests.Count(route => route.StartsWith(CommitList, StringComparison.Ordinal)), 2, 4);
    }

    [Fact]
    public void AListThatShowsTheStartHasTheLastWordAboutACommonCommit()
    {
        HistoryNode root = Node(1);
        HistoryNode baseline = Node(2, root.Sha);
        HistoryNode middle = Node(3, baseline.Sha);
        HistoryNode tip = Node(4, middle.Sha);
        GitHubPullRequestProvider host = PagedHost([root, baseline, middle, tip], tip.Sha, [],
            (route, _) => route == CompareRoute(baseline.Sha, tip.Sha) ? NoCommonAncestor : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", baseline.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete, observed.Reason);
        Assert.False(observed.BaselineMissing);
        Assert.Equal([middle.Sha, tip.Sha], observed.Commits.Select(commit => commit.Commit));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(150, 10)]
    [InlineData(1900, 100)]
    public void ARewriteOfALongBranchNamesOnlyWhatTheStartDidNotHold(int kept, int most)
    {
        // The start and the branch parted that many commits before the start. The branch is longer than the bound of the list.
        var nodes = new List<HistoryNode> { Node(1) };
        for (int i = 2; i <= 10400; i++) nodes.Add(Node(i, nodes[^1].Sha));
        HistoryNode fork = nodes[^1];
        var older = new List<HistoryNode>();
        for (int i = 0; i < kept; i++) older.Add(Node(20000 + i, i == 0 ? fork.Sha : older[^1].Sha));
        HistoryNode tip = Node(30000, fork.Sha);
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost([.. nodes, .. older, tip], tip.Sha, requests,
            (route, _) => route == CompareRoute(older[^1].Sha, tip.Sha) ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", older[^1].Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.BaselineMissing);
        Assert.True(observed.CommitHistoryRead);
        Assert.Equal(tip.Sha, Assert.Single(observed.Commits).Commit);
        Assert.Empty(observed.AdditionalCommits);
        Assert.InRange(requests.Count(route => route.StartsWith(CommitList, StringComparison.Ordinal)), 2, most);
    }

    [Fact]
    public void TheListEndsAtItsBoundAndStaysIncomplete()
    {
        var nodes = new List<HistoryNode>(10200) { Node(1) };
        for (int i = 2; i <= 10150; i++) nodes.Add(Node(i, nodes[^1].Sha));
        string tip = nodes[^1].Sha;
        List<string> requests = [];
        GitHubPullRequestProvider host = PagedHost(nodes, tip, requests,
            (route, _) => route == CompareRoute(Id(1), tip) ? Unavailable : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", Id(1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.False(observed.BaselineMissing);
        Assert.Equal(100, requests.Count(route => route.StartsWith(CommitList, StringComparison.Ordinal)));
        // One of the requests listed the start's own history, which is a single commit here.
        Assert.Equal(9900, observed.Commits.Count);
        Assert.Contains("could not be read completely", observed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void LaterPushesDoNotMakeTheUnchangedGapOfAMergeAskAgain()
    {
        HistoryNode basis = new(ChangesFlowTests.Head, OldRoot, []);
        HistoryNode missing = Node(2, basis.Sha);
        HistoryNode merged = new(ChangesFlowTests.Merged, OldRoot, [missing.Sha]);
        var nodes = new List<HistoryNode> { basis, missing, merged };
        List<string> totals = [];
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (start, through) =>
            {
                Assert.Equal(merged.Sha, through);
                TargetHistoryObservation observed = PagedHost(nodes, nodes[^1].Sha, [], (route, _) =>
                    route.StartsWith(Route + "/compare/", StringComparison.Ordinal)
                        ? new(ProcessOutcome.Exited, true, 1, ComparisonPage(nodes.Count - 1, basis.Sha, nodes.Skip(2).Select(node => node.ComparisonRow)), string.Empty)
                        : null).ObserveTargetHistory(Repository, "main", start, through);
                totals.Add(observed.Reason!);
                return observed;
            },
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);
        fixture.SeedPull();
        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.NotNull(merge.AuditAsk);

        for (int look = 0; look < 4; look++)
        {
            nodes.Add(Node(100 + look, nodes[^1].Sha));
            ChangeResponse observed = fixture.Service.ChangesObserve(new(merge.Operation!.Id, fixture.Estate.OperatorId));
            Assert.Equal((merge.Audit, merge.AuditAsk), (observed.Audit, observed.AuditAsk));
        }

        Assert.Single(fixture.Service.Session.Load().Current("ask"));
        // The host counted the audited range while the merge was the tip. Its later totals are for a longer range.
        Assert.Contains("reported 2 commits", totals[0], StringComparison.Ordinal);
        Assert.All(totals.Skip(1), reason => Assert.EndsWith("The host's commit count is not known.", reason, StringComparison.Ordinal));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACountThatComesAndGoesAsksOnce(bool onDemand)
    {
        HistoryNode basis = new(ChangesFlowTests.Head, OldRoot, []);
        HistoryNode missing = Node(2, basis.Sha);
        HistoryNode merged = new(ChangesFlowTests.Merged, OldRoot, [missing.Sha]);
        HistoryNode[] nodes = [basis, missing, merged];
        bool answered = false;
        GitHubPullRequestProvider host = PagedHost(nodes, merged.Sha, [], (route, _) => !route.StartsWith(Route + "/compare/", StringComparison.Ordinal) ? null
            : answered ? new(ProcessOutcome.Exited, true, 1, ComparisonPage(2, basis.Sha, [merged.ComparisonRow]) + "\n", string.Empty) : Unavailable);
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (start, through) => host.ObserveTargetHistory(Repository, "main", start, through),
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);
        fixture.SeedPull();
        // The first look names the most, so every later one has its ask.
        answered = true;
        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);

        for (int look = 0; look < 6; look++)
        {
            answered = look % 2 == 1;
            ChangeResponse observed = onDemand
                ? fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = basis.Sha })
                : fixture.Service.ChangesObserve(new(merge.Operation!.Id, fixture.Estate.OperatorId));
            Assert.Equal(merge.AuditAsk, onDemand ? observed.Ask : observed.AuditAsk);
            Assert.Equal(merge.Audit, onDemand ? observed.Observation : observed.Audit);
        }

        Assert.Contains("The host reported 2 commits for the comparison.", EstateModel.BodyString(Assert.Single(fixture.Service.Session.Load().Current("ask")), "question"),
            StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AListForAnotherBaseIsNotACompleteReading()
    {
        HistoryNode basis = Node(1);
        HistoryNode left = Node(2, basis.Sha);
        HistoryNode side = Node(3, basis.Sha);
        HistoryNode tip = Node(4, left.Sha, side.Sha);
        List<string> requests = [];
        // The host leaves out the side commit, names it as the merge base, and gives a total that fits.
        GitHubPullRequestProvider host = PagedHost([basis, left, side, tip], tip.Sha, requests, (route, _) =>
            route == CompareRoute(basis.Sha, tip.Sha)
                ? new(ProcessOutcome.Exited, true, 0, ComparisonPage(2, side.Sha, [left.ComparisonRow, tip.ComparisonRow]), string.Empty) : null, commitList: true);

        TargetHistoryObservation observed = host.ObserveTargetHistory(Repository, "main", basis.Sha,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.False(observed.CommitHistoryRead);
        Assert.Equal([left.Sha, tip.Sha], observed.Commits.Select(commit => commit.Commit));
        Assert.Empty(observed.AdditionalCommits);
        Assert.Contains("could not be read completely", observed.Reason, StringComparison.Ordinal);
        Assert.Single(requests, route => route == CompareRoute(basis.Sha, tip.Sha));
    }

    [Theory]
    [InlineData("no common commit")]
    [InlineData("rewrite")]
    [InlineData("rewrite without a comparison")]
    [InlineData("push from an old copy")]
    public void TheQuestionOfARewriteBeginsWithItHoweverManyCommitsAreNew(string kind)
    {
        foreach (int count in new[] { 5, 45, 60, 100, 300 })
        {
            var nodes = new List<HistoryNode> { Node(1), Node(2, Id(1)), Node(3, Id(2)) };
            HistoryNode baseline = nodes[^1];
            HistoryNode previous = nodes[kind == "push from an old copy" ? 0 : 1];
            for (int i = 0; i < count; i++)
                nodes.Add(kind == "no common commit" && i == 0 ? Node(100) : Node(100 + i, i == 0 ? previous.Sha : nodes[^1].Sha));
            string tip = nodes[^1].Sha;
            GitHubPullRequestProvider host = PagedHost(nodes, tip, [], (route, _) => route != CompareRoute(baseline.Sha, tip) ? null : kind switch
            {
                "no common commit" => NoCommonAncestor,
                "rewrite without a comparison" => Unavailable,
                _ => null,
            }, mergeBase: previous.Sha, commitList: true);
            var provider = new TargetAuditTests.AuditProvider
            {
                TargetHistory = (start, through) => host.ObserveTargetHistory(Repository, "main", start, through),
            };
            using var fixture = new ChangesFlowTests.Fixture(provider: provider);

            ChangeResponse audit = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = baseline.Sha });

            string question = Question(fixture, audit);
            Assert.InRange(question.IndexOf("The target may have been rewritten.", StringComparison.Ordinal), 0, question.IndexOf("Target commit `", StringComparison.Ordinal));
            int named = question.Split("has no recorded checked merge.").Length - 1;
            if (count == 5) Assert.Equal(count, named);
            else Assert.Contains($" The question leaves out {count - named} unmatched commits", question, StringComparison.Ordinal);
            Assert.Equal(0, fixture.Service.Validate().Errors);
        }
    }

    [Fact]
    public void ARewriteWhoseListEndsEarlyAtEachSecondLookAsksTwice()
    {
        var nodes = new List<HistoryNode> { Node(1), Node(2, Id(1)), Node(100) };
        HistoryNode baseline = nodes[1];
        for (int i = 1; i < 150; i++) nodes.Add(Node(100 + i, nodes[^1].Sha));
        string tip = nodes[^1].Sha;
        bool early = false;
        GitHubPullRequestProvider host = PagedHost(nodes, tip, [], (route, _) => route == CompareRoute(baseline.Sha, tip) ? NoCommonAncestor
            : early && route == ListRoute(tip, 2) ? Unavailable : null, commitList: true);
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (start, through) => host.ObserveTargetHistory(Repository, "main", start, through),
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);

        var asks = new List<(RecordWritten? Audit, RecordWritten? Ask)>();
        for (int look = 0; look < 6; look++)
        {
            early = look % 2 == 1;
            ChangeResponse audit = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = baseline.Sha });
            // The first ask says that the branch may have been rewritten. The second is about the part that was not read, and names no more.
            Assert.Equal(!early, Question(fixture, audit).Contains("may have been rewritten", StringComparison.Ordinal));
            Assert.Equal(early, Question(fixture, audit).Contains("could not be read completely", StringComparison.Ordinal));
            asks.Add((audit.Observation, audit.Ask));
        }

        Assert.Equal([asks[0], asks[1], asks[0], asks[1], asks[0], asks[1]], asks);
        Assert.Equal(2, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    private const string CommitList = Route + "/commits?sha=";

    private static string ListRoute(string from, int page) => string.Create(CultureInfo.InvariantCulture, $"{CommitList}{from}&per_page=100&page={page}");

    // The host lists a commit's whole history newest first, 100 commits for one request.
    private static ProcessResult ListNodes(IReadOnlyList<HistoryNode> nodes, string route)
    {
        string from = route[CommitList.Length..][..40];
        int page = int.Parse(route[(route.LastIndexOf('=') + 1)..], CultureInfo.InvariantCulture);
        HashSet<string> reachable = Ancestors(nodes.ToDictionary(node => node.Sha, StringComparer.Ordinal), from);
        return Reply(nodes.Reverse().Where(node => reachable.Contains(node.Sha)).Skip((page - 1) * 100).Take(100).Select(node => node.ComparisonRow));
    }

    // The best common ancestor that is newest in the list, as a host names one of several.
    private static string MergeBase(Dictionary<string, HistoryNode> commits, string first, string second)
    {
        HashSet<string> common = Ancestors(commits, first);
        common.IntersectWith(Ancestors(commits, second));
        var behind = common.SelectMany(sha => commits[sha].Parents).ToHashSet(StringComparer.Ordinal);
        return common.Where(sha => !behind.Contains(sha)).Max(StringComparer.Ordinal)!;
    }

    private static (List<HistoryNode> Nodes, List<HistoryNode> Line) RandomHistory(Random random, int size)
    {
        var nodes = new List<HistoryNode> { Node(1) };
        var line = new List<HistoryNode> { nodes[0] };
        for (int i = 2; i <= size; i++)
        {
            bool lands = random.Next(3) != 0 || i == size;
            var parents = new List<string> { lands ? line[^1].Sha : nodes[random.Next(nodes.Count)].Sha };
            for (int side = 0, count = random.Next(4); side < count; side++) parents.Add(nodes[random.Next(nodes.Count)].Sha);
            var node = new HistoryNode(Id(i), random.Next(3) == 0 ? NewRoot : OldRoot, [.. parents]);
            nodes.Add(node);
            if (lands) line.Add(node);
        }
        return (nodes, line);
    }

    private static string Question(ChangesFlowTests.Fixture fixture, ChangeResponse audit) =>
        EstateModel.BodyString(fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(audit.Ask).Id], "question")!;
}
