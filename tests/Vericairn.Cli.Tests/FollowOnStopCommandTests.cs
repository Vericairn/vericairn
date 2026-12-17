// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class FollowOnStopCommandTests
{
    [Theory]
    [InlineData("pause")]
    [InlineData("standing")]
    [InlineData("stop")]
    [InlineData("takeover")]
    public void ARecordedActionKeepsTheFindingsOfItsFollowOnStop(string action)
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        string id = estate.OperatorId;
        var written = new RecordWritten("records/action.json", id, estate.Operator.ComputedHash);
        FindingDto[] findings =
        [
            new("error", "portability.absolute-path", "records/operation/settlement.json", "An operation observation contains a machine path."),
            new("error", "portability.absolute-path", "records/ask/review.json", "A review question contains a machine path."),
        ];
        var problem = new Problem("unresolved", "The observed settlement could not be recorded (2 errors).", findings);
        var stop = new RunStopResponse(id, "requested", problem.Message, true, new("2026-12-01T00:00:00Z", id), problem);
        IEstateApi api = DispatchProxy.Create<IEstateApi, FollowOnStopApi>();
        var stub = (FollowOnStopApi)api;
        stub.Target = service;
        stub.Takeover = new("The assignment was recorded and the stop was requested.", true, written, [stop]);
        stub.GoalWrite = JsonSerializer.SerializeToElement(new { written, notices = new[] { stop.Message }, runStops = new[] { stop } }, ProtocolJson.Options)
            .Deserialize<WriteOutcome>(ProtocolJson.Options)!;
        stub.Goal = new(id, written.Hash, "Standing agent", "active", id, null);
        string[] arguments = action switch
        {
            "takeover" => ["work", "takeover", id],
            "standing" => ["goal", "pause", "--standing", "--stop-runs"],
            "pause" => ["goal", "pause", id, "--stop-runs"],
            _ => ["goal", "stop", id],
        };
        string[] command = ["--estate", estate.Root, .. arguments, "--by", id];

        CliHarness.Outcome human = CliHarness.RunWithApi(api, null, command);
        Assert.Equal(CommandContext.Clean, human.Code);
        Assert.Contains(written.Id, human.Out, StringComparison.Ordinal);
        Assert.Contains("stop requested", human.Out, StringComparison.Ordinal);
        foreach (FindingDto finding in findings)
            Assert.Contains($"ERROR {finding.Code} {finding.Location}: {finding.Message}", human.Out, StringComparison.Ordinal);

        CliHarness.Outcome json = CliHarness.RunWithApi(api, null, [.. command, "--json"]);
        Assert.Equal(CommandContext.Clean, json.Code);
        JsonElement receipt = json.Json;
        string? record = action switch
        {
            "takeover" => receipt.GetProperty("assignment").GetProperty("id").GetString(),
            "standing" => (receipt = Assert.Single(receipt.GetProperty("standing").EnumerateArray())).GetProperty("record").GetString(),
            _ => receipt.GetProperty("id").GetString(),
        };
        Assert.Equal(written.Id, record);
        RunStopResponse reported = Assert.Single(receipt.GetProperty(action == "takeover" ? "stops" : "runStops").Deserialize<RunStopResponse[]>(ProtocolJson.Options)!);
        Assert.True(reported.Ok);
        Assert.Equal(stop.State, reported.State);
        Assert.Equal(findings, reported.Problem!.Findings);
    }

    public class FollowOnStopApi : DispatchProxy
    {
        public IEstateApi Target { get; set; } = null!;
        public GoalRow Goal { get; set; } = null!;
        public WriteOutcome GoalWrite { get; set; } = null!;
        public TakeoverResponse Takeover { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IEstateApi.WorkTakeover) => Takeover,
            nameof(IEstateApi.WorkTakeoverAsync) => Task.FromResult(Takeover),
            nameof(IEstateApi.GoalPause) or nameof(IEstateApi.GoalStop) => GoalWrite,
            nameof(IEstateApi.GoalPauseAsync) or nameof(IEstateApi.GoalStopAsync) => Task.FromResult(GoalWrite),
            nameof(IEstateApi.Goals) => new[] { Goal },
            nameof(IEstateApi.GoalsAsync) => Task.FromResult<IReadOnlyList<GoalRow>>([Goal]),
            nameof(IEstateApi.Goal) => Standing(),
            nameof(IEstateApi.GoalAsync) => Task.FromResult<GoalResponse?>(Standing()),
            _ => targetMethod.Invoke(Target, args),
        };

        private static GoalResponse Standing() => new(string.Empty, JsonSerializer.SerializeToElement(new { standing = true }));
    }
}
