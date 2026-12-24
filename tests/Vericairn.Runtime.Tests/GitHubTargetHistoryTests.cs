// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitHubTargetHistoryTests
{
    private const string Repository = "Example/widget";
    private const string Route = "repos/" + Repository;
    private const string BranchRoute = Route + "/branches/main";
    private static readonly string[] HostArguments = ["--hostname", "github.com"];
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
    public void ReadsTheSideCommitAndKeepsThePinnedFirstParentLinkAndWorkflowChange()
    {
        List<string> requests = [];
        GitHubPullRequestProvider provider = FourCommitHistoryHost(Baseline, Older, Side, Head, requests, workflowChanged: true);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Older,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(observed.Complete);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Head, true, Older), Assert.Single(observed.Commits));
        AssertSideCommit(observed);
        Assert.Contains(CompareRoute(Older, Head), requests);
        Assert.DoesNotContain(CommitRoute(Side), requests);
        Assert.Single(requests, route => route == TreeRoute(OldRoot));
    }

    [Theory]
    [InlineData("side", 2)]
    [InlineData("outer", 2)]
    [InlineData("side", 3)]
    public void AnAuditKeepsLandingsWithRepeatedParentsAndNamesEveryUncheckedCommit(string repeatedOn, int count)
    {
        string merge = ChangesFlowTests.Merged;
        bool repeatsOnOuter = repeatedOn == "outer";
        List<string> requests = [];
        GitHubPullRequestProvider host = AuditHistoryHost(requests, route => route switch
        {
            _ when route == CommitRoute(merge) && repeatsOnOuter => GitCommit(merge, OldRoot,
                [.. Enumerable.Repeat(Baseline, count)]),
            _ when route == CommitRoute(Head) => GitCommit(Head, OldRoot, [.. Enumerable.Repeat(Baseline, count)]),
            _ when route == CompareRoute(Baseline, merge) && repeatsOnOuter => Compare(1, merge),
            _ => null,
        });
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, through) => host.ObserveTargetHistory(Repository, "main", baseline, through),
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Baseline });

        Assert.True(result.Ok, result.Message);
        RecordEnvelope receipt = AuditReceipt(fixture, result);
        JsonElement target = receipt.Body.GetProperty("target");
        Assert.Equal("true", target.GetProperty("complete").GetString());
        Assert.Equal(merge, target.GetProperty("observedHead").GetString());
        Assert.StartsWith($"{merge} {Baseline} unmatched ", target.GetProperty("history-0").GetString(), StringComparison.Ordinal);
        Assert.Equal(repeatsOnOuter ? "1" : "2", target.GetProperty("unmatched").GetString());
        string question = ExactQuestion(fixture, result, receipt);
        Assert.Contains(merge, question, StringComparison.Ordinal);
        if (repeatsOnOuter)
        {
            Assert.Single(requests, route => route == CompareRoute(Baseline, merge));
        }
        else
        {
            string[] retainedParents = target.TryGetProperty("parents-0-0", out JsonElement piece)
                ? piece.GetString()!.Split(' ')[1..]
                : target.GetProperty("addition-0").GetString()!.Split(' ')[3..];
            Assert.Equal(Baseline, Assert.Single(retainedParents));
            Assert.Contains(Head, question, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("unreadable-side", "newly reachable range")]
    [InlineData("missing-parent-list", "newly reachable range")]
    [InlineData("malformed-parent-list", "newly reachable range")]
    [InlineData("self-parent", "parent")]
    [InlineData("side-cycle", "cycle")]
    [InlineData("repeated-range-commit", "newly reachable range")]
    [InlineData("unreadable-first-parent", "newly reachable range")]
    [InlineData("first-parent-cycle", "cycle")]
    public void AnAuditAsksAboutUnreadableHistoryEvenWhenItsVerifiedLandingWasChecked(string fault, string gapDetail)
    {
        string merge = ChangesFlowTests.Merged;
        GitHubPullRequestProvider host = AuditHistoryHost([], route => (fault, route) switch
        {
            ("unreadable-side", _) when route == CommitRoute(Head) => Unavailable,
            ("missing-parent-list", _) when route == CommitRoute(Head) => Reply(new { sha = Head, tree = new { sha = OldRoot } }),
            ("malformed-parent-list", _) when route == CommitRoute(Head) => Reply(new { sha = Head, tree = new { sha = OldRoot }, parents = "invalid" }),
            ("self-parent", _) when route == CommitRoute(Head) => GitCommit(Head, OldRoot, Head),
            ("side-cycle", _) when route == CommitRoute(Head) => GitCommit(Head, OldRoot, Side),
            ("side-cycle", _) when route == CommitRoute(Side) => GitCommit(Side, OldRoot, Head),
            ("side-cycle", _) when route == CompareRoute(Baseline, merge) => Compare(3, Head, Side, merge),
            ("repeated-range-commit", _) when route == CompareRoute(Baseline, merge) => Compare(2, Head, Head, merge),
            ("unreadable-first-parent" or "first-parent-cycle", _) when route == CommitRoute(merge) => GitCommit(merge, OldRoot, Head),
            ("unreadable-first-parent", _) when route == CommitRoute(Head) => Unavailable,
            ("unreadable-first-parent", _) when route == CompareRoute(Baseline, merge) =>
                Compare(2, merge) with { ExitCode = 1 },
            ("first-parent-cycle", _) when route == CommitRoute(Head) => GitCommit(Head, OldRoot, merge),
            _ => null,
        });
        var provider = new TargetAuditTests.AuditProvider();
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);
        fixture.SeedPull();
        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(merged.Ok, merged.Message);
        Assert.Null(merged.AuditAsk);
        provider.TargetHistory = (baseline, through) => host.ObserveTargetHistory(Repository, "main", baseline, through);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Baseline });

        Assert.Equal("uncertain", result.Status);
        RecordEnvelope receipt = AuditReceipt(fixture, result);
        JsonElement target = receipt.Body.GetProperty("target");
        Assert.Equal("false", target.GetProperty("complete").GetString());
        Assert.Equal("false", target.GetProperty("historyComplete").GetString());
        Assert.Equal(merge, target.GetProperty("observedHead").GetString());
        Assert.Contains(target.EnumerateObject(), property => property.Name.StartsWith("history-", StringComparison.Ordinal)
            && property.Value.GetString()!.StartsWith(merge + " ", StringComparison.Ordinal));
        Assert.Equal("1", target.GetProperty("matched").GetString());
        string gap = target.GetProperty("gap").GetString()!;
        Assert.Contains(gapDetail, gap, StringComparison.Ordinal);
        Assert.Contains(gap, ExactQuestion(fixture, result, receipt), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing-parents")]
    [InlineData("invalid-parent")]
    [InlineData("repeated-commit")]
    [InlineData("landing-cycle")]
    public void AnAuditKeepsTheVerifiedLandingWhenASideObservationCannotBeValidated(string fault)
    {
        string merge = ChangesFlowTests.Merged;
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (_, _) => new(merge, [new(merge, false, Baseline)])
            {
                AdditionalCommits = fault switch
                {
                    "missing-parents" => [new(Head, merge, null!)],
                    "invalid-parent" => [new(Head, merge, ["invalid"])],
                    "landing-cycle" => [new(Head, merge, [merge])],
                    _ => [new(Head, merge, [Baseline]), new(Head, merge, [Side])],
                },
            },
        };
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Baseline });

        Assert.Equal("uncertain", result.Status);
        RecordEnvelope receipt = AuditReceipt(fixture, result);
        JsonElement target = receipt.Body.GetProperty("target");
        Assert.StartsWith(merge + " ", target.GetProperty("history-0").GetString(), StringComparison.Ordinal);
        string question = ExactQuestion(fixture, result, receipt);
        Assert.Contains(merge, question, StringComparison.Ordinal);
        Assert.Contains("side commit", question, StringComparison.Ordinal);
    }

    private static GitHubPullRequestProvider AuditHistoryHost(List<string> requests, Func<string, ProcessResult?> response)
    {
        string merge = ChangesFlowTests.Merged;
        return HistoryHost(requests, route => response(route) ?? (route switch
        {
            BranchRoute => Reply(new { name = "main", commit = new { sha = merge } }),
            _ when route == CommitRoute(merge) => GitCommit(merge, OldRoot, Baseline, Head),
            _ when route == CommitRoute(Baseline) => GitCommit(Baseline, OldRoot),
            _ when route == CommitRoute(Head) => GitCommit(Head, OldRoot, Baseline),
            _ when route == CompareRoute(Baseline, merge) => Compare(2, Head, merge),
            _ => null,
        }));
    }

    private static RecordEnvelope AuditReceipt(ChangesFlowTests.Fixture fixture, ChangeResponse result)
    {
        RecordWritten observation = Assert.IsType<RecordWritten>(result.Observation);
        RecordEnvelope receipt = fixture.Service.Session.Load().ById[observation.Id];
        Assert.Equal(0, fixture.Service.Validate().Errors);
        return receipt;
    }

    private static string ExactQuestion(ChangesFlowTests.Fixture fixture, ChangeResponse result, RecordEnvelope receipt)
    {
        RecordWritten writtenAsk = Assert.IsType<RecordWritten>(result.Ask);
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(writtenAsk.Id, ask.Id);
        Assert.Equal(receipt.Reference, ask.Subject);
        return EstateModel.BodyString(ask, "question")!;
    }

    [Fact]
    public void AnUnreadableSideCommitLeavesCoverageIncompleteAndKeepsTheLanding()
    {
        List<string> requests = [];
        GitHubPullRequestProvider provider = HistoryHost(requests, route => route == CommitRoute(Side) ? Unavailable : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Older,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Head, true, Older), Assert.Single(observed.Commits));
        Assert.Empty(observed.AdditionalCommits);
        Assert.DoesNotContain(CommitRoute(Side), requests);
    }

    [Fact]
    public void AMissingComparisonPageLeavesCoverageIncompleteAndKeepsTheLanding()
    {
        GitHubPullRequestProvider provider = HistoryHost([], route => route == CompareRoute(Older, Head)
            ? Compare(2, Head) : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Older,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Head, true, Older), Assert.Single(observed.Commits));
        Assert.Empty(observed.AdditionalCommits);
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
        Assert.Empty(observed.AdditionalCommits);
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
        AssertSideCommit(observed);
        Assert.Equal("The audit baseline is absent from the target's first-parent history.", observed.Reason);
    }

    [Fact]
    public void ARewriteDoesNotRepeatTheFirstParentLandingAlreadyReachableFromTheOldBaseline()
    {
        GitHubPullRequestProvider provider = HistoryHost([], route => route == CommitRoute(PriorTip)
            ? GitCommit(PriorTip, OldRoot, Baseline, Older) : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", PriorTip,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new TargetHistoryCommit(Head, true, Older), Assert.Single(observed.Commits));
        Assert.DoesNotContain(observed.Commits, commit => commit.PreviouslyReachable);
        AssertSideCommit(observed);
    }

    [Fact]
    public void ARewriteWithoutACommonFirstParentStillReadsNewlyReachableSideCommits()
    {
        List<string> requests = [];
        GitHubPullRequestProvider provider = HistoryHost(requests, route => route switch
        {
            _ when route == CommitRoute(Older) => GitCommit(Older, OldRoot),
            _ when route == CommitRoute(PriorTip) => GitCommit(PriorTip, OldRoot, Baseline),
            _ when route == CompareRoute(PriorTip, Head) => Compare(3, Older, Side, Head),
            _ => null,
        });

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", PriorTip,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.True(observed.BaselineMissing);
        Assert.Equal(Head, observed.Head);
        Assert.Equal(new[] { Older, Head }, observed.Commits.Select(commit => commit.Commit));
        Assert.Contains("common first parent", observed.Reason, StringComparison.Ordinal);
        Assert.Contains(CompareRoute(PriorTip, Head), requests);
        AssertSideCommit(observed);
    }

    [Fact]
    public void AnUnreadablePriorBaselineKeepsTheVerifiedTargetHistoryAndTheReasonForTheGap()
    {
        GitHubPullRequestProvider provider = HistoryHost([], route =>
            route == CommitRoute(PriorTip) || route == CompareRoute(PriorTip, Head) ? Unavailable : null);

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", PriorTip,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(observed.Complete);
        Assert.False(observed.BaselineMissing);
        Assert.Equal(Head, observed.Head);
        Assert.Empty(observed.Commits);
        Assert.Contains("not known", observed.Reason, StringComparison.Ordinal);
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
        Assert.Contains("newly reachable range could not be read completely", observed.Reason, StringComparison.Ordinal);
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
            if (route != CompareRoute(Baseline, Head)) return null;
            stop.Cancel();
            return Compare(3, Head) with { Outcome = ProcessOutcome.Canceled };
        });

        TargetHistoryObservation observed = provider.ObserveTargetHistory(Repository, "main", Baseline, cancellationToken: stop.Token);

        Assert.False(observed.Complete);
        Assert.Equal(new TargetHistoryCommit(Head, false, Older), Assert.Single(observed.Commits));
        Assert.Contains("canceled", observed.Reason, StringComparison.Ordinal);
        Assert.Equal(new[] { BranchRoute, CompareRoute(Baseline, Head) }, requests);
    }

    internal static GitHubPullRequestProvider FourCommitHistoryHost(string commonParent, string baseline, string side, string merge,
        List<string>? requests = null, bool workflowChanged = false) => HistoryHost(requests ?? [], route => route switch
    {
        BranchRoute => Reply(new { name = "main", commit = new { sha = merge } }),
        _ when route == CommitRoute(merge) => GitCommit(merge, workflowChanged ? NewRoot : OldRoot, baseline, side),
        _ when route == CommitRoute(baseline) => GitCommit(baseline, OldRoot, commonParent),
        _ when route == CommitRoute(side) => GitCommit(side, OldRoot, commonParent),
        _ when route == CommitRoute(commonParent) => GitCommit(commonParent, OldRoot),
        _ when route == CompareRoute(baseline, merge) => Compare(2, side, merge),
        _ => null,
    });

    private static GitHubPullRequestProvider HistoryHost(List<string> requests,
        Func<string, ProcessResult?>? response = null, TimeSpan retryDelay = default)
    {
        ProcessResult ReplyTo(string route) => response?.Invoke(route) ?? HistoryReply(route);

        return new(info =>
        {
            string route = info.ArgumentList[1];
            requests.Add(route);
            if (route == "graphql") return Reply(new { data = new { repository = (object?)null } });

            bool compare = route.StartsWith(Route + "/compare/", StringComparison.Ordinal);
            if (compare)
            {
                Assert.Equal(new[] { "api", route, "--paginate", "--jq" }, info.ArgumentList.Take(4));
                Assert.Contains(".commit.tree.sha", info.ArgumentList[4], StringComparison.Ordinal);
                Assert.Contains(".parents", info.ArgumentList[4], StringComparison.Ordinal);
                Assert.Equal(HostArguments, info.ArgumentList.Skip(5));
            }
            else if (route.StartsWith(CommitList, StringComparison.Ordinal))
            {
                Assert.Equal(new[] { "api", route, "--jq" }, info.ArgumentList.Take(3));
                Assert.Contains(".commit.tree.sha", info.ArgumentList[3], StringComparison.Ordinal);
                Assert.Contains(".parents", info.ArgumentList[3], StringComparison.Ordinal);
                Assert.Equal(HostArguments, info.ArgumentList.Skip(4));
            }
            else
            {
                Assert.Equal(new[] { "api", route, "--hostname", "github.com" }, info.ArgumentList);
            }
            ProcessResult reply = ReplyTo(route);
            if (!compare || reply.StandardOutput.Length == 0) return reply;

            string basis = route.Substring((Route + "/compare/").Length, 40);
            string[][] lines = reply.StandardOutput.Split('\n').Select(line => line.Split('\t')).ToArray();
            string common = basis == PriorTip
                ? lines.Any(line => line.Skip(1).Contains(Older, StringComparer.Ordinal)) ? Baseline : Older
                : basis;
            var commits = new List<object?[]>();
            foreach (string sha in lines.SelectMany(line => line.Skip(1)))
            {
                ProcessResult evidence = ReplyTo(CommitRoute(sha));
                if (evidence.ExitCode != 0) continue;
                using JsonDocument document = JsonDocument.Parse(evidence.StandardOutput);
                JsonElement commit = document.RootElement;
                object? parents = commit.TryGetProperty("parents", out JsonElement links)
                    ? links.ValueKind == JsonValueKind.Array
                        ? links.EnumerateArray().Select(link => link.GetProperty("sha").GetString()).ToArray()
                        : links.Clone()
                    : null;
                commits.Add([sha, commit.GetProperty("tree").GetProperty("sha").GetString(), parents]);
            }
            int total = int.Parse(lines[0][0], System.Globalization.CultureInfo.InvariantCulture);
            return reply with { StandardOutput = ComparisonPage(total, common, commits) };
        }, retryDelay);
    }

    private static ProcessResult HistoryReply(string route) => route switch
    {
        BranchRoute => Reply(new { name = "main", commit = new { sha = Head } }),
        _ when route == CommitRoute(Head) => GitCommit(Head, NewRoot, Older, Side),
        _ when route == CommitRoute(Older) => GitCommit(Older, OldRoot, Baseline),
        _ when route == CommitRoute(Side) => GitCommit(Side, OldRoot, Baseline),
        _ when route == CommitRoute(Baseline) => GitCommit(Baseline, OldRoot),
        _ when route == CommitRoute(PriorTip) => GitCommit(PriorTip, OldRoot, Older),
        _ when route == CompareRoute(Baseline, Head) => Compare(3, Older, Side, Head),
        _ when route == CompareRoute(Older, Head) => Compare(2, Side, Head),
        _ when route == CompareRoute(PriorTip, Head) => Compare(2, Side, Head),
        _ when route == TreeRoute(OldRoot) => Tree(OldRoot, ".github", "tree", OldGitHub),
        _ when route == TreeRoute(NewRoot) => Tree(NewRoot, ".github", "tree", NewGitHub),
        _ when route == TreeRoute(OldGitHub) => Tree(OldGitHub, "workflows", "tree", OldWorkflows),
        _ when route == TreeRoute(NewGitHub) => Tree(NewGitHub, "workflows", "tree", NewWorkflows),
        _ when route == TreeRoute(OldWorkflows) => Tree(OldWorkflows, "vericairn-checked-push.yml", "blob", OldWorkflow),
        _ when route == TreeRoute(NewWorkflows) => Tree(NewWorkflows, "vericairn-checked-push.yml", "blob", NewWorkflow),
        _ when route.StartsWith(CommitList, StringComparison.Ordinal) => Unavailable,
        _ => throw new ArgumentException("Unexpected provider request."),
    };

    private static string CommitRoute(string sha) => Route + "/git/commits/" + sha;

    private static string CompareRoute(string baseline, string head) => Route + $"/compare/{baseline}...{head}?per_page=100";

    private static string TreeRoute(string sha) => Route + "/git/trees/" + sha;

    private static ProcessResult GitCommit(string sha, string tree, params string[] parents) =>
        Reply(new { sha, tree = new { sha = tree }, parents = parents.Select(parent => new { sha = parent }) });

    private static ProcessResult Compare(int total, params string[] commits) =>
        new(ProcessOutcome.Exited, true, 0,
            string.Join('\n', commits.Select(sha => FormattableString.Invariant($"{total}\t{sha}"))), string.Empty);

    private static ProcessResult Tree(string sha, string path, string type, string entrySha, bool truncated = false) =>
        Reply(new { sha, truncated, tree = new[] { new { path, type, sha = entrySha, mode = type == "tree" ? "040000" : "100644" } } });

    private static ProcessResult Unavailable => new(ProcessOutcome.Exited, true, 1, string.Empty, string.Empty);

    private static ProcessResult Reply<T>(T body) => new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(body), string.Empty);

    private static void AssertSideCommit(TargetHistoryObservation observation)
    {
        TargetHistoryAddition addition = Assert.Single(observation.AdditionalCommits);
        Assert.Equal(Side, addition.Commit);
        Assert.Equal(Head, addition.Landing);
        Assert.Equal(Baseline, Assert.Single(addition.Parents));
    }
}
