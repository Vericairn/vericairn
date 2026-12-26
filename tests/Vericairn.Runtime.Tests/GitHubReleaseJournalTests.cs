// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubReleaseJournalTests
{
    [Theory]
    [InlineData(GitHubReleaseProvider.ApiHost, true)]
    [InlineData(GitHubReleaseProvider.AssetHost, false)]
    [InlineData("elsewhere.invalid", false)]
    public void ProviderCredentialsStayOutsideSignedReleaseHistoryAndTheDispatchJournal(string host, bool allowed)
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        const string version = "1.0.0";
        DispatchRequest original = GitHubReleaseTagTests.Request();
        string commit = original.ExpectedCommit!;
        string principal = estate.Estate.OperatorId;
        string queryMarker = Guid.NewGuid().ToString("N");
        int tagReads = 0;
        int redirectedReads = 0;
        int writes = 0;
        var standIn = new GitHubReleaseStandIn(http =>
        {
            if (http.Method == HttpMethod.Post) writes++;
            if (http.RequestUri!.AbsolutePath == "/tag")
            {
                redirectedReads++;
                Assert.True(http.RequestUri.Query.Contains(queryMarker, StringComparison.Ordinal), "The authorized request omitted its redirect query.");
                return GitHubReleaseStandIn.Ok(JsonSerializer.Serialize(new
                {
                    @ref = GitHubReleaseTagTests.Tag,
                    @object = new { type = "commit", sha = commit },
                }));
            }
            if (GitHubReleaseStandIn.Path(http).Contains("/git/ref/", StringComparison.Ordinal) && ++tagReads == 1)
            {
                HttpResponseMessage redirect = GitHubReleaseStandIn.Redirect($"https://{host}/tag?signature={queryMarker}");
                redirect.Content = new StringContent(http.Headers.Authorization!.Parameter!);
                return redirect;
            }
            return GitHubReleaseTagTests.ApprovedTagRead(http);
        });
        estate.Service.Providers.Register(standIn.Provider());
        ReleaseGateSource.Prepare(estate.Service, original.Destination, commit);
        RecordWritten product = RunEstate.Ok(estate.Service.NewRecord(new("product", principal, RunEstate.Json("""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
             "release":{"destination":{"provider":"github-releases","settings":{"repository":"example/widget"}}}}
            """))));
        var submit = new ReleaseSubmitRequest(product.Id, version, original.Destination, principal, GitHubReleaseTagTests.Tag,
            "release.yml", Commit: commit, Expected: product.Hash) { ClientBuild = EstateService.Version };

        ReleaseResponse response = estate.Service.ReleaseSubmit(submit);

        Assert.Multiple(
            () => Assert.Equal(allowed ? "dispatched" : "known-failure", response.Status),
            () => Assert.Equal(allowed ? 1 : 0, writes),
            () => Assert.Equal(allowed ? 1 : 0, redirectedReads),
            () =>
            {
                if (!allowed) Assert.Contains(host, response.Message, StringComparison.Ordinal);
            });
        var session = estate.Service.Session;
        var model = session.Load();
        var operation = model.ById[Assert.IsType<RecordWritten>(response.Operation).Id];
        string history = string.Join("\n", model.Chain(operation).Select(id => model.ById[id].Body.GetRawText()));
        Assert.True(history.Contains(allowed ? "Provider followed HTTP 302" : host, StringComparison.Ordinal),
            "Signed history omitted the redirect evidence or refusal.");

        string live = EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home);
        string journal = Path.Combine(Path.GetDirectoryName(live)!, "release-dispatch.db");
        Assert.True(File.Exists(journal), "The dispatch journal was not written.");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = journal,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString()))
        {
            connection.Open();
            using SqliteCommand count = connection.CreateCommand();
            count.CommandText = "SELECT count(*) FROM release_evidence WHERE kind = 'latest-claim';";
            Assert.Equal(1L, count.ExecuteScalar());
        }

        string retained = history + JsonSerializer.Serialize(response, ProtocolJson.Options)
            + Encoding.UTF8.GetString(File.ReadAllBytes(journal));
        Assert.False(standIn.IncludesLogin(retained), "The stand-in login was retained.");
        Assert.False(retained.Contains(queryMarker, StringComparison.Ordinal), "The signed redirect query was retained.");
    }
}
