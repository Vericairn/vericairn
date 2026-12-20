// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ProviderProcessTests
{
    [Theory]
    [InlineData("main")]
    [InlineData("release/1.0")]
    public void GitHubResolvesTheBuildRefAtTheProvider(string reference)
    {
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        var provider = new GitHubReleaseProvider(info =>
        {
            Assert.Equal(["api", $"repos/Example/widget/commits/{Uri.EscapeDataString(reference)}", "--jq", ".sha"], info.ArgumentList);
            return new(ProcessOutcome.Exited, true, 0, commit + "\n", string.Empty);
        });
        Assert.Equal(commit, provider.ResolveCommit("Example/widget", new Dictionary<string, string> { ["ref"] = reference }));
    }

    [Fact]
    public void GitHubVerificationUsesTheReportedWorkflowAndRepository()
    {
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        var provider = new GitHubReleaseProvider(info =>
        {
            Assert.Contains("workflowDatabaseId", info.ArgumentList[^1], StringComparison.Ordinal);
            return new(ProcessOutcome.Exited, true, 0, $$"""
                {"databaseId":42,"status":"completed","conclusion":"success","headSha":"{{commit}}","url":"https://github.com/Example/Other/actions/runs/42","workflowDatabaseId":98}
                """, string.Empty);
        });

        var verification = Checks.VerificationOfRun(provider.ObserveRun("Example/Widget", "42")!, "declared-workflow.yml");
        Assert.Equal(commit, verification["commit"]!.GetValue<string>());
        Assert.Equal("passed", verification["outcome"]!.GetValue<string>());
        Assert.Equal("98", verification["environment"]!["checkSource"]!.GetValue<string>());
        Assert.Equal("https://github.com/example/other", verification["environment"]!["repository"]!.GetValue<string>());
        Assert.Equal("98", verification["environment"]!["runWorkflow"]!.GetValue<string>());
        Assert.Equal("42", verification["environment"]!["runId"]!.GetValue<string>());
        Assert.Equal(commit, verification["environment"]!["runHead"]!.GetValue<string>());
        Assert.Equal("completed", verification["environment"]!["runStatus"]!.GetValue<string>());
        Assert.Equal("success", verification["environment"]!["runConclusion"]!.GetValue<string>());
        const string runUrl = "https://github.com/Example/Other/actions/runs/42";
        Assert.Equal(runUrl, verification["environment"]!["runUrl"]!.GetValue<string>());
        Assert.Equal(runUrl, verification["evidence"]![0]!["location"]!.GetValue<string>());
    }

    [Fact]
    public void GitHubRefusesAReportForADifferentRunId()
    {
        var provider = new GitHubReleaseProvider(_ => new(ProcessOutcome.Exited, true, 0,
            """{"databaseId":43,"status":"completed","conclusion":"success","url":"https://github.com/Example/Widget/actions/runs/43","workflowDatabaseId":98}""",
            string.Empty));

        Assert.Null(provider.ObserveRun("Example/Widget", "42"));
    }

    [Theory]
    [InlineData("NotStarted", false)]
    [InlineData("TimedOut", true)]
    [InlineData("Canceled", true)]
    [InlineData("OutputLimitExceeded", true)]
    [InlineData("Failed", true)]
    public void GitNeverParsesAnIncompleteObservation(string outcome, bool started)
    {
        string repository = Directory.CreateTempSubdirectory("vericairn-source-process-").FullName;
        try
        {
            RunEstate.Git(repository, "init", "-q", "--initial-branch=main");
            RunEstate.Git(repository, "config", "core.autocrlf", "false");
            RunEstate.Git(repository, "commit", "-qm", "Fixture", "--allow-empty");
            var adapter = new GitCommandAdapter(info =>
            {
                Assert.Equal("git", info.FileName);
                Assert.Equal("0", info.Environment["GIT_OPTIONAL_LOCKS"]);
                return info.ArgumentList.Contains("config") ? BoundedProcess.Run(info, TestTiming.HangTimeout) : Failure(outcome, started);
            });

            Assert.Throws<ProviderRefusedException>(() => adapter.IsRepository(repository));
            Assert.Throws<ProviderRefusedException>(() => adapter.Inspect(repository));
        }
        finally
        {
            // Git writes its object files read-only, which a plain recursive delete cannot remove on Windows.
            WorkspaceCleanup.Delete(repository);
        }
    }

    [Theory]
    [InlineData("NotStarted", false)]
    [InlineData("Canceled", false)]
    [InlineData("TimedOut", true)]
    [InlineData("Canceled", true)]
    [InlineData("OutputLimitExceeded", true)]
    [InlineData("Failed", true)]
    public void GhDistinguishesFailureToStartFromAnUnknownDispatch(string outcome, bool started)
    {
        int calls = 0;
        var provider = new GitHubReleaseProvider(info =>
        {
            Assert.Equal("gh", info.FileName);
            Assert.Equal("1", info.Environment["GH_PROMPT_DISABLED"]);
            if (++calls == 1)
            {
                Assert.Equal("auth", info.ArgumentList[0]);
                return Success();
            }

            Assert.Equal("workflow", info.ArgumentList[0]);
            return Failure(outcome, started);
        });
        if (started)
        {
            Assert.Throws<ProviderUncertainException>(() => provider.Dispatch(Request()));
        }
        else
        {
            Assert.Throws<ProviderRefusedException>(() => provider.Dispatch(Request()));
        }

        Assert.Equal(2, calls);
    }

    [Fact]
    public void APreflightTimeoutHasNoReleaseEffect()
    {
        int calls = 0;
        var provider = new GitHubReleaseProvider(_ =>
        {
            calls++;
            return new(ProcessOutcome.TimedOut, true, null, string.Empty, string.Empty);
        });
        Assert.Throws<ProviderRefusedException>(() => provider.Dispatch(Request()));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ARunLookupThatCannotStartDoesNotEraseTheEarlierDispatch()
    {
        int calls = 0;
        var provider = new GitHubReleaseProvider(_ => ++calls <= 2 ? Success() : Failure("NotStarted", false));
        Assert.Throws<ProviderUncertainException>(() => provider.Dispatch(Request()));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("HTTP 403", true)]
    [InlineData("connection lost", false)]
    public void ACompletedNonzeroGhExitKeepsItsRefusedOrUncertainMeaning(string error, bool refused)
    {
        int calls = 0;
        var provider = new GitHubReleaseProvider(_ => ++calls == 1 ? Success() : new(ProcessOutcome.Exited, true, 1, string.Empty, error));
        if (refused)
        {
            Assert.Throws<ProviderRefusedException>(() => provider.Dispatch(Request()));
        }
        else
        {
            Assert.Throws<ProviderUncertainException>(() => provider.Dispatch(Request()));
        }

        Assert.Equal(2, calls);
    }

    [Fact]
    public void ASilentDispatchUsesTheBoundedRunnerAndRemainsUncertain()
    {
        int calls = 0;
        using var child = new ProcessHarness.Scenario("silent");
        var clock = new WorkerClock();
        var provider = new GitHubReleaseProvider(_ => ++calls == 1 ? Success()
            : BoundedProcess.Run(child.Command, TimeSpan.FromMilliseconds(300), cancellationToken: TestContext.Current.CancellationToken,
                clock: clock, launched: () => child.WhenReady(() => clock.Advance(TimeSpan.FromMilliseconds(300)))));
        ProviderUncertainException uncertain = Assert.Throws<ProviderUncertainException>(() => provider.Dispatch(Request()));
        Assert.Contains("deadline", uncertain.Message, StringComparison.Ordinal);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void GitHubReportsEveryNameTheChecksumFileListsSoAnUnattachedOneIsSeen()
    {
        // FIX-140: 0.9.3's SHA256SUMS listed its companions archive, which the release did not attach.
        const string view = """{"tagName":"v1.0.0","isDraft":true,"url":"https://github.com/Example/widget/releases/tag/v1.0.0","targetCommitish":"main","publishedAt":null,"assets":[{"name":"widget-1.0.0-linux-x64.zip","size":10},{"name":"SHA256SUMS","size":200}]}""";
        string sums = new string('a', 64) + "  widget-1.0.0-linux-x64.zip\n" + new string('b', 64) + " *widget-1.0.0-companions.zip\n" + new string('b', 64) + "  widget-1.0.0-companions.zip\n";
        bool readable = true;
        var provider = new GitHubReleaseProvider(info =>
        {
            Assert.Equal("release", info.ArgumentList[0]);
            if (info.ArgumentList[1] == "view") return new(ProcessOutcome.Exited, true, 0, view, string.Empty);
            Assert.Equal(["release", "download", "v1.0.0", "-R", "Example/widget", "-p", "SHA256SUMS", "-D"], info.ArgumentList.Take(8));
            if (!readable) return new(ProcessOutcome.Exited, true, 1, string.Empty, "HTTP 404");
            File.WriteAllText(Path.Combine(info.ArgumentList[8], "SHA256SUMS"), sums);
            return Success();
        });
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["checksums"] = "SHA256SUMS" };
        ReleaseObservation release = provider.ObserveRelease("Example/widget", "v1.0.0", settings)!;
        Assert.Equal(["widget-1.0.0-linux-x64.zip", "widget-1.0.0-companions.zip"], release.ChecksumNames);
        Assert.Equal(["widget-1.0.0-companions.zip"], Vericairn.Runtime.Release.ReleaseProfile.Unattached(release, "SHA256SUMS"));
        Assert.Equal("sha256:" + new string('a', 64), release.Assets.Single(a => a.Name == "widget-1.0.0-linux-x64.zip").Hash);

        // A checksum file that cannot be read reports no names, never an empty list that would read as complete.
        readable = false;
        Assert.Null(provider.ObserveRelease("Example/widget", "v1.0.0", settings)!.ChecksumNames);
    }

    private static ProcessResult Success() => new(ProcessOutcome.Exited, true, 0, string.Empty, string.Empty);
    private static ProcessResult Failure(string outcome, bool started) => new(Enum.Parse<ProcessOutcome>(outcome), started, null, "partial output", "partial error");
    private static DispatchRequest Request() => new("Example/widget", new Dictionary<string, string>(), new Dictionary<string, string> { ["version"] = "1.0.0" });
}
