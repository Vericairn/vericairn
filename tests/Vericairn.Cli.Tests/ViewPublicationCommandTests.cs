// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ViewPublicationCommandTests
{
    [Theory]
    [InlineData("progress", "/v1/communication", 2)]
    [InlineData("progress", "/v1/asks", 124)]
    [InlineData("status", "/v1/observers", 130)]
    public void RefusedPresentationRequestLeavesNoCachedFindings(string command, string refused, int exitCode)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        using var transport = new SeparateRequests(service, estate.OperatorId) { Refused = refused };
        using var http = new HttpClient(transport) { BaseAddress = new Uri("http://vericairn/") };
        using var client = new VericairnClient(http);
        string[] args = ["--estate", estate.Root, "--recipient", estate.OperatorId, command];

        CliHarness.Outcome failure = CliHarness.RunWithApi(client, null, args);

        Assert.Equal(exitCode, failure.Code);
        Assert.Equal(0, StoredFindings(service));
        Assert.Empty(failure.Out);

        transport.Refused = null;
        CliHarness.Outcome success = CliHarness.RunWithApi(client, null, args);
        Assert.True(success.Code == 0, success.Err);
        Assert.NotEmpty(success.Out);
        Assert.True(StoredFindings(service) > 0);
    }

    private static long StoredFindings(EstateService service)
    {
        using var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Session.Live.Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        database.Open();
        using SqliteCommand command = database.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE name = 'record_content_checks';";
        if ((long)command.ExecuteScalar()! == 0) return 0;
        command.CommandText = "SELECT count(*) FROM record_content_checks;";
        return (long)command.ExecuteScalar()!;
    }

    // These are separate server operations using the actual service, with no embedded command scope.
    private sealed class SeparateRequests(EstateService service, string recipient) : HttpMessageHandler
    {
        internal string? Refused { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == Refused)
            {
                return path switch
                {
                    "/v1/communication" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = JsonContent.Create(new Problem("refused", "A protected path refused communication.", []), options: ProtocolJson.Options),
                    }),
                    "/v1/observers" => Task.FromException<HttpResponseMessage>(new ClientCancelledException(false, new CancellationToken(true))),
                    _ => Task.FromException<HttpResponseMessage>(new ClientTimeoutException(false)),
                };
            }

            object result = path switch
            {
                "/v1/health" => service.Health(),
                "/v1/communication" => service.Communication(recipient),
                "/v1/progress" => service.Progress(),
                "/v1/status" => service.Status(),
                "/v1/attention" => service.AttentionGet(recipient),
                "/v1/observers" => service.Observers(),
                "/v1/asks" => service.Asks(recipient),
                "/v1/operator/requests" => service.OperatorRequests(recipient),
                _ => throw new InvalidOperationException("Unexpected request " + path),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result, options: ProtocolJson.Options) });
        }
    }
}
