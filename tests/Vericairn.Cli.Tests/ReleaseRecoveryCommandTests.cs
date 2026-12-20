// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ReleaseRecoveryCommandTests
{
    private const string Version = "0.9.7";
    private static readonly string RequestHash = "sha256:" + new string('a', 64);

    [Theory]
    [InlineData("submit", "--ref", "protected refs/tags/<name>")]
    [InlineData("submit", "--reconciliation", "verified non-dispatch")]
    [InlineData("observe", "--resume", "once on the dispatching runtime")]
    [InlineData("observe", "--withdrawal", "deletion intent's authority")]
    public void ReleaseOptionHelpDescribesItsDispatchOrRecoveryChecks(string action, string option, string expected)
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command release = Assert.Single(root.Subcommands, command => command.Name == "release");
        Command route = Assert.Single(release.Subcommands, command => command.Name == action);
        Option setting = Assert.Single(route.Options, candidate => candidate.Name == option);
        Assert.Contains(expected, setting.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewAndResumeSendDifferentIntentAndShowTheRuntimeDecision()
    {
        using var estate = new TestEstate(3);
        string stop = Ulid.NewUlid().Value;
        string approval = Ulid.NewUlid().Value;
        using var handler = new RecoveryTransport(estate.OperatorId, stop, approval);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var api = new VericairnClient(http);
        string[] command = ["--estate", estate.Root, "release", "observe", "--version", Version, "--by", estate.OperatorId];

        CliHarness.Outcome preview = CliHarness.RunWithApi(api, null, [.. command, "--check"]);
        Assert.Equal(0, preview.Code);
        Assert.Contains("Pinned release workflow", preview.Out, StringComparison.Ordinal);
        Assert.Contains($"operator done {approval} --expected {RequestHash}", preview.Out, StringComparison.Ordinal);
        Assert.True(Assert.Single(handler.Requests).PreviewRecovery);
        Assert.Null(handler.Requests[0].Resume);

        CliHarness.Outcome resumed = CliHarness.RunWithApi(api, null, ["--json", .. command, "--resume", stop]);
        Assert.Equal(0, resumed.Code);
        Assert.Equal("claimed", resumed.Json.GetProperty("recovery").GetProperty("evidence").GetString());
        Assert.Equal(stop, handler.Requests[1].Resume);
        Assert.False(handler.Requests[1].PreviewRecovery);
        Assert.Null(handler.Requests[1].Cancel);

        CliHarness.Outcome reconciled = CliHarness.RunWithApi(api, null, [.. command, "--reconcile"]);
        Assert.Equal(0, reconciled.Code);
        Assert.Contains("--reconcile", reconciled.Out, StringComparison.Ordinal);
        Assert.True(handler.Requests[2].Reconcile);
        Assert.Null(handler.Requests[2].Resume);
    }

    [Fact]
    public void ReconciliationGuidanceKeepsBothSelectorsWhenAProductVersionHasSeveralOperations()
    {
        using var estate = new TestEstate(3);
        string product = Ulid.NewUlid().Value;
        string stop = Ulid.NewUlid().Value;
        const string provider = "fixture-releases";
        const string destination = "example/widget";
        using var handler = new RecoveryTransport(estate.OperatorId, stop, Ulid.NewUlid().Value)
        {
            PendingOperations =
            [
                new(product, provider, destination, stop),
                new(product, provider, "example/other-widget", Ulid.NewUlid().Value),
                new(product, "other-releases", destination, Ulid.NewUlid().Value),
            ],
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var api = new VericairnClient(http);
        string[] command = ["--estate", estate.Root, "release", "observe", "--version", Version, "--by", estate.OperatorId,
            "--product", product, "--check"];

        CliHarness.Outcome ambiguous = CliHarness.RunWithApi(api, null, command);
        Assert.Equal(2, ambiguous.Code);
        Assert.Contains("Several release operations", ambiguous.Err, StringComparison.Ordinal);

        CliHarness.Outcome selected = CliHarness.RunWithApi(api, null, [.. command, "--provider", provider, "--repository", destination]);
        Assert.Equal(0, selected.Code);
        Assert.Contains($"Held operation {stop}", selected.Out, StringComparison.Ordinal);
        Assert.Contains($"--provider {provider}", selected.Out, StringComparison.Ordinal);
        Assert.Contains($"--repository {destination}", selected.Out, StringComparison.Ordinal);
        Assert.Contains("--reconcile", selected.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewWithUnavailableRenderingDoesNotSuggestApproval()
    {
        using var estate = new TestEstate(3);
        string stop = Ulid.NewUlid().Value;
        using var handler = new RecoveryTransport(estate.OperatorId, stop, Ulid.NewUlid().Value) { RenderingAvailable = false };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://fixture.invalid") };
        using var api = new VericairnClient(http);

        CliHarness.Outcome preview = CliHarness.RunWithApi(api, null,
            "--estate", estate.Root, "release", "observe", "--version", Version, "--by", estate.OperatorId, "--check");

        Assert.Equal(2, preview.Code);
        Assert.Contains("complete exact approval could not be rendered", preview.Err, StringComparison.Ordinal);
        Assert.Contains($"Held operation {stop}", preview.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", preview.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--check", null)]
    [InlineData("--reconcile", null)]
    [InlineData("--cancel", "reconciled")]
    [InlineData("--withdrawal", "another-operation")]
    [InlineData("--qualified", "osx-arm64")]
    [InlineData("--limitation", "unverified")]
    [InlineData("--signing", "signed")]
    public void ResumeCannotBeCombinedWithAnotherReleaseAction(string option, string? value)
    {
        RootCommand cli = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        string[] conflicting = value is null ? [option] : [option, value];
        ParseResult parsed = cli.Parse(["release", "observe", "--version", Version, "--by", Ulid.NewUlid().Value, "--resume", Ulid.NewUlid().Value, .. conflicting]);
        Assert.Contains(parsed.Errors, error => error.Message.StartsWith("Use ", StringComparison.Ordinal)
            && error.Message.Contains("--resume", StringComparison.Ordinal));
    }

    private sealed class RecoveryTransport(string actor, string stop, string approval) : HttpMessageHandler
    {
        public List<ReleaseObserveRequest> Requests { get; } = [];
        public bool RenderingAvailable { get; init; } = true;
        public PendingOperation[] PendingOperations { get; init; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object value = request.RequestUri!.AbsolutePath switch
            {
                "/v1/health" => new HealthResponse(ApiVersion.Current, Version, actor, "fixture", "repository-synced", 3, "now", 1),
                "/v1/presence/prompts" => new PresencePromptsResponse([], 0, new("unavailable", "No presence stream in this fixture.", [])),
                "/v1/releases/observe" => Observe(Assert.IsType<ReleaseObserveRequest>(
                    await request.Content!.ReadFromJsonAsync<ReleaseObserveRequest>(ProtocolJson.Options, cancellationToken))),
                _ => throw new InvalidOperationException("Unexpected request " + request.RequestUri.AbsolutePath),
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: ProtocolJson.Options) };
        }

        private ReleaseResponse Observe(ReleaseObserveRequest request)
        {
            Requests.Add(request);
            if (PendingOperations.Length > 0)
            {
                PendingOperation[] matching = [.. PendingOperations.Where(operation => operation.Product == request.Product
                    && (request.Provider is null || operation.Provider == request.Provider)
                    && (request.Repository is null || operation.Destination == request.Repository))];
                if (matching.Length != 1)
                {
                    const string message = "Several release operations match. Name the provider and destination.";
                    return new("release " + request.Version, "unknown", message, false, Problem: new("not-found", message, []));
                }

                PendingOperation selected = matching[0];
                return new($"{selected.Provider}:{selected.Destination}:v{request.Version}", "held", "Reconcile the original identity.", true)
                {
                    Recovery = new(selected.Stop, approval, "possible-dispatch", "reconcile"),
                };
            }

            if (request.Reconcile)
                return new("fixture:widget:v" + Version, "uncertain", "Reconcile the original identity.", true)
                {
                    Recovery = new(stop, approval, "possible-dispatch", "reconcile"),
                };
            const string renderingProblem = "The complete exact approval could not be rendered from its retained evidence.";
            return request.PreviewRecovery
                ? new("fixture:widget:v" + Version, "not-started", RenderingAvailable ? "Held for the operator." : renderingProblem,
                    RenderingAvailable, Problem: RenderingAvailable ? null : new("release.rendering", renderingProblem, []))
                {
                    Recovery = new(stop, approval, "verified-non-dispatch", "review")
                    {
                        RequestHash = ReleaseRecoveryCommandTests.RequestHash,
                        Rendering = RenderingAvailable ? JsonSerializer.SerializeToElement(new { workflow = "Pinned release workflow" }) : null,
                    },
                }
                : new("fixture:widget:v" + Version, "dispatched", "The checked provider claimed the release.", true)
                {
                    Recovery = new(stop, approval, "claimed", "none"),
                };
        }
    }

    private sealed record PendingOperation(string Product, string Provider, string Destination, string Stop);
}
