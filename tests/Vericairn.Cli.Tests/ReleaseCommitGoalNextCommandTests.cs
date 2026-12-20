// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Cli;
using Vericairn.Providers.GitHub;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ReleaseCommitGoalNextCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SilentProviderLeavesAllFourCurrentPointersOpenBeforeTheReadDeadline(bool json)
    {
        var (provider, hash) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, silent: true);
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: hash);
        RecordEnvelope[] pointers = Enumerable.Range(42, 4).Select(id => flow.VerifyCi(configure: body =>
        {
            string url = $"https://github.com/example/example/actions/runs/{id}";
            body["environment"]!["runId"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            body["environment"]!["runUrl"] = url;
            body["environment"]!["runWorkflowHash"] = hash;
            body["evidence"]![0]!["location"] = url;
        })).ToArray();
        flow.Run.AssertValid();

        var (outcome, elapsed) = await Next(flow, provider, json);

        Assert.True(outcome.Code == 0, $"Standard output held {outcome.Out.Length} characters. {outcome.Err}");
        Assert.InRange(elapsed, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(18));
        string reasons = WaitReasons(outcome, json);
        Assert.Contains("provider did not answer in time", reasons, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("retry goal next", reasons, StringComparison.OrdinalIgnoreCase);
        foreach (RecordEnvelope pointer in pointers)
            Assert.Contains(pointer.Id, reasons, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsupportedRequiredJobIsExplainedBeforeAnyRunIsRecorded(bool json)
    {
        using var flow = new ReleaseCommitVerificationFixture(requiredJob: "test");
        flow.Run.AssertValid();

        var (outcome, _) = await Next(flow, provider: null, json);

        Assert.True(outcome.Code == 0, outcome.Err);
        string reasons = WaitReasons(outcome, json);
        Assert.Contains("requires ci-gate as the only declared required job", reasons, StringComparison.Ordinal);
        Assert.Contains("docs/software.md#verifying-the-release-commit-in-101", reasons, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicatePointersShareOneLiveRunReadAndKeepTheirOwnRecordedTime()
    {
        int reads = 0;
        string? completedAt = null;
        var (provider, hash) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, configureLiveRun: run =>
        {
            reads++;
            run["updated_at"] = completedAt;
        });
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: hash);
        void SetPin(JsonObject body) => body["environment"]!["runWorkflowHash"] = hash;
        RecordEnvelope early = flow.VerifyCi(configure: SetPin);
        completedAt = RecordParser.FormatTimestamp(early.AtTime.AddSeconds(1));
        var (tooEarly, _) = await Next(flow, provider, json: true);
        Assert.True(tooEarly.Code == 0, tooEarly.Err);
        Assert.Contains("recorded time", WaitReasons(tooEarly, json: true), StringComparison.Ordinal);
        Assert.Equal(1, reads);

        RecordEnvelope current = flow.VerifyCi(configure: SetPin);
        Assert.Equal(completedAt, current.At);
        flow.Run.AssertValid();
        reads = 0;

        var (outcome, _) = await Next(flow, provider, json: true);

        Assert.True(outcome.Code == 0, outcome.Err);
        JsonElement step = ReleaseCommit(outcome);
        Assert.Equal("done", step.GetProperty("state").GetString());
        var check = Assert.Single(step.GetProperty("outputs").EnumerateArray(), item => item.GetProperty("name").GetString() == "check");
        Assert.Equal(current.Id, check.GetProperty("carrier").GetProperty("id").GetString());
        Assert.Equal(1, reads);
    }

    private static JsonElement ReleaseCommit(CliHarness.Outcome outcome) =>
        Assert.Single(outcome.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(),
            step => step.GetProperty("key").GetString() == "release-commit");

    private static string WaitReasons(CliHarness.Outcome outcome, bool json)
    {
        if (!json)
        {
            string output = CliHarness.Unfold(outcome.Out);
            Assert.Contains("release-commit  in-review", output, StringComparison.Ordinal);
            return output;
        }

        JsonElement step = ReleaseCommit(outcome);
        Assert.Equal("in-review", step.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, step.GetProperty("failed").ValueKind);
        Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), item => item.GetProperty("name").GetString() == "check");
        return string.Join('\n', step.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()));
    }

    private static async Task<(CliHarness.Outcome Outcome, TimeSpan Elapsed)> Next(ReleaseCommitVerificationFixture flow,
        GitHubReleaseProvider? provider, bool json)
    {
        CliHarness.EnsureHome();
        using EstateService service = EstateService.Open(flow.Run.Estate.Root);
        var registry = new ProviderRegistry();
        if (provider is not null)
        {
            registry.Register(provider);
            Composition.Register(registry);
        }
        service.Providers = registry;

        using var transport = new GoalNextTransport(service, flow.Run.Goal.Id);
        using var http = new HttpClient(transport) { BaseAddress = new Uri("http://vericairn/") };
        using var client = new VericairnClient(http);
        var started = Stopwatch.StartNew();
        string[] flags = json ? ["--json"] : [];
        CliHarness.Outcome outcome = CliHarness.RunWithApi(client, null,
            ["--estate", flow.Run.Estate.Root, "goal", "next", flow.Run.Goal.Id, .. flags]);
        TimeSpan elapsed = started.Elapsed;
        // On the unfixed implementation, the server can still be finishing after the client times out.
        if (transport.Read is { } read) await read;
        return (outcome, elapsed);
    }

    private sealed class GoalNextTransport(EstateService service, string goal) : HttpMessageHandler
    {
        internal Task<NextResponse?>? Read { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/health")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(service.Health(), options: ProtocolJson.Options) };

            Assert.Equal($"/v1/goals/{goal}/next", path);
            Read = Task.Run(() => service.GoalNext(goal), CancellationToken.None);
            NextResponse? next = await Read.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(next, options: ProtocolJson.Options) };
        }
    }
}
