// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Text;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

internal sealed class GitHubReleaseStandIn(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    private readonly string login = string.Concat("fixture", "-", Guid.NewGuid().ToString("N"));

    public int LoginReads { get; private set; }

    public bool IncludesLogin(string text) => text.Contains(login, StringComparison.Ordinal);

    public GitHubReleaseProvider Provider(Func<ProcessStartInfo, ProcessResult>? readLogin = null)
        => new(readLogin ?? ReadLogin, this);

    private ProcessResult ReadLogin(ProcessStartInfo info)
    {
        Assert.Equal("gh", info.FileName);
        Assert.True(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.Equal(["auth", "token", "--hostname", "github.com"], info.ArgumentList);
        Assert.Equal("1", info.Environment["GH_PROMPT_DISABLED"]);
        Assert.DoesNotContain(info.Environment.Keys, key => key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase));
        LoginReads++;
        return new(ProcessOutcome.Exited, true, 0, login + "\n", string.Empty);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        if (uri.IdnHost == GitHubReleaseProvider.ApiHost)
        {
            Assert.True(request.Headers.Authorization is { Scheme: "Bearer" } authorization &&
                StringComparer.Ordinal.Equals(authorization.Parameter, login), "The API request did not carry its stand-in login.");
        }
        else
        {
            Assert.True(request.Headers.Authorization is null, "The API login was passed to a download host.");
        }
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8),
    };

    public static HttpResponseMessage Missing() => new(HttpStatusCode.NotFound);

    public static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
    };

    public static string Path(HttpRequestMessage request) => request.RequestUri!.PathAndQuery.TrimStart('/');
}
