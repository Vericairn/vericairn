// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubReleaseHostTests
{
    [Fact]
    public void TheDeclaredGitHubHostIsUsedForDispatchAndEveryObservation()
    {
        var hosts = new List<bool>();
        var provider = new GitHubReleaseProvider(info =>
        {
            hosts.Add(info.Environment.TryGetValue("GH_HOST", out string? host) && host == "github.com");
            if (info.ArgumentList[0] == "workflow")
                return new(ProcessOutcome.Exited, true, 0, "https://github.com/example/widget/actions/runs/123", "");
            if (info.ArgumentList[0] == "auth" || info.ArgumentList.Any(arg =>
                arg.Contains("/git/ref/", StringComparison.Ordinal) || arg.Contains("/rulesets", StringComparison.Ordinal)))
                return GitHubReleaseTagTests.ApprovedTagRead(info)!;
            if (info.ArgumentList.Any(arg => arg.Contains("/commits/", StringComparison.Ordinal)))
                return new(ProcessOutcome.Exited, true, 0, GitHubReleaseTagTests.Request().ExpectedCommit!, "");
            return new(ProcessOutcome.Exited, true, 1, "", "HTTP 404");
        });
        DispatchRequest request = GitHubReleaseTagTests.Request();

        _ = provider.ResolveCommit(request.Destination, request.Settings);
        DispatchReceipt receipt = provider.Dispatch(request);
        _ = provider.ObserveDispatch(request);
        _ = provider.ObserveRun(request.Destination, "123");
        _ = provider.ObserveRelease(request.Destination, "v1.0.0", request.Settings);
        _ = provider.ReadAsset(request.Destination, "v1.0.0", "README.txt");

        Assert.Multiple(
            () => Assert.Equal("123", receipt.RunId),
            () => Assert.NotEmpty(hosts),
            () => Assert.All(hosts, pinned => Assert.True(pinned, "The provider call did not select the declared GitHub host.")));
    }

    [Fact]
    public void AHostQualifiedAliasCannotRedirectTheSingleHostProvider()
    {
        int calls = 0;
        var provider = new GitHubReleaseProvider(_ =>
        {
            calls++;
            return new(ProcessOutcome.Exited, true, 1, "", "HTTP 404");
        });

        Assert.Throws<ProviderRefusedException>(() => provider.ObserveRun("elsewhere.invalid/example/widget", "123"));
        Assert.Equal(0, calls);
    }
}
