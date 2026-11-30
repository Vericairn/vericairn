// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Runtime.Tests;

public sealed class GoalStepProtocolTests
{
    [Fact]
    public async Task APreviewUsesItsOwnRouteEvenWhenAnOlderDaemonRefusesIt()
    {
        Assert.Contains(("POST", "/v1/goals/{id}/step/check"), OpenApiDocument.Routes);
        using var handler = new OlderDaemon();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var client = new VericairnClient(http);
        var preview = new GoalStepRequest("principal") { Check = true };

        Assert.Contains("HTTP 404", Assert.Throws<ClientRefusedException>(() => client.GoalStep("goal", preview)).Message, StringComparison.Ordinal);
        ClientRefusedException refusal = await Assert.ThrowsAsync<ClientRefusedException>(() =>
            client.GoalStepAsync("goal", preview, TestContext.Current.CancellationToken));
        Assert.Contains("HTTP 404", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(2, handler.Previews);
    }

    [Fact]
    public async Task ACheckedBasisRoundTripsToTheExistingStepRoute()
    {
        using var http = new HttpClient(new BasisDaemon()) { BaseAddress = new Uri("http://fixture.invalid") };
        using var client = new VericairnClient(http);
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        GoalStepResponse check = await client.GoalStepAsync("goal", new GoalStepRequest("principal") { Check = true }, cancellation);

        Assert.Equal("target-commit", check.Basis?.TargetHead);
        GoalStepResponse action = await client.GoalStepAsync("goal", new GoalStepRequest("principal") { Basis = check.Basis }, cancellation);
        Assert.Equal("operation.step-basis-changed", action.Problem?.Code);
        Assert.Equal(["target head"], action.ChangedDependencies);
    }

    private sealed class BasisDaemon : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/health")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new HealthResponse(ApiVersion.Current, "0.9.5", "estate", ".", "sample", 3, "2026-11-26T00:00:00Z", 1), options: ProtocolJson.Options),
                };
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            GoalStepRequest body = Assert.IsType<GoalStepRequest>(await request.Content!.ReadFromJsonAsync<GoalStepRequest>(ProtocolJson.Options, cancellationToken));
            var basis = new GoalStepBasis("roster-hash", new Dictionary<string, string> { ["grant"] = "grant-hash" }, new Dictionary<string, string>(), "target-commit", "config-hash");
            GoalStepResponse response;
            if (path == "/v1/goals/goal/step/check")
            {
                Assert.True(body.Check);
                response = new GoalStepResponse("goal", "check", "Pass", true) { Basis = basis };
            }
            else
            {
                Assert.Equal("/v1/goals/goal/step", path);
                Assert.False(body.Check);
                Assert.Equal(basis.TargetHead, body.Basis?.TargetHead);
                Assert.Equal("grant-hash", body.Basis?.Grants["grant"]);
                response = new GoalStepResponse("goal", "none", "The target head changed.", false, Problem: new("operation.step-basis-changed", "The target head changed.", []))
                {
                    ChangedDependencies = ["target head"],
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response, options: ProtocolJson.Options) };
        }
    }

    private sealed class OlderDaemon : HttpMessageHandler
    {
        public int Previews { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/health")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new HealthResponse(ApiVersion.Current, "0.9.4", "estate", ".", "sample", 3, "2026-11-26T00:00:00Z", 1), options: ProtocolJson.Options),
                };
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/goals/goal/step/check", path);
            GoalStepRequest? body = await request.Content!.ReadFromJsonAsync<GoalStepRequest>(ProtocolJson.Options, cancellationToken);
            Assert.True(body?.Check);
            Previews++;
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
        }
    }
}
