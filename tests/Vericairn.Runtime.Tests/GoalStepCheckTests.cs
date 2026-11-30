// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class GoalStepCheckTests
{
    [Fact]
    public void ACheckReturnsItsBasisAndBriefWithoutWritingRecords()
    {
        using var run = new RunEstate(recordFormat: 3);
        string by = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run, change: body => body["roles"]!.AsArray()[0] = FlowFixture.Role("writer", by));
        int before = run.Estate.Load().ById.Count;

        GoalStepResponse check = run.Service.GoalStep(goal, new GoalStepRequest(by, run.Resource) { Check = true });

        Assert.True(check.Ok, check.Message);
        Assert.Equal(before, run.Estate.Load().ById.Count);
        JsonElement view = JsonSerializer.SerializeToElement(check, ProtocolJson.Options);
        Assert.True(view.TryGetProperty("basis", out JsonElement basis));
        Assert.Equal(run.Estate.Load().ById[goal].ComputedHash, basis.GetProperty("roster").GetString());
        Assert.Contains(basis.GetProperty("sourceRevisions").EnumerateObject(), source => source.Value.GetString() == run.Estate.Load().ById[goal].ComputedHash);
        Assert.NotEmpty(view.GetProperty("brief").GetProperty("sources").EnumerateArray());

        GoalStepResponse taken = run.Service.GoalStep(goal, new GoalStepRequest(by, run.Resource) { Basis = check.Basis });
        Assert.True(taken.Ok, taken.Message);
        Assert.Equal("ask", taken.Outcome);
        Assert.True(JsonElement.DeepEquals(check.Brief!.Value, run.Estate.Load().ById[taken.Assignment!.Id].Body.GetProperty("brief")));
    }

    [Fact]
    public void AChangedSourceTargetAndConfigurationAreAllReportedBeforeTheStep()
    {
        using var run = new RunEstate(recordFormat: 3);
        string by = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run);
        var request = new GoalStepRequest(by, run.Resource, FlowStepRoutingTests.Command(run, "preview"), Branch: "work/check-evidence");
        GoalStepResponse check = run.Service.GoalStep(goal, request with { Check = true });
        Assert.True(check.Ok, check.Message);
        Assert.Equal(RunEstate.Git(run.Clone, "rev-parse", "HEAD"), check.Basis!.TargetHead);
        Assert.Empty(RunEstate.Git(run.Clone, "branch", "--list", "work/check-evidence"));
        Assert.NotNull(check.Basis.Configuration);
        JsonElement exposure = Assert.IsType<JsonElement>(check.Exposure);
        Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => fact.GetProperty("unprobed").GetBoolean());
        Assert.Contains(exposure.GetProperty("labels").EnumerateArray(), label => label.GetString() == "launcher tool inventory is unprobed until launch preflight");

        var model = run.Estate.Load();
        string order = model.ById[goal].Body.GetProperty("plan").GetProperty("workOrders")[0].GetString()!;
        JsonObject body = JsonNode.Parse(model.ById[order].Body.GetRawText())!.AsObject();
        body["intent"] = "Change what the check read.";
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", by, JsonSerializer.SerializeToElement(body), Supersedes: order)));
        RunEstate.Git(run.Clone, "commit", "--allow-empty", "-qm", "Move the checked target");
        int before = run.Estate.Load().ById.Count;

        GoalStepResponse result = run.Service.GoalStep(goal, request with { Basis = check.Basis, WallMinutes = 5 });

        Assert.False(result.Ok);
        Assert.Equal("operation.step-basis-changed", result.Problem!.Code);
        Assert.Contains("source revision work-order " + order, result.ChangedDependencies!);
        Assert.Contains("target head", result.ChangedDependencies!);
        Assert.Contains("configuration", result.ChangedDependencies!);
        Assert.Equal(before, run.Estate.Load().ById.Count);
        Assert.Empty(run.Service.Runs().Runs);
    }

    [Theory]
    [InlineData(true, "operation.exposure")]
    [InlineData(null, "operation.exposure-unknown")]
    public void TheCheckAndTheStepRefuseTheSameExposure(bool? sends, string code)
    {
        using var run = new RunEstate(recordFormat: 3);
        run.Service.Providers.Register(new ReportedLauncher(new ClaudeCodeLauncher()) { StandardToolsSend = sends });
        string goal = FlowStepRoutingTests.Run(run);
        var request = new GoalStepRequest(run.Estate.OperatorId, run.Resource, FlowStepRoutingTests.Command(run, "exposure-check"));
        int before = run.Estate.Load().ById.Count;

        GoalStepResponse check = run.Service.GoalStep(goal, request with { Check = true });
        Assert.False(check.Ok);
        Assert.Equal(code, check.Problem?.Code);
        Assert.Equal(code, check.Exposure?.GetProperty("verdict").GetString());
        Assert.NotNull(check.Brief);
        Assert.Empty(run.Service.Runs().ExposureRefusals);

        GoalStepResponse taken = run.Service.GoalStep(goal, request);
        Assert.False(taken.Ok);
        Assert.Equal(code, taken.Problem?.Code);
        Assert.Equal(before, run.Estate.Load().ById.Count);
        RunsResponse runs = run.Service.Runs();
        Assert.Empty(runs.Runs);
        ExposureRefusalRow refusal = Assert.Single(runs.ExposureRefusals);
        Assert.Equal((goal, "draft", code), (refusal.Goal, refusal.Step, refusal.Code));
    }

    [Fact]
    public void TheWorkerRechecksTheBasisAtIntent()
    {
        using var run = new RunEstate(recordFormat: 3);
        string by = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run);
        var model = run.Estate.Load();
        string order = model.ById[goal].Body.GetProperty("plan").GetProperty("workOrders")[0].GetString()!;
        HookedLauncher.Install(run, verify: () =>
        {
            JsonObject body = JsonNode.Parse(model.ById[order].Body.GetRawText())!.AsObject();
            body["intent"] = "The source changes during preparation.";
            RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("work-order", by, JsonSerializer.SerializeToElement(body), Supersedes: order)));
            return null;
        });

        var request = new GoalStepRequest(by, run.Resource, FlowStepRoutingTests.Command(run, "during-preflight"));
        GoalStepResponse check = run.Service.GoalStep(goal, request with { Check = true });
        Assert.True(check.Ok, check.Message);
        int assignments = run.Service.Records("assignment").Count;

        GoalStepResponse step = run.Service.GoalStep(goal, request with { Basis = check.Basis });

        Assert.False(step.Ok);
        Assert.Equal("operation.step-basis-changed", step.Problem?.Code);
        Assert.Contains("source revision work-order " + order, step.ChangedDependencies!);
        Assert.Equal(assignments, run.Service.Records("assignment").Count);
        Assert.Empty(run.Service.Runs().Runs);
    }
}
