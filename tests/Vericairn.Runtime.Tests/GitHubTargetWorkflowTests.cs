// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubTargetWorkflowTests
{
    private const string Repository = "Example/workflows";
    private const string Route = "repos/" + Repository;
    private const string Workflow = "vericairn-checked-push.yml";
    private static readonly string Baseline = new('a', 40), First = new('b', 40), Second = new('c', 40), Head = new('d', 40);
    private static readonly string OldRoot = new('1', 40), NewRoot = new('2', 40), OldGitHub = new('3', 40), NewGitHub = new('4', 40);
    private static readonly string OldFolder = new('5', 40), NewFolder = new('6', 40), OldFile = new('7', 40), NewFile = new('8', 40);

    [Theory]
    [InlineData("mode", true, 3)]
    [InlineData("blob", true, 3)]
    [InlineData("tree", true, 3)]
    [InlineData("submodule", true, 3)]
    [InlineData("no-workflow", true, 3)]
    [InlineData("no-github", true, 3)]
    [InlineData("github-is-blob", true, 3)]
    [InlineData("same", false, 3)]
    public void BatchesPreserveTheQueueWorkflowIdentity(string change, bool expectedChanged, int batches)
    {
        var fast = new Host(change);
        var rest = new Host(change) { GraphUnavailable = true };

        TargetHistoryObservation result = fast.Observe();
        TargetHistoryObservation fallback = rest.Observe();

        Assert.True(result.Complete, result.Reason);
        Assert.Equal([expectedChanged, false, false], result.Commits.Select(commit => commit.QueueWorkflowChanged));
        Assert.Equal(fallback.Complete, result.Complete);
        Assert.Equal(fallback.Reason, result.Reason);
        Assert.Equal(fallback.Commits, result.Commits);
        Assert.Equal(batches, fast.GraphCalls);
        Assert.Empty(fast.TreeCalls);
        Assert.NotEmpty(rest.TreeCalls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong-oid")]
    [InlineData("duplicate-entry")]
    [InlineData("invalid-mode")]
    [InlineData("non-tree")]
    public void AnAmbiguousAliasUsesThePinnedRestTree(string ambiguity)
    {
        var host = new Host("mode") { GraphAmbiguity = ambiguity };

        TargetHistoryObservation result = host.Observe();

        Assert.True(result.Complete, result.Reason);
        Assert.True(result.Commits[0].QueueWorkflowChanged);
        Assert.Equal(NewFolder, Assert.Single(host.TreeCalls));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void AFailedPinnedTreeIsRequestedOnceMoreAcrossAllLandings(int failures, bool expectedComplete)
    {
        var host = new Host("mode") { GraphAmbiguity = "missing", RestFailures = failures };

        TargetHistoryObservation result = host.Observe();

        Assert.Equal(expectedComplete, result.Complete);
        Assert.Equal(expectedComplete, result.Commits[0].QueueWorkflowChanged);
        Assert.Equal([First, Second, Head], result.Commits.Select(commit => commit.Commit));
        Assert.Equal([NewFolder, NewFolder], host.TreeCalls);
        if (!expectedComplete) Assert.Contains("queue workflow could not be read", result.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProcessOutcome.TimedOut, true)]
    [InlineData(ProcessOutcome.Canceled, false)]
    public void ATreeQueryThatReachesItsOwnTimeLimitIsFollowedBySingleTrees(object ending, bool goesOn)
    {
        var host = new Host("mode") { GraphOutcome = (ProcessOutcome)ending };

        TargetHistoryObservation result = host.Observe();

        // Only a stop by the caller or the audit's own limit ends the reading. The query itself is not asked again.
        Assert.Equal(1, host.GraphCalls);
        Assert.Equal([First, Second, Head], result.Commits.Select(commit => commit.Commit));
        Assert.Equal(goesOn, result.Complete);
        Assert.Equal(goesOn, result.Commits[0].QueueWorkflowChanged);
        string[] trees = goesOn ? [OldRoot, NewRoot, OldGitHub, NewGitHub, OldFolder, NewFolder] : [];
        Assert.Equal(trees, host.TreeCalls.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ASingleTreeThatReachesItsOwnTimeLimitLeavesTheOthersRead()
    {
        var host = new Host("mode") { GraphOutcome = ProcessOutcome.TimedOut, RestTimesOut = true };

        TargetHistoryObservation result = host.Observe();

        Assert.False(result.Complete);
        Assert.Equal([First, Second, Head], result.Commits.Select(commit => commit.Commit));
        Assert.Single(host.TreeCalls, tree => tree == NewFolder);
        Assert.Contains("queue workflow could not be read", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ATruncatedPinnedTreeIsARefusalAndIsNotRequestedAgain()
    {
        var host = new Host("mode") { GraphAmbiguity = "missing", RestTruncated = true };

        TargetHistoryObservation result = host.Observe();

        Assert.False(result.Complete);
        Assert.Equal([First, Second, Head], result.Commits.Select(commit => commit.Commit));
        Assert.Equal(NewFolder, Assert.Single(host.TreeCalls));
        Assert.Contains("queue workflow could not be read", result.Reason, StringComparison.Ordinal);
    }

    private sealed record Entry(string Name, string Oid, int Mode, string Type)
    {
        public object Graph() => new { name = Name, oid = Oid, mode = Mode, type = Type };
        public object Rest() => new { path = Name, sha = Oid, mode = Convert.ToString(Mode, 8).PadLeft(6, '0'), type = Type };
    }

    private sealed class Host
    {
        private readonly Dictionary<string, Entry[]> trees;

        public bool GraphUnavailable { get; init; }
        public ProcessOutcome GraphOutcome { get; init; } = ProcessOutcome.Exited;
        public bool RestTimesOut { get; init; }
        public string? GraphAmbiguity { get; init; }
        public int RestFailures { get; init; }
        public bool RestTruncated { get; init; }
        public int GraphCalls { get; private set; }
        public List<string> TreeCalls { get; } = [];

        public Host(string change)
        {
            trees = new(StringComparer.Ordinal)
            {
                [OldRoot] = [new(".github", OldGitHub, 16384, "tree")],
                [NewRoot] = [new(".github", NewGitHub, 16384, "tree")],
                [OldGitHub] = [new("workflows", OldFolder, 16384, "tree")],
                [NewGitHub] = [new("workflows", NewFolder, 16384, "tree")],
                [OldFolder] = [new(Workflow, OldFile, 33188, "blob")],
                [NewFolder] = [new(Workflow, OldFile, 33188, "blob")],
            };
            switch (change)
            {
                case "mode":
                    trees[NewFolder] = [new(Workflow, OldFile, 33261, "blob")];
                    break;
                case "blob":
                    trees[NewFolder] = [new(Workflow, NewFile, 33188, "blob")];
                    break;
                case "tree":
                    trees[NewFolder] = [new(Workflow, NewFile, 16384, "tree")];
                    break;
                case "submodule":
                    trees[NewFolder] = [new(Workflow, NewFile, 57344, "commit")];
                    break;
                case "no-workflow":
                    trees[NewFolder] = [];
                    break;
                case "no-github":
                    trees[NewRoot] = [];
                    break;
                case "github-is-blob":
                    trees[NewRoot] = [new(".github", NewFile, 33188, "blob")];
                    break;
            }
        }

        public TargetHistoryObservation Observe()
        {
            var provider = new GitHubPullRequestProvider(Request);
            return provider.ObserveTargetHistory(Repository, "main", Baseline, cancellationToken: TestContext.Current.CancellationToken);
        }

        private ProcessResult Request(ProcessStartInfo info)
        {
            string route = info.ArgumentList[1];
            return route switch
            {
                "graphql" => Graph(info),
                Route + "/branches/main" => Reply(new { name = "main", commit = new { sha = Head } }),
                _ when route.StartsWith(Route + "/compare/", StringComparison.Ordinal) => Comparison(),
                _ when route == Route + "/git/commits/" + Baseline => Commit(Baseline, OldRoot),
                _ when route == Route + "/git/commits/" + First => Commit(First, NewRoot, Baseline),
                _ when route == Route + "/git/commits/" + Second => Commit(Second, NewRoot, First),
                _ when route == Route + "/git/commits/" + Head => Commit(Head, NewRoot, Second),
                _ when route.StartsWith(Route + "/git/trees/", StringComparison.Ordinal) => Tree(route[(Route.Length + "/git/trees/".Length)..]),
                _ => throw new ArgumentException("Unexpected provider request."),
            };
        }

        private static ProcessResult Comparison() => Reply(new object[]
        {
            3, Baseline, new object[] { new object[] { First, NewRoot, new[] { Baseline } },
                new object[] { Second, NewRoot, new[] { First } }, new object[] { Head, NewRoot, new[] { Second } } },
        });

        private ProcessResult Graph(ProcessStartInfo info)
        {
            GraphCalls++;
            Assert.Equal("api", info.ArgumentList[0]);
            Assert.Contains("owner=Example", info.ArgumentList);
            Assert.Contains("name=workflows", info.ArgumentList);
            Assert.Contains("--jq", info.ArgumentList);
            if (GraphOutcome != ProcessOutcome.Exited) return new(GraphOutcome, true, null, string.Empty, string.Empty);
            if (GraphUnavailable) return Reply(new { data = new { repository = (object?)null } });

            const string aliasDelimiter = ":object(expression:\"";
            var repository = new Dictionary<string, object>(StringComparer.Ordinal);
            string[] queryParts = info.ArgumentList[3].Split(aliasDelimiter, StringSplitOptions.None);
            for (int index = 1; index < queryParts.Length; index++)
            {
                string tree = queryParts[index].Split('"', 2)[0];
                string alias = queryParts[index - 1].Split([' ', '{'])[^1];
                Entry[] treeEntries = trees[tree];
                object Response(string type, string oid, object entries) => new { __typename = type, oid, entries };
                if (tree != NewFolder || GraphAmbiguity is null)
                {
                    repository.Add(alias, Response("Tree", tree, treeEntries.Select(entry => entry.Graph())));
                    continue;
                }

                switch (GraphAmbiguity)
                {
                    case "missing":
                        break;
                    case "wrong-oid":
                        repository.Add(alias, Response("Tree", OldFolder, treeEntries.Select(entry => entry.Graph())));
                        break;
                    case "duplicate-entry":
                        repository.Add(alias, Response("Tree", tree, treeEntries.Concat(treeEntries).Select(entry => entry.Graph())));
                        break;
                    case "invalid-mode":
                        repository.Add(alias, Response("Tree", tree, new[] { new { name = Workflow, oid = NewFile, mode = "invalid", type = "blob" } }));
                        break;
                    case "non-tree":
                        repository.Add(alias, Response("Blob", tree, treeEntries.Select(entry => entry.Graph())));
                        break;
                    default:
                        throw new ArgumentException("Unknown fixture ambiguity.");
                }
            }
            return Reply(new { data = new { repository } });
        }

        private ProcessResult Tree(string sha)
        {
            TreeCalls.Add(sha);
            if (RestTimesOut && sha == NewFolder) return new(ProcessOutcome.TimedOut, true, null, string.Empty, string.Empty);
            if (sha == NewFolder && TreeCalls.Count(tree => tree == sha) <= RestFailures)
                return new(ProcessOutcome.Exited, true, 1, string.Empty, string.Empty);

            return Reply(new { sha, truncated = sha == NewFolder && RestTruncated, tree = trees[sha].Select(entry => entry.Rest()) });
        }

        private static ProcessResult Commit(string sha, string tree, params string[] parents) =>
            Reply(new { sha, tree = new { sha = tree }, parents = parents.Select(parent => new { sha = parent }) });

        private static ProcessResult Reply<T>(T body) =>
            new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(body), string.Empty);
    }
}
