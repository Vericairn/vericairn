// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GoalProposalExposureTests
{
    [Fact]
    public void AnUnsignedProposalPreviewsTheSameExposureRefusalAsItsActiveStep()
    {
        using var run = new RunEstate(recordFormat: 3);
        run.Service.Providers.Register(new ReportedLauncher(new ClaudeCodeLauncher()) { StandardToolsSend = true });
        string by = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run);
        JsonElement body = run.Estate.Load().ById[goal].Body;
        const string branch = "work/proposal-check";
        var request = new GoalProposeCheckRequest(by, body, goal, Repository: run.Resource, Branch: branch);
        int records = run.Estate.Load().ById.Count;
        run.Service.BeforeSigningRecord = () => Assert.Fail("Checking a proposal cannot sign a record.");

        GoalProposeCheckResponse proposal = run.Service.GoalProposeCheck(request);
        GoalStepResponse preview = Assert.Single(proposal.Steps!, step => step.Step == "draft");
        GoalStepResponse active = run.Service.GoalStep(goal, new GoalStepRequest(by, run.Resource, Branch: branch) { Check = true });

        Assert.Equal("operation.exposure", active.Problem?.Code);
        Assert.False(proposal.Ok);
        Assert.Equal(active.Problem!.Code, preview.Problem?.Code);
        Assert.Equal(active.Exposure?.GetProperty("verdict").GetString(), preview.Exposure?.GetProperty("verdict").GetString());
        Assert.Contains(preview.Exposure!.Value.GetProperty("facts").EnumerateArray(),
            fact => fact.GetProperty("kind").GetString() == "sends" && fact.GetProperty("source").GetString()!.Contains("launcher", StringComparison.Ordinal));
        Assert.DoesNotContain(preview.Exposure.Value.GetProperty("facts").EnumerateArray(),
            fact => fact.GetProperty("name").GetString() == "unresolved source");
        Assert.NotNull(preview.Brief);
        Assert.NotNull(preview.Routing);
        Assert.Null(preview.Basis);
        Assert.Equal(records, run.Estate.Load().ById.Count);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.Empty(run.Service.Runs().ExposureRefusals);
        Assert.Empty(RunEstate.Git(run.Clone, "branch", "--list", branch));
    }

    [Fact]
    public void GoalPreviewsReadTheEstateRepositoryIdentityOnceAndLeaveFullInspectionToStepPreflight()
    {
        using var run = new RunEstate(recordFormat: 3);
        run.Service.Providers.Register(new ReportedLauncher(new ClaudeCodeLauncher()) { StandardToolsSend = true });
        string by = run.Estate.OperatorId;
        string goal = FlowStepRoutingTests.Run(run);
        JsonElement body = run.Estate.Load().ById[goal].Body;
        RunEstate.Git(run.Estate.Root, "init", "-q", "-b", "main");
        RunEstate.Git(run.Estate.Root, "config", "core.autocrlf", "false");
        RunEstate.Git(run.Estate.Root, "commit", "-q", "--allow-empty", "-m", "An estate repository");

        var calls = new List<string[]>();
        run.Service.Providers.Register(new GitCommandAdapter(info =>
        {
            calls.Add([.. info.ArgumentList]);
            return BoundedProcess.Run(info, TestTiming.HangTimeout);
        }));

        var request = new GoalProposeCheckRequest(by, body, goal, Repository: run.Resource, Branch: "work/proposal-check");
        GoalProposeCheckResponse proposal = run.Service.GoalProposeCheck(request);
        Assert.Contains(proposal.Steps!, step => step.Step == "draft");
        AssertIdentityRead();

        calls.Clear();
        NextResponse next = Assert.IsType<NextResponse>(run.Service.GoalNext(goal, "draft"));
        Assert.Single(next.Json.GetProperty("runCards").EnumerateArray());
        AssertIdentityRead();

        calls.Clear();
        GoalStepResponse active = run.Service.GoalStep(goal, new GoalStepRequest(by, run.Resource, Branch: "work/proposal-check") { Check = true });
        Assert.Equal("operation.exposure", active.Problem?.Code);
        Assert.Contains(calls, call => call.Contains("status", StringComparer.Ordinal));

        void AssertIdentityRead()
        {
            Assert.Single(calls, call => call.Contains("--max-parents=0", StringComparer.Ordinal));
            Assert.DoesNotContain(calls, call => call.Any(arg => arg is "status" or "ls-files" or "tag" or "log"));
        }
    }

    [Fact]
    public void AProposalWithoutWorkStillReportsItsInputOrigins()
    {
        using var run = new RunEstate(recordFormat: 3);
        string by = run.Estate.OperatorId;
        RecordEnvelope basis = run.Estate.Load().ById[run.Goal];
        // The builder signs this goal outside a launched run and its exact record is a source of the next proposal.
        RecordWritten outside = RunEstate.Ok(run.Service.GoalPropose(new GoalProposeRequest(run.Estate.BuilderId, basis.Body)));
        var body = JsonNode.Parse(basis.Body.GetRawText())!.AsObject();
        body["inputs"] = new JsonArray(new JsonObject { ["type"] = "goal", ["id"] = outside.Id, ["hash"] = outside.Hash });
        int records = run.Estate.Load().ById.Count;
        run.Service.BeforeSigningRecord = () => Assert.Fail("Checking a proposal cannot sign a record.");

        GoalProposeCheckResponse proposal = run.Service.GoalProposeCheck(new GoalProposeCheckRequest(by, JsonSerializer.SerializeToElement(body)));

        Assert.True(proposal.Ok, proposal.Message);
        Assert.Empty(proposal.Steps!);
        Assert.Contains(proposal.Exposure!.Value.GetProperty("facts").EnumerateArray(), fact =>
            fact.GetProperty("kind").GetString() == "reads" && fact.GetProperty("source").GetString()!.Contains(outside.Id, StringComparison.Ordinal));
        Assert.Equal(records, run.Estate.Load().ById.Count);
    }

    [Theory]
    [InlineData("read", "pass")]
    [InlineData("write", "operation.exposure-unknown")]
    public void ProposalInputVerdictUsesTheExposureOfItsNamedSources(string access, string verdict)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string by = run.Estate.OperatorId;
        RecordEnvelope basis = run.Estate.Load().ById[run.Goal];
        RecordWritten outside = RunEstate.Ok(run.Service.GoalPropose(new(run.Estate.BuilderId, basis.Body)));
        RecordWritten credential = RunEstate.Ok(run.Service.NewRecord(new("credential-reference", by, RunEstate.Json($$"""
            {"name":"fixture-credential","purpose":"Exercise the input verdict.","kind":"other","holder":"{{by}}",
             "store":"Fixture store","scopes":[],"status":"active","access":"{{access}}"}
            """))));
        var body = JsonNode.Parse(basis.Body.GetRawText())!.AsObject();
        body["inputs"] = new JsonArray(
            new JsonObject { ["type"] = "goal", ["id"] = outside.Id, ["hash"] = outside.Hash },
            new JsonObject { ["type"] = "credential-reference", ["id"] = credential.Id, ["hash"] = credential.Hash });
        int records = run.Estate.Load().ById.Count;
        run.Service.BeforeSigningRecord = () => Assert.Fail("Checking a proposal cannot sign a record.");

        GoalProposeCheckResponse proposal = run.Service.GoalProposeCheck(new(by, JsonSerializer.SerializeToElement(body)));

        Assert.Equal(verdict, proposal.Exposure!.Value.GetProperty("verdict").GetString());
        Assert.Equal(access == "read", proposal.Ok);
        Assert.Equal(access == "read" ? null : verdict, proposal.Problem?.Code);
        Assert.Empty(proposal.Steps!);
        Assert.Equal(records, run.Estate.Load().ById.Count);
    }
}
