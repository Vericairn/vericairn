// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class WorkerStopCommandTests
{
    [Fact]
    public void ARequestedStopReportsAllSettlementFindings()
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        var stop = new RunStop("2026-12-01T00:00:00Z", estate.OperatorId, "End the fixture.");
        FindingDto[] findings =
        [
            new("error", "portability.absolute-path", "records/operation/settlement.json", "An operation observation contains a machine path."),
            new("error", "portability.absolute-path", "records/ask/review.json", "A review question contains a machine path."),
        ];
        var problem = new Problem("unresolved", "The observed settlement could not be recorded (2 errors).", findings);
        IEstateApi api = DispatchProxy.Create<IEstateApi, StopApi>();
        var stub = (StopApi)api;
        stub.Target = service;
        stub.Response = new(estate.OperatorId, "requested", problem.Message, true, stop, problem);

        string[] command = ["--estate", estate.Root, "worker", "stop", estate.OperatorId, "--by", estate.OperatorId];
        CliHarness.Outcome json = CliHarness.RunWithApi(api, null, [.. command, "--json"]);
        Assert.Equal(CommandContext.Clean, json.Code);
        RunStopResponse response = json.Json.Deserialize<RunStopResponse>(ProtocolJson.Options)!;
        Assert.True(response.Ok);
        Assert.Equal("requested", response.State);
        Assert.Equal(stop, response.Stop);
        Assert.Equal(findings, response.Problem!.Findings);

        CliHarness.Outcome human = CliHarness.RunWithApi(api, null, command);
        Assert.Equal(CommandContext.Clean, human.Code);
        Assert.Contains("stop requested", human.Out, StringComparison.Ordinal);
        foreach (FindingDto finding in findings)
            Assert.Contains($"ERROR {finding.Code} {finding.Location}: {finding.Message}", human.Out, StringComparison.Ordinal);
    }

    public class StopApi : DispatchProxy
    {
        public IEstateApi Target { get; set; } = null!;
        public RunStopResponse Response { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IEstateApi.RunStop) => Response,
            nameof(IEstateApi.RunStopAsync) => Task.FromResult(Response),
            _ => targetMethod.Invoke(Target, args),
        };
    }
}
