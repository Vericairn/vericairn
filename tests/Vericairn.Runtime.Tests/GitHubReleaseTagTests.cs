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
    [InlineData("missing", "missing")]
    [InlineData("different commit", "commit")]
    [InlineData("unreadable protection", "protection")]
    [InlineData("bypass actor", "protected")]
    [InlineData("no deletion rule", "protected")]
    [InlineData("branch", "tag")]
    public void ARefWithoutVerifiedTagProtectionAtTheReviewedCommitHasNoEffects(string condition, string reason)
    {
        var host = new Host(condition);
        var provider = new GitHubReleaseStandIn(host.Run).Provider();
        Exception? refusal = Record.Exception(() => provider.Dispatch(Request(condition == "branch" ? "main" : Tag)));

        Assert.Multiple(
            () => Assert.IsType<ProviderRefusedException>(refusal),
            () => Assert.Contains(reason, refusal?.Message ?? "", StringComparison.OrdinalIgnoreCase),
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
    [InlineData(401, "empty", true)]
    [InlineData(403, "empty", true)]
    [InlineData(404, "empty", true)]
    [InlineData(422, "empty", true)]
    [InlineData(422, "found", false)]
    [InlineData(422, "unreadable", false)]
    [InlineData(422, "incomplete", false)]
    [InlineData(409, "empty", false)]
    public void ADispatchRefusalNeedsAReadableRunListWithNoRunForTheRelease(int status, string runs, bool refused)
    {
        int dispatches = 0, listings = 0;
        var provider = new GitHubReleaseStandIn(request =>
        {
            string endpoint = GitHubReleaseStandIn.Path(request);
            if (request.Method == HttpMethod.Post)
            {
                dispatches++;
                return new HttpResponseMessage((System.Net.HttpStatusCode)status);
            }

            if (!endpoint.Contains("/runs?", StringComparison.Ordinal)) return ApprovedTagRead(request);
            listings++;
            return runs switch
            {
                "unreadable" => GitHubReleaseStandIn.Missing(),
                "found" => GitHubReleaseStandIn.Ok("""{"total_count":1,"workflow_runs":[{"id":123,"head_branch":"reviewed-1.0.0"}]}"""),
                "incomplete" => GitHubReleaseStandIn.Ok("""{"total_count":1,"workflow_runs":[]}"""),
                _ => GitHubReleaseStandIn.Ok("""{"total_count":0,"workflow_runs":[]}"""),
            };
        }).Provider();

        Exception? failure = Record.Exception(() => provider.Dispatch(Request()));

        Assert.Equal(1, dispatches);
        if (refused)
        {
            Assert.IsType<ProviderRefusedException>(failure);
            Assert.Contains("no run", failure!.Message, StringComparison.Ordinal);
        }
        else Assert.IsType<ProviderUncertainException>(failure);
        Assert.Equal(status == 409 ? 0 : 1, listings);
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
