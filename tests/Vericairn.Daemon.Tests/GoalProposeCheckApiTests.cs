// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class GoalProposeCheckApiTests
{
    public GoalProposeCheckApiTests() => DaemonTestHome.Ensure();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSdkReadsThePreviewThroughTheMappedApi(bool asynchronous)
    {
        const string route = "/v1/goals/check";
        Assert.True(RequestScope.Covers("POST " + route));
        Assert.Contains(("POST", route), OpenApiDocument.Routes);
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        int records = estate.Load().ById.Count;
        await using ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        var routes = new MemoryRoutes(services);
        ApiRoutes.Map(routes, service, () => Assert.Fail("Checking a proposal cannot shut down the runtime."));
        using var http = new HttpClient(new RouteTransport(routes, services)) { BaseAddress = new Uri("http://fixture.invalid") };
        using var sdk = new VericairnClient(http);
        string by = estate.OperatorId;
        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            title = "Inspect the widget", objective = "Describe the widget.",
            completion = new[] { new { evidence = "The guide.", check = "Read it." } },
            constraints = Array.Empty<string>(), kind = "finite", sponsor = by,
            budget = new { wallMinutes = 60, attemptsPerStep = 3 },
            plan = new { policy = "proposed-by-planner", approval = "sponsor-approves" },
            inputs = Array.Empty<object>(),
        });

        var request = new GoalProposeCheckRequest(by, body);
        GoalProposeCheckResponse report = asynchronous
            ? await sdk.GoalProposeCheckAsync(request, TestContext.Current.CancellationToken) : sdk.GoalProposeCheck(request);

        Assert.True(report.Ok, report.Problem?.Message);
        Assert.Equal("pass", report.Exposure!.Value.GetProperty("verdict").GetString());
        Assert.Empty(report.Steps!);
        Assert.Equal(records, estate.Load().ById.Count);
    }

    private sealed class MemoryRoutes(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;
        public ICollection<EndpointDataSource> DataSources { get; } = [];
        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }

    private sealed class RouteTransport(MemoryRoutes routes, IServiceProvider services) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RouteEndpoint endpoint = Assert.Single(routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>(),
                e => e.RoutePattern.RawText == request.RequestUri!.AbsolutePath && e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(request.Method.Method));
            var context = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
            context.Request.Method = request.Method.Method;
            context.Request.Path = request.RequestUri!.AbsolutePath;
            byte[] input = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            using var body = new MemoryStream(input);
            context.Request.Body = body;
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = input.Length;
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(input.Length > 0));
            using var output = new MemoryStream();
            context.Response.Body = output;
            await endpoint.RequestDelegate!(context);
            return new HttpResponseMessage((HttpStatusCode)context.Response.StatusCode) { Content = new ByteArrayContent(output.ToArray()) };
        }
    }

    private sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;
}
