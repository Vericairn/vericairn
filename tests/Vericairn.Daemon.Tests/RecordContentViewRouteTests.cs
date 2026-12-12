// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RecordContentViewRouteTests
{
    [Theory]
    [InlineData("/v1/status")]
    [InlineData("/v1/progress")]
    [InlineData("/v1/attention")]
    public async Task AnAbortedRequestLeavesNoContentFindings(string path)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        using var services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        RouteEndpoint endpoint = Route(service, services, path);
        using var stop = new CancellationTokenSource();
        using var body = new MemoryStream();
        DefaultHttpContext context = Context(endpoint, services, path, body, stop.Token);
        var loaded = TestTiming.Signal();
        var resume = TestTiming.Signal();
        service.Session.Loaded = _ =>
        {
            service.Session.Loaded = null;
            loaded.TrySetResult();
            Assert.True(resume.Task.Wait(TestTiming.HangTimeout), "The held request was never released.");
        };

        Task response = Task.Run(() => endpoint.RequestDelegate!(context), TestContext.Current.CancellationToken);
        try
        {
            await loaded.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            stop.Cancel();
        }
        finally
        {
            resume.TrySetResult();
        }

        try
        {
            await response.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        int records = EstateLoader.EnumerateRecordFiles(estate.Root).Count;
        Assert.Equal(records, service.Session.ScannedRecordContents);
        Assert.Equal(0, StoredFindings(service));

        using var success = new MemoryStream();
        await endpoint.RequestDelegate!(Context(endpoint, services, path, success, TestContext.Current.CancellationToken));
        Assert.True(success.Length > 0);
        Assert.Equal(2 * records, service.Session.ScannedRecordContents);
        Assert.Equal(records, StoredFindings(service));
    }

    [Fact]
    public async Task AFaultInTheResponseBodyDiscardsTheViewFindings()
    {
        const string path = "/v1/progress";
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        using var services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        RouteEndpoint endpoint = Route(service, services, path);
        using var body = new BrokenResponse();
        DefaultHttpContext context = Context(endpoint, services, path, body, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(() => endpoint.RequestDelegate!(context));

        Assert.True(service.Session.ScannedRecordContents > 0);
        Assert.Equal(0, StoredFindings(service));
    }

    private static RouteEndpoint Route(EstateService service, IServiceProvider services, string path)
    {
        var routes = new RouteBuilder(services);
        ApiRoutes.Map(routes, service, () => Assert.Fail("A view cannot shut down the runtime."));
        return Assert.Single(routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == path);
    }

    private static DefaultHttpContext Context(RouteEndpoint endpoint, IServiceProvider services, string path, Stream body, CancellationToken token)
    {
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
        context.Request.Method = "GET";
        context.Request.Path = path;
        context.Response.Body = body;
        context.SetEndpoint(endpoint);
        return context;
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

    private sealed class RouteBuilder(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;
        public ICollection<EndpointDataSource> DataSources { get; } = [];
        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }

    private sealed class BrokenResponse : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("The response body became unavailable."));
    }
}
