// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json;
using System.Xml.Linq;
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

    [Fact]
    [Trait("Journey", "D07-A")]
    public void OpenApiDescribesTheOptionalStandingProposalNeeds()
    {
        using JsonDocument api = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement root = api.RootElement;
        JsonElement operation = root.GetProperty("paths").GetProperty("/v1/goals/check").GetProperty("post");
        Assert.Contains("declared needs", operation.GetProperty("summary").GetString());
        Assert.Contains("the runtime's current time and local routing", operation.GetProperty("summary").GetString());
        JsonElement response = operation
            .GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema");
        Assert.Equal("#/components/schemas/GoalProposeCheckResponse", response.GetProperty("$ref").GetString());

        JsonElement schemas = root.GetProperty("components").GetProperty("schemas");
        JsonElement preview = schemas.GetProperty(nameof(GoalProposeCheckResponse));
        JsonElement needs = preview.GetProperty("properties").GetProperty("needs");
        Assert.Equal("array", needs.GetProperty("type").GetString());
        Assert.DoesNotContain(preview.GetProperty("required").EnumerateArray(), field => field.GetString() == "needs");
        Assert.Equal("#/components/schemas/StandingProposalNeed", needs.GetProperty("items").GetProperty("$ref").GetString());

        JsonElement row = schemas.GetProperty(nameof(StandingProposalNeed));
        Assert.Equal("object", row.GetProperty("type").GetString());
        Assert.Equal("effect", Assert.Single(row.GetProperty("required").EnumerateArray()).GetString());
        foreach (string field in new[] { "effect", "grant", "availability", "operatorRequest" })
            Assert.Equal("string", row.GetProperty("properties").GetProperty(field).GetProperty("type").GetString());
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void OpenApiDistinguishesOccurrenceTimeFromCurrentGrantAvailability()
    {
        using JsonDocument api = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement due = api.RootElement.GetProperty("paths").GetProperty("/v1/goals/{id}/due").GetProperty("get");
        string summary = due.GetProperty("summary").GetString()!;

        Assert.Contains("asOf parameter sets the UTC time for occurrence evaluation", summary);
        Assert.Contains("From 0.9.7, a proposed standing agent also shows its declared needs.", summary);
        Assert.Contains("the runtime's current time and local routing", summary);
        Assert.DoesNotContain("same on every machine", summary);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void SdkContractDistinguishesOccurrenceTimeFromCurrentGrantAvailability()
    {
        string xmlPath = Path.ChangeExtension(typeof(GoalDueResponse).Assembly.Location, ".xml");
        XDocument docs = XDocument.Load(xmlPath);
        XElement contract = Assert.Single(docs.Descendants("member"),
            member => (string?)member.Attribute("name") == $"T:{typeof(GoalDueResponse).FullName}");
        string summary = string.Join(' ', contract.Element("summary")!.Value
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("asOf parameter sets the UTC time for occurrence evaluation", summary);
        Assert.Contains("From 0.9.7, a proposed standing agent also shows its declared needs.", summary);
        Assert.Contains("the runtime's current time and local routing", summary);
        Assert.DoesNotContain("same on every machine", summary);
    }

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
