// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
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
        var provider = new GitHubReleaseProvider(host.Run);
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
        var provider = new GitHubReleaseProvider(host.Run);

        DispatchReceipt receipt = provider.Dispatch(Request(Tag));

        Assert.Equal("123", receipt.RunId);
        Assert.Equal([Tag], host.DispatchedRefs);
        Assert.Equal([CommitA], host.DispatchedCommits);
        Assert.Equal(1, host.Writes);
        Assert.Equal("tag", host.ReadImmediatelyBeforeDispatch);
        Assert.True(host.ReadProtection);
    }

    internal static ProcessResult? ApprovedTagRead(ProcessStartInfo info) =>
        info.ArgumentList[0] == "workflow" ? null : new Host("protected").Run(info);

    internal static DispatchRequest Request(string reference = Tag) => new(Repository,
        new Dictionary<string, string> { ["ref"] = reference },
        new Dictionary<string, string> { ["version"] = "1.0.0" }, CommitA);

    private sealed class Host(string condition)
    {
        public List<string> DispatchedRefs { get; } = [];
        public List<string> DispatchedCommits { get; } = [];
        public int Writes { get; private set; }
        public bool ReadProtection { get; private set; }
        public string? ReadImmediatelyBeforeDispatch { get; private set; }

        public ProcessResult Run(ProcessStartInfo info)
        {
            string[] args = [.. info.ArgumentList];
            if (args[0] == "auth")
            {
                ReadImmediatelyBeforeDispatch = "auth";
                return Success("");
            }

            if (args[0] == "workflow")
            {
                string reference = args[Array.IndexOf(args, "--ref") + 1];
                DispatchedRefs.Add(reference);
                DispatchedCommits.Add(condition is "mutable at handoff" or "different commit" or "branch" ? CommitB : CommitA);
                Writes++;
                return Success($"https://github.com/{Repository}/actions/runs/123\n");
            }

            Assert.Equal("api", args[0]);
            string endpoint = args.First(arg => arg.StartsWith("repos/", StringComparison.Ordinal));
            if (endpoint.StartsWith($"repos/{Repository}/commits/", StringComparison.Ordinal))
            {
                ReadImmediatelyBeforeDispatch = "commit";
                return Success(CommitA + "\n");
            }

            if (endpoint.StartsWith($"repos/{Repository}/rulesets?", StringComparison.Ordinal))
            {
                ReadImmediatelyBeforeDispatch = "rulesets";
                return condition == "mutable at handoff" ? Success("[[]]") : Success("""[[{"id":17,"target":"tag","enforcement":"active"}]]""");
            }

            if (endpoint == $"repos/{Repository}/rulesets/17")
            {
                ReadProtection = true;
                ReadImmediatelyBeforeDispatch = "protection";
                if (condition == "unreadable protection") return Unavailable();

                string bypass = condition == "bypass actor" ? """[{"actor_id":5,"actor_type":"Team","bypass_mode":"always"}]""" : "[]";
                string deletion = condition == "no deletion rule" ? "" : """,{"type":"deletion"}""";
                return Success(
                    $$$"""
                    {"id":17,"target":"tag","source_type":"Repository","source":"{{{Repository}}}","enforcement":"active",
                     "bypass_actors":{{{bypass}}},"conditions":{"ref_name":{"include":["{{{Tag}}}"],"exclude":[]}},
                     "rules":[{"type":"update","parameters":{"update_allows_fetch_and_merge":false}}{{{deletion}}}]}
                    """);
            }

            if (endpoint == $"repos/{Repository}/git/ref/tags/reviewed-1.0.0")
            {
                ReadImmediatelyBeforeDispatch = "tag";
                if (condition == "missing") return Unavailable();
                string commit = condition == "different commit" ? CommitB : CommitA;
                return Success($$$"""{"ref":"{{{Tag}}}","object":{"type":"commit","sha":"{{{commit}}}"}}""");
            }

            Writes++;
            throw new InvalidOperationException($"Unexpected provider endpoint {endpoint}.");
        }

        private static ProcessResult Success(string value) => new(ProcessOutcome.Exited, true, 0, value, "");
        private static ProcessResult Unavailable() => new(ProcessOutcome.Exited, true, 1, "", "HTTP 404");
    }
}
