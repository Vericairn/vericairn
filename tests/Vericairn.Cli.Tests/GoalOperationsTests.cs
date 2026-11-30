// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class GoalOperationsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedStepShowsBatchFindings(bool json)
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        string goal = estate.OperatorId;
        var finding = new FindingDto("error", "assignment.step", "records/assignment/proposed.json", "The work order is the work of no run.");
        var problem = new Problem("rejected", "Not written: the estate would be invalid with these records (1 error).", [finding]);
        IEstateApi api = DispatchProxy.Create<IEstateApi, RefusedStepApi>();
        var stub = (RefusedStepApi)api;
        stub.Target = service;
        stub.Response = new(goal, "none", problem.Message + " Nothing was recorded.", false, Problem: problem);

        string[] flags = json ? ["--json"] : [];
        CliHarness.Outcome refused = CliHarness.RunWithApi(api, null,
            ["--estate", estate.Root, .. flags, "goal", "step", goal, "--by", estate.OperatorId]);

        Assert.Contains("Nothing was recorded.", CliHarness.Unfold(refused.Err), StringComparison.Ordinal);
        Assert.NotEmpty(refused.Out);
        if (json)
        {
            Assert.Equal(1, refused.Json.GetProperty("errors").GetInt32());
            JsonElement reported = Assert.Single(refused.Json.GetProperty("findings").EnumerateArray());
            Assert.Equal(finding.Severity, reported.GetProperty("severity").GetString());
            Assert.Equal(finding.Code, reported.GetProperty(nameof(FindingDto.Code)).GetString());
            Assert.Equal(finding.Location, reported.GetProperty(nameof(FindingDto.Location)).GetString());
            Assert.Equal(finding.Message, reported.GetProperty(nameof(FindingDto.Message)).GetString());
        }
        else
        {
            Assert.Contains($"ERROR {finding.Code} {finding.Location}: {finding.Message}", refused.Out, StringComparison.Ordinal);
        }

        Assert.Equal(CommandContext.HasErrors, refused.Code);
    }

    public class RefusedStepApi : DispatchProxy
    {
        public IEstateApi Target { get; set; } = null!;
        public GoalStepResponse Response { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IEstateApi.GoalStep) => Response,
            nameof(IEstateApi.GoalStepAsync) => Task.FromResult(Response),
            _ => targetMethod.Invoke(Target, args),
        };
    }
}
