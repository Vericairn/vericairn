// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text;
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
        var provider = new GitHubReleaseStandIn(http =>
        {
            Assert.Equal($"repos/Example/widget/commits/{Uri.EscapeDataString(reference)}", GitHubReleaseStandIn.Path(http));
            return GitHubReleaseStandIn.Ok($$"""{"sha":"{{commit}}"}""");
        }).Provider();
        Assert.Equal(commit, provider.ResolveCommit("Example/widget", new Dictionary<string, string> { ["ref"] = reference }));
    }

    [Theory]
    [InlineData("Example/Widget")]
    [InlineData("github.com/Example/Widget")]
    [InlineData("GITHUB.COM/EXAMPLE/WIDGET")]
    [InlineData("www.github.com/Example/Widget")]
    [InlineData("WWW.GitHub.com/Example/Widget")]
    [InlineData("api.github.com/Example/Widget")]
    [InlineData("https://github.com/Example/Widget")]
    [InlineData("https://github.com/Example/Widget.git")]
    [InlineData("https://github.com/Example/Widget/")]
    [InlineData("https://github.com/Example/Widget.git/")]
    [InlineData("https://github.com//Example/Widget")]
    [InlineData("https://GitHub.com/Example/Widget")]
    [InlineData("https://www.github.com/Example/Widget.git")]
    [InlineData("https://github.com:443/Example/Widget")]
    [InlineData("https://fixture@github.com/Example/Widget.git")]
    [InlineData("https://github.com/Example/Widget?tab=readme-ov-file#readme")]
    [InlineData("https://github.com/Example%2FWid%67et")]
    [InlineData("http://github.com/Example/Widget")]
    [InlineData("git+https://github.com/Example/Widget.git")]
    [InlineData("git://github.com/Example/Widget.git")]
    [InlineData("ssh://git@github.com/Example/Widget.git")]
    [InlineData("ssh://git@ssh.github.com:443/Example/Widget.git")]
    [InlineData("git+ssh://git@github.com/Example/Widget.git")]
    [InlineData("git@github.com:Example/Widget.git")]
    [InlineData("git@github.com:/Example/Widget")]
    public void GitHubVerificationUsesTheReportedWorkflowAndRepository(string repository)
    {
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        var provider = new GitHubReleaseStandIn(http =>
        {
            Assert.Equal("api.github.com", http.RequestUri!.Host);
            Assert.Equal("repos/example/widget/actions/runs/42", GitHubReleaseStandIn.Path(http));
            return GitHubReleaseStandIn.Ok($$"""
                {"id":42,"status":"completed","conclusion":"success","head_sha":"{{commit}}","html_url":"https://github.com/Example/Other/actions/runs/42","workflow_id":98}
                """);
        }).Provider();

        var verification = Checks.VerificationOfRun(provider.ObserveVerificationRun(repository, "42")!, "declared-workflow.yml");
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

    // Only a URL drops a .git suffix. The GitHub CLI sends the name in the other forms as written.
    [Theory]
    [InlineData("Example/Widget.git")]
    [InlineData("github.com/Example/Widget.git")]
    [InlineData("www.github.com/Example/Widget.git")]
    public void GitHubVerificationReadsANameOutsideAUrlAsWritten(string repository)
    {
        string? read = null;
        var provider = new GitHubReleaseStandIn(http =>
        {
            read = GitHubReleaseStandIn.Path(http);
            return GitHubReleaseStandIn.Missing();
        }).Provider();

        Assert.Null(provider.ObserveVerificationRun(repository, "42"));
        Assert.Equal("repos/example/widget.git/actions/runs/42", read);
    }

    [Theory]
    [InlineData("example.com/Example/Widget")]
    [InlineData("https://example.com/Example/Widget")]
    [InlineData("ssh://git@example.com/Example/Widget.git")]
    [InlineData("git@example.com:Example/Widget.git")]
    [InlineData("tenant.ghe.com/Example/Widget")]
    [InlineData("notgithub.com/Example/Widget")]
    [InlineData("https://github.com.example.com/Example/Widget")]
    [InlineData("https://github.com@example.com/Example/Widget")]
    [InlineData("https://example.com?@github.com/Example/Widget")]
    [InlineData("https://example.com\\@github.com/Example/Widget")]
    [InlineData("garage.github.com/Example/Widget")]
    [InlineData("https://www.garage.github.com/Example/Widget")]
    public void GitHubVerificationRefusesAnotherHostBeforeReading(string repository)
    {
        AssertRefusedBeforeReading(repository);
    }

    [Theory]
    [InlineData("Example/Widget/")]
    [InlineData("github.com/Example/Widget/")]
    [InlineData("https://github.com/Example")]
    [InlineData("https://github.com/Example//Widget")]
    [InlineData("https://github.com/Example/Widget/actions/runs/42")]
    [InlineData("https://github.com/Example/..")]
    [InlineData("HTTPS://github.com/Example/Widget")]
    [InlineData("ftp://github.com/Example/Widget")]
    [InlineData("https:/github.com/Example/Widget")]
    [InlineData("git@github.com/Example/Widget")]
    public void GitHubVerificationRefusesAFormTheGitHubCliRefuses(string repository)
    {
        AssertRefusedBeforeReading(repository);
    }

    private static void AssertRefusedBeforeReading(string repository)
    {
        var provider = new GitHubReleaseStandIn(_ => throw new InvalidOperationException("Unexpected provider request.")).Provider();

        Assert.Throws<ProviderRefusedException>(() => provider.ObserveVerificationRun(repository, "42"));
    }

    [Fact]
    public void GitHubRefusesAReportForADifferentRunId()
    {
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        var provider = new GitHubReleaseStandIn(http =>
        {
            Assert.Equal("repos/example/widget/actions/runs/42", GitHubReleaseStandIn.Path(http));
            return GitHubReleaseStandIn.Ok($$"""
                {"id":43,"status":"completed","conclusion":"success","head_sha":"{{commit}}","html_url":"https://github.com/Example/Widget/actions/runs/42","workflow_id":98}
                """);
        }).Provider();

        Assert.Null(provider.ObserveVerificationRun("Example/Widget", "42"));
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
    [InlineData("NotStarted")]
    [InlineData("TimedOut")]
    [InlineData("Canceled")]
    [InlineData("OutputLimitExceeded")]
    [InlineData("Failed")]
    public void AFailedLoginHasNoReleaseEffect(string outcome)
    {
        int calls = 0;
        var provider = new GitHubReleaseStandIn(_ =>
        {
            calls++;
            return GitHubReleaseStandIn.Missing();
        }).Provider(_ => Failure(outcome, outcome != "NotStarted"));
        Assert.Throws<ProviderRefusedException>(() => provider.Dispatch(Request()));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("https://github.com/Example/widget/actions/runs/123", "123")]
    [InlineData("", null)]
    [InlineData("https://github.com/Example/other/actions/runs/123", null)]
    public void GitHubUsesTheDirectDispatchReceiptAndNeverGuessesARun(string output, string? expected)
    {
        int calls = 0;
        var provider = new GitHubReleaseStandIn(http =>
        {
            if (http.Method == HttpMethod.Get) return GitHubReleaseTagTests.ApprovedTagRead(http);
            calls++;
            _ = GitHubReleaseTagTests.ApprovedTagRead(http); // Verify the unchanged workflow path, full ref and input.
            return output.Length == 0 ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : GitHubReleaseStandIn.Ok($$"""{"workflow_run_id":123,"html_url":"{{output}}"}""");
        }).Provider();

        Assert.Equal(expected, provider.Dispatch(Request()).RunId);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("HTTP error")]
    [InlineData("transport error")]
    [InlineData("deadline")]
    [InlineData("redirect")]
    public void AfterHandoffDispatchErrorsAreUncertainAndNeverSendAnotherRequest(string failure)
    {
        int calls = 0;
        int handedOff = 0;
        string marker = Guid.NewGuid().ToString("N");
        var provider = new GitHubReleaseStandIn(http =>
        {
            if (http.Method == HttpMethod.Get) return GitHubReleaseTagTests.ApprovedTagRead(http);
            calls++;
            Assert.Equal(1, handedOff);
            return failure switch
            {
                "HTTP error" => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(marker) },
                "transport error" => throw new HttpRequestException(marker),
                "deadline" => throw new OperationCanceledException(marker),
                _ => GitHubReleaseStandIn.Redirect($"https://elsewhere.invalid/dispatch?signature={marker}"),
            };
        }).Provider();
        ProviderUncertainException refusal = Assert.Throws<ProviderUncertainException>(() => provider.Dispatch(Request(), () => handedOff++));
        Assert.False(refusal.ToString().Contains(marker, StringComparison.Ordinal), "A dispatch refusal leaked unsanitized transport evidence.");
        if (failure == "redirect") Assert.Contains("elsewhere.invalid", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(1, calls);
        Assert.Equal(1, handedOff);
    }

    [Fact]
    public void GitHubReportsEveryNameTheChecksumFileListsSoAnUnattachedOneIsSeen()
    {
        // FIX-140: 0.9.3's SHA256SUMS listed its companions archive, which the release did not attach.
        string hash = "sha256:" + new string('a', 64);
        string sums = hash[7..] + "  widget-1.0.0-linux-x64.zip\n" + new string('b', 64) + " *widget-1.0.0-companions.zip\n";
        string view = $$"""
            {"id":1,"tag_name":"v1.0.0","draft":true,"html_url":"https://github.com/Example/widget/releases/tag/v1.0.0",
             "target_commitish":"main","published_at":null,"assets":[
             {"id":2,"name":"widget-1.0.0-linux-x64.zip","size":10,"digest":"{{hash}}","state":"uploaded"},
             {"id":3,"name":"SHA256SUMS","size":{{Encoding.UTF8.GetByteCount(sums)}},"state":"uploaded"}]}
            """;
        bool readable = true;
        var provider = new GitHubReleaseStandIn(http => GitHubReleaseStandIn.Path(http) switch
        {
            "repos/Example/widget/releases/tags/v1.0.0" => GitHubReleaseStandIn.Ok(view),
            "repos/Example/widget/releases/assets/3" when readable => GitHubReleaseStandIn.Ok(sums),
            _ => GitHubReleaseStandIn.Missing(),
        }).Provider();
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["checksums"] = "SHA256SUMS" };
        ReleaseObservation release = provider.ObserveRelease("Example/widget", "v1.0.0", settings)!;
        Assert.Equal(["widget-1.0.0-linux-x64.zip", "widget-1.0.0-companions.zip"], release.ChecksumNames);
        Assert.Equal(["widget-1.0.0-companions.zip"], Vericairn.Runtime.Release.ReleaseProfile.Unattached(release, "SHA256SUMS"));
        Assert.Equal("sha256:" + new string('a', 64), release.Assets.Single(a => a.Name == "widget-1.0.0-linux-x64.zip").Hash);

        // A checksum file that cannot be read reports no names, never an empty list that would read as complete.
        readable = false;
        Assert.Null(provider.ObserveRelease("Example/widget", "v1.0.0", settings)!.ChecksumNames);
    }

    private static ProcessResult Failure(string outcome, bool started) => new(Enum.Parse<ProcessOutcome>(outcome), started, null, "partial output", "partial error");
    private static DispatchRequest Request() => GitHubReleaseTagTests.Request();
}
