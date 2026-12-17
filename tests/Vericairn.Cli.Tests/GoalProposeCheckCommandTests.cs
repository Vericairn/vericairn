// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class GoalProposeCheckCommandTests
{
    [Fact]
    public void CheckPrintsExposureWithoutWritingTheProposal()
    {
        // Give the command the CLI fixture's isolated key and runtime home before opening an estate.
        _ = CliHarness.Run("--help");
        using var estate = new TestEstate(recordFormat: 3);
        int records = estate.Load().ById.Count;
        string[] options = Options(estate);

        CliHarness.Outcome text = CliHarness.Run(options);
        CliHarness.Outcome json = CliHarness.Run([.. options, "--json"]);

        Assert.Equal(0, text.Code);
        Assert.Contains("Exposure ", text.Out, StringComparison.Ordinal);
        Assert.Equal(0, json.Code);
        Assert.Equal("pass", json.Json.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Empty(json.Json.GetProperty("steps").EnumerateArray());
        Assert.Equal(records, estate.Load().ById.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppedCheckNamesTheReachableStepsItWasJudging(bool json)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.OpenReadOnly(estate.Root);
        var operationClock = new ClientClock();
        var routingClock = new HeldRoutingClock();
        service.OperationClock = operationClock;
        service.FlowClock = routingClock;
        string[] options = json ? [.. Options(estate), "--json"] : Options(estate);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        Task<CliHarness.Outcome> stopped = Task.Run(() => CliHarness.RunWithApi(service, null, options), cancellationToken);
        try
        {
            await routingClock.Entered.Task.WaitAsync(TestTiming.HangTimeout, cancellationToken);
            Assert.False(stopped.IsCompleted);
            operationClock.Elapse(TimeSpan.FromSeconds(30));
            CliHarness.Outcome outcome = await stopped.WaitAsync(TestTiming.HangTimeout, cancellationToken);

            Assert.Equal(124, outcome.Code);
            Assert.Empty(outcome.Out);
            Assert.Contains("The goal propose check read stopped at its 30-second request limit while the runtime was "
                + "checking the proposed goal's reachable steps and their exposure.", outcome.Err, StringComparison.Ordinal);
        }
        finally
        {
            routingClock.Release.TrySetResult();
            // The embedded read may still hold the service gate after its client stops waiting.
            _ = service.Communication();
        }
    }

    [Theory]
    [InlineData(nameof(IEstateApi.GoalProposeCheck), "check the proposal's inputs and reachable steps")]
    [InlineData(nameof(IEstateApi.GoalNext), "judge the goal's next steps and routes")]
    [InlineData(nameof(IEstateApi.FirstAuthority), "judge the estate's first authority and candidate self-admissions")]
    [InlineData(nameof(IEstateApi.Status), "derive estate status")]
    public void StoppedReadNamesTheRequestedJudgmentWithoutARuntimeStage(string operation, string judgment)
    {
        using var error = new StringWriter();
        using var output = new StringWriter();
        using var boundary = new ClientBoundary(error);

        int code = boundary.Invoke(() => throw new ClientTimeoutException(false)
        {
            Read = new StoppedRead(operation, TimeSpan.FromSeconds(30), null),
        }, json: true, output: output);

        Assert.Equal(124, code);
        Assert.Empty(output.ToString());
        Assert.Contains($"stopped at its 30-second request limit while waiting for the runtime to {judgment}.",
            error.ToString(), StringComparison.Ordinal);
    }

    private static string[] Options(TestEstate estate) =>
        ["--estate", estate.Root, "goal", "propose", "--by", estate.OperatorId,
            "--title", "Inspect the widget", "--objective", "Describe the widget.",
            "--done", """{"evidence":"A guide.","check":"Read it."}""",
            "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=3", "--check"];

    private sealed class HeldRoutingClock : TimeProvider
    {
        internal TaskCompletionSource Entered { get; } = TestTiming.Signal();
        internal TaskCompletionSource Release { get; } = TestTiming.Signal();

        public override DateTimeOffset GetUtcNow()
        {
            Entered.TrySetResult();
            Assert.True(Release.Task.Wait(TestTiming.HangTimeout), "The held routing clock was never released.");
            return base.GetUtcNow();
        }
    }
}
