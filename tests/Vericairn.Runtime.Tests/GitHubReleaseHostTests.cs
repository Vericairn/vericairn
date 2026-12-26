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
        int calls = 0;
        var host = new GitHubReleaseStandIn(http =>
        {
            calls++;
            Assert.Equal("https", http.RequestUri!.Scheme);
            Assert.Equal(GitHubReleaseProvider.ApiHost, http.RequestUri.IdnHost);
            string path = GitHubReleaseStandIn.Path(http);
            return http.Method == HttpMethod.Post || path.Contains("/git/ref/", StringComparison.Ordinal) ||
                path.Contains("/commits/", StringComparison.Ordinal) || path.Contains("/rulesets", StringComparison.Ordinal)
                ? GitHubReleaseTagTests.ApprovedTagRead(http) : GitHubReleaseStandIn.Missing();
        });
        var provider = host.Provider();
        DispatchRequest request = GitHubReleaseTagTests.Request();

        _ = provider.ResolveCommit(request.Destination, request.Settings);
        DispatchReceipt receipt = provider.Dispatch(request);
        _ = provider.ObserveDispatch(request);
        _ = provider.ObserveRun(request.Destination, "123");
        _ = provider.ObserveRelease(request.Destination, "v1.0.0", request.Settings);
        _ = provider.ReadAsset(request.Destination, "v1.0.0", "README.txt");

        Assert.Equal("123", receipt.RunId);
        Assert.True(calls > 0);
        Assert.Equal(calls, host.LoginReads);
    }

    [Theory]
    [InlineData(null, true, true, false)]
    [InlineData("[]", true, false, false)]
    [InlineData("[]", false, true, false)]
    [InlineData("[", true, true, false)]
    [InlineData("""[{"tag_name":"","draft":true}]""", true, true, false)]
    [InlineData("""[{"tag_name":"v1.0.0","draft":true,"assets":[{"name":"unreadable"}]}]""", true, false, true)]
    [InlineData("""[{"tag_name":"v1.0.0","draft":true},{"tag_name":"v1.0.0","draft":true}]""", true, true, false)]
    public void DraftAbsenceRequiresACompleteExactList(string? listing, bool push, bool refused, bool present)
    {
        var provider = new GitHubReleaseStandIn(http =>
        {
            Assert.Equal(HttpMethod.Get, http.Method);
            string path = GitHubReleaseStandIn.Path(http);
            if (path == "repos/example/widget")
                return GitHubReleaseStandIn.Ok($$$"""{"full_name":"Example/widget","permissions":{"push":{{{(push ? "true" : "false")}}}}}""");
            Assert.True(push);
            Assert.Equal("repos/example/widget/releases?per_page=100", path);
            return listing is null ? GitHubReleaseStandIn.Missing() : GitHubReleaseStandIn.Ok(listing);
        }).Provider();
        if (refused)
            Assert.Throws<ProviderRefusedException>(() => provider.ObserveReleasePresence("example/widget", "v1.0.0", new Dictionary<string, string>()));
        else
            Assert.Equal(present, provider.ObserveReleasePresence("example/widget", "v1.0.0", new Dictionary<string, string>())?.Draft == true);
    }

    [Theory]
    [InlineData(true, "Example/widget", "untagged-x250", true)]
    [InlineData(true, "example/widget", "v1.0.0", true)]
    [InlineData(true, "example/other", "untagged-x250", false)]
    [InlineData(true, "example/widget", "untagged-x-250", false)]
    [InlineData(false, "example/widget", "v1.0.0", true)]
    [InlineData(false, "example/widget", "untagged-x250", false)]
    public void ReleaseReadersKeepOnlyValidAddressesForTheSameRepository(bool draft, string addressRepository, string suffix, bool expected)
    {
        const string repository = "example/widget";
        const string tag = "v1.0.0";
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        string address = $"https://github.com/{addressRepository}/releases/tag/{suffix}";
        string release = System.Text.Json.JsonSerializer.Serialize(new { tag_name = tag, draft, html_url = address, target_commitish = commit });
        var provider = new GitHubReleaseStandIn(http =>
        {
            Assert.Equal(HttpMethod.Get, http.Method);
            return GitHubReleaseStandIn.Path(http) switch
            {
                $"repos/{repository}" => GitHubReleaseStandIn.Ok("""{"full_name":"example/widget","permissions":{"push":true}}"""),
                $"repos/{repository}/releases/tags/{tag}" when !draft => GitHubReleaseStandIn.Ok(release),
                $"repos/{repository}/releases?per_page=100" => GitHubReleaseStandIn.Ok($"[{release}]"),
                $"repos/{repository}/git/ref/tags/{tag}" => GitHubReleaseStandIn.Ok(
                    $$$"""{"ref":"refs/tags/{{{tag}}}","object":{"type":"commit","sha":"{{{commit}}}"}}"""),
                _ => GitHubReleaseStandIn.Missing(),
            };
        }).Provider();
        Dictionary<string, string> settings = new(StringComparer.Ordinal);
        string? valid = expected ? address : null;

        Assert.Equal(valid, Assert.IsType<ReleaseObservation>(provider.ObserveRelease(repository, tag, settings)).Url);
        Assert.Equal(valid, Assert.IsType<ReleaseObservation>(provider.ObserveReleasePresence(repository, tag, settings)).Url);
    }

    [Fact]
    public void AHostQualifiedAliasCannotRedirectTheSingleHostProvider()
    {
        int calls = 0;
        var host = new GitHubReleaseStandIn(_ =>
        {
            calls++;
            return GitHubReleaseStandIn.Missing();
        });
        var provider = host.Provider();

        Assert.Throws<ProviderRefusedException>(() => provider.ObserveRun("elsewhere.invalid/example/widget", "123"));
        Assert.Equal(0, calls);
        Assert.Equal(0, host.LoginReads);
    }
}
