// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubReleaseTagTests
{
    private const string Repository = "example/widget";
    internal const string Tag = "refs/tags/reviewed-1.0.0";
    private const string CommitA = "0123456789abcdef0123456789abcdef01234567";
    private const string CommitB = "3456789abcdef0123456789abcdef0123456789a";

    [Theory]
    [InlineData("mutable at handoff", "protected")]
    [InlineData("missing", "Create it at commit 0123456789abcdef0123456789abcdef01234567 and protect it against updates and deletion")]
    [InlineData("malformed protection", "unreadable release evidence")]
    [InlineData("different commit", "Dispatch needs a protected tag at exactly this commit.")]
    [InlineData("unreadable protection", "The login must be able to read it with its bypass list.")]
    [InlineData("bypass actor", "The repository needs an active tag ruleset that includes exactly refs/tags/")]
    [InlineData("no deletion rule", "forbids updates and deletion, and has no exclusions and no bypass actors")]
    [InlineData("branch", "give its full name, refs/tags/<name>, as the release's ref")]
    public void ARefWithoutVerifiedTagProtectionAtTheReviewedCommitHasNoEffects(string condition, string reason)
    {
        var host = new Host(condition);
        var provider = new GitHubReleaseStandIn(host.Run).Provider();
        Exception? refusal = Record.Exception(() => provider.Dispatch(Request(condition == "branch" ? "main" : Tag)));

        Assert.Multiple(
            () => Assert.IsType<ProviderRefusedException>(refusal),
            () => Assert.Contains(reason, refusal?.Message ?? "", StringComparison.OrdinalIgnoreCase),
            // It says what is needed, and names no work order of the estate that develops Vericairn.
            () => Assert.DoesNotMatch(@"\b[A-Z]+-\d+\b", refusal?.Message ?? ""),
            () => Assert.Empty(host.DispatchedCommits),
            () => Assert.Equal(0, host.Writes));
    }

    [Fact]
    public void AProtectedTagAtTheReviewedCommitIsTheOnlyDispatchedRef()
    {
        var host = new Host("protected");
        var provider = new GitHubReleaseStandIn(host.Run).Provider();

        DispatchReceipt receipt = provider.Dispatch(Request(Tag));

        Assert.Equal("123", receipt.RunId);
        Assert.Equal([Tag], host.DispatchedRefs);
        Assert.Equal([CommitA], host.DispatchedCommits);
        Assert.Equal(1, host.Writes);
        Assert.Equal("tag", host.ReadImmediatelyBeforeDispatch);
        Assert.True(host.ReadProtection);
    }

    [Fact]
    public void ATagThatMovesAfterTheRulesetReadIsRefusedBeforeDispatch()
    {
        var host = new Host("moves after protection read");
        GitHubReleaseProvider provider = new GitHubReleaseStandIn(host.Run).Provider();

        Exception? refusal = Record.Exception(() => provider.Dispatch(Request()));

        Assert.Multiple(
            () => Assert.IsType<ProviderRefusedException>(refusal),
            () => Assert.Contains("does not resolve to the reviewed commit", refusal?.Message ?? "", StringComparison.OrdinalIgnoreCase),
            () => Assert.Equal([CommitA, CommitB], host.ReadTagCommits),
            () => Assert.True(host.ReadProtection),
            () => Assert.Empty(host.DispatchedCommits),
            () => Assert.Equal(0, host.Writes));
    }

    [Theory]
    [InlineData(401, "none", "shows no run of release.yml")]
    [InlineData(403, "none", "shows no run of release.yml")]
    // The workflow's own list answers 404 when its file is missing. The repository's list answers.
    [InlineData(404, "none", "shows no run of release.yml")]
    [InlineData(422, "none", "shows no run of release.yml")]
    [InlineData(422, "another workflow", "shows no run of release.yml")]
    public void AClearRefusalIsConfirmedByEveryDispatchedRunOfTheReleaseCommit(int status, string runs, string answer)
    {
        var (failure, listings) = RefusedDispatch(status, runs);

        var refused = Assert.IsType<ProviderRefusedException>(failure);
        Assert.True(refused.VerifiedNonDispatch);
        Assert.Contains($"HTTP {status}", refused.Message, StringComparison.Ordinal);
        Assert.Contains("list of dispatched runs at commit 0123456789ab " + answer, refused.Message, StringComparison.Ordinal);
        Assert.Equal([RunList], listings);
    }

    [Theory]
    [InlineData(422, "own run", "shows run 123 of release.yml")]
    [InlineData(404, "own run", "shows run 123 of release.yml")]
    [InlineData(422, "own run on another ref", "shows run 123 of release.yml")]
    [InlineData(422, "own run without a number", "shows a run of release.yml")]
    [InlineData(422, "own run on a page of more", "shows run 123 of release.yml")]
    [InlineData(422, "more rows than read", "could not be read in full")]
    [InlineData(422, "fewer rows than counted", "could not be read in full")]
    [InlineData(422, "no count", "could not be read in full")]
    [InlineData(422, "no list", "could not be read in full")]
    [InlineData(422, "unknown workflow", "could not be read in full")]
    [InlineData(422, "another commit", "could not be read in full")]
    [InlineData(422, "not JSON", "could not be read in full")]
    [InlineData(422, "missing", "could not be read in full")]
    [InlineData(422, "failing", "could not be read in full")]
    public void ARefusalStaysAPossibleStartWhenAnOwnRunIsListedOrTheListIsNotReadInFull(int status, string runs, string answer)
    {
        var (failure, listings) = RefusedDispatch(status, runs);

        var uncertain = Assert.IsType<ProviderUncertainException>(failure);
        Assert.Contains("list of dispatched runs at commit 0123456789ab " + answer, uncertain.Message, StringComparison.Ordinal);
        // The provider says what it saw. What follows depends on the release's proof, and the runtime says it.
        Assert.DoesNotContain("reconcile", uncertain.Message, StringComparison.Ordinal);
        Assert.Equal([RunList], listings);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(409)]
    [InlineData(500)]
    public void AnotherAnswerThanAClearRefusalIsNotConfirmedByAnyList(int status)
    {
        var (failure, listings) = RefusedDispatch(status, "none");

        Assert.IsType<ProviderUncertainException>(failure);
        Assert.Empty(listings);
    }

    [Theory]
    [InlineData("77", "own run", false)]
    [InlineData("88", "own run", true)]
    [InlineData("88", "own run without a workflow number", false)]
    public void AWorkflowNamedByItsNumberIsFoundByItsNumber(string workflow, string runs, bool confirmed)
    {
        var (failure, _) = RefusedDispatch(422, runs, workflow);

        Assert.Equal(confirmed, failure is ProviderRefusedException { VerifiedNonDispatch: true });
        Assert.Equal(!confirmed, failure is ProviderUncertainException);
    }

    private const string RunList = $"repos/{Repository}/actions/runs?event=workflow_dispatch&head_sha={CommitA}&per_page=100";

    private static (Exception? Failure, List<string> Listings) RefusedDispatch(int status, string runs, string? workflow = null)
    {
        List<string> listings = [];
        int dispatches = 0;
        var provider = new GitHubReleaseStandIn(request =>
        {
            string endpoint = GitHubReleaseStandIn.Path(request);
            if (request.Method == HttpMethod.Post)
            {
                dispatches++;
                return new HttpResponseMessage((System.Net.HttpStatusCode)status);
            }

            if (!endpoint.Contains("/runs", StringComparison.Ordinal)) return ApprovedTagRead(request);
            listings.Add(endpoint);
            return endpoint == RunList ? ListedRuns(runs) : GitHubReleaseStandIn.Missing();
        }).Provider();
        DispatchRequest dispatch = Request();
        if (workflow is not null)
            dispatch = dispatch with { Settings = new Dictionary<string, string>(dispatch.Settings) { ["workflow"] = workflow } };

        Exception? failure = Record.Exception(() => provider.Dispatch(dispatch));

        Assert.Equal(1, dispatches);
        return (failure, listings);
    }

    private static HttpResponseMessage ListedRuns(string runs)
    {
        const string own = $$"""{"id":123,"workflow_id":77,"path":".github/workflows/release.yml","head_branch":"reviewed-1.0.0","head_sha":"{{CommitA}}"}""";
        const string other = $$"""{"id":124,"workflow_id":78,"path":".github/workflows/nightly.yml@refs/heads/main","head_sha":"{{CommitA}}"}""";
        return runs switch
        {
            "none" => Listed(0),
            "another workflow" => Listed(1, other),
            "own run" => Listed(2, other, own),
            "own run on another ref" => Listed(1, own.Replace("release.yml", "release.yml@refs/heads/main", StringComparison.Ordinal).Replace("reviewed-1.0.0", "main", StringComparison.Ordinal)),
            "own run without a number" => Listed(1, own.Replace("\"id\":123,", "", StringComparison.Ordinal)),
            "own run without a workflow number" => Listed(1, own.Replace("\"workflow_id\":77,", "", StringComparison.Ordinal)),
            "own run on a page of more" => Listed(101, other, own),
            "more rows than read" => Listed(101, other),
            "fewer rows than counted" => Listed(1),
            "no count" => GitHubReleaseStandIn.Ok("""{"workflow_runs":[]}"""),
            "no list" => GitHubReleaseStandIn.Ok("""{"total_count":0}"""),
            "unknown workflow" => Listed(2, other, $$"""{"id":125,"head_sha":"{{CommitA}}"}"""),
            "another commit" => Listed(1, other.Replace(CommitA, CommitB, StringComparison.Ordinal)),
            "not JSON" => GitHubReleaseStandIn.Ok("<html>"),
            "missing" => GitHubReleaseStandIn.Missing(),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway),
        };

        static HttpResponseMessage Listed(int count, params string[] rows) =>
            GitHubReleaseStandIn.Ok($$"""{"total_count":{{count}},"workflow_runs":[{{string.Join(',', rows)}}]}""");
    }

    internal static HttpResponseMessage ApprovedTagRead(HttpRequestMessage request) => new Host("protected").Run(request);

    internal static DispatchRequest Request(string reference = Tag) => new(Repository,
        new Dictionary<string, string> { ["ref"] = reference },
        new Dictionary<string, string> { ["version"] = "1.0.0" }, CommitA);

    private sealed class Host(string condition)
    {
        public List<string> DispatchedRefs { get; } = [];
        public List<string> DispatchedCommits { get; } = [];
        public List<string> ReadTagCommits { get; } = [];
        public int Writes { get; private set; }
        public bool ReadProtection { get; private set; }
        public string? ReadImmediatelyBeforeDispatch { get; private set; }

        private string CurrentCommit => condition is "different commit" or "branch"
            || condition == "moves after protection read" && ReadProtection ? CommitB : CommitA;

        public HttpResponseMessage Run(HttpRequestMessage request)
        {
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal($"repos/{Repository}/actions/workflows/release.yml/dispatches", GitHubReleaseStandIn.Path(request));
                using JsonDocument payload = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                string reference = payload.RootElement.GetProperty("ref").GetString()!;
                Assert.Equal("1.0.0", payload.RootElement.GetProperty("inputs").GetProperty("version").GetString());
                DispatchedRefs.Add(reference);
                DispatchedCommits.Add(condition == "mutable at handoff" ? CommitB : CurrentCommit);
                Writes++;
                return GitHubReleaseStandIn.Ok($$"""{"workflow_run_id":123,"html_url":"https://github.com/{{Repository}}/actions/runs/123"}""");
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            string endpoint = GitHubReleaseStandIn.Path(request);
            if (endpoint.StartsWith($"repos/{Repository}/commits/", StringComparison.Ordinal))
            {
                ReadImmediatelyBeforeDispatch = "commit";
                return GitHubReleaseStandIn.Ok($$"""{"sha":"{{CommitA}}"}""");
            }

            if (endpoint.StartsWith($"repos/{Repository}/rulesets?", StringComparison.Ordinal))
            {
                ReadImmediatelyBeforeDispatch = "rulesets";
                return condition == "mutable at handoff" ? GitHubReleaseStandIn.Ok("[]") : GitHubReleaseStandIn.Ok("""[{"id":17,"target":"tag","enforcement":"active"}]""");
            }

            if (endpoint == $"repos/{Repository}/rulesets/17")
            {
                ReadProtection = true;
                ReadImmediatelyBeforeDispatch = "protection";
                if (condition == "unreadable protection") return GitHubReleaseStandIn.Missing();
                if (condition == "malformed protection") return GitHubReleaseStandIn.Ok("{");

                string bypass = condition == "bypass actor" ? """[{"actor_id":5,"actor_type":"Team","bypass_mode":"always"}]""" : "[]";
                string deletion = condition == "no deletion rule" ? "" : """,{"type":"deletion"}""";
                return GitHubReleaseStandIn.Ok(
                    $$$"""
                    {"id":17,"target":"tag","source_type":"Repository","source":"{{{Repository}}}","enforcement":"active",
                     "bypass_actors":{{{bypass}}},"conditions":{"ref_name":{"include":["{{{Tag}}}"],"exclude":[]}},
                     "rules":[{"type":"update","parameters":{"update_allows_fetch_and_merge":false}}{{{deletion}}}]}
                    """);
            }

            if (endpoint == $"repos/{Repository}/git/ref/tags/reviewed-1.0.0")
            {
                ReadImmediatelyBeforeDispatch = "tag";
                if (condition == "missing") return GitHubReleaseStandIn.Missing();
                string commit = CurrentCommit;
                ReadTagCommits.Add(commit);
                return GitHubReleaseStandIn.Ok($$$"""{"ref":"{{{Tag}}}","object":{"type":"commit","sha":"{{{commit}}}"}}""");
            }

            Writes++;
            throw new InvalidOperationException($"Unexpected provider endpoint {endpoint}.");
        }

    }
}
