// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ReleasePlanningCommandsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkBriefAndCheckDistinguishPlacementFromContentChanges(bool contentChange)
    {
        CliHarness.Ok("work", "--help");
        using var f = new ReleasePlanningFixture();
        f.Records.BeginAttempt(order: f.First);
        Assert.True(f.Api.WorkMovePlan("PLAN-1", f.Move).Ok);
        if (contentChange)
        {
            RecordEnvelope moved = f.Model.Latest(f.First);
            JsonObject body = PolicyFixture.Body(moved);
            body["scope"] = new JsonArray("revised scope");
            f.Records.Estate.SetClock(f.Model.Records.Max(record => record.AtTime));
            f.Records.Add("work-order", body, supersedes: moved.Id);
        }
        int before = f.Model.Records.Count;
        CliHarness.Outcome brief = CliHarness.RunWithApi(f.Api, null, "--estate", f.Records.Estate.Root, "work", "brief", "WORK-1");
        Assert.Equal(0, brief.Code);
        Assert.Contains($"Pinned to work-order revision {f.First.ComputedHash}" +
            (contentChange ? " (an earlier revision; review before continuing)" : " (current)"), brief.Out, StringComparison.Ordinal);
        CliHarness.Outcome check = CliHarness.RunWithApi(f.Api, null, "--estate", f.Records.Estate.Root, "estate", "check");
        Assert.Equal(0, check.Code);
        Assert.Equal(contentChange, check.Out.Contains("record.subject-stale", StringComparison.Ordinal));
        Assert.Equal(before, f.Model.Records.Count);
    }

    [Fact]
    public void BothCommandsReturnRecordValidationFindingsWithoutWriting()
    {
        CliHarness.Ok("release", "--help");
        using var f = new ReleasePlanningFixture();
        JsonObject body = PolicyFixture.Body(f.Candidate); body["artifacts"] = new JsonArray();
        RecordEnvelope empty = f.Records.Add("release", body, subject: f.Candidate.Subject, supersedes: f.Candidate.Id);
        f.Records.Add("work-status", new() { ["status"] = "retired", ["note"] = "Retired destination." }, subject: f.Target.Reference);
        string file = Path.Combine(f.Records.Estate.Root, "prepared-work.json");
        File.WriteAllText(file, JsonSerializer.Serialize(f.Move.ExpectedWork, ProtocolJson.Options));
        int before = f.Model.Records.Count;
        CliHarness.Outcome withdrawn = CliHarness.RunWithApi(f.Api, null, "--estate", f.Records.Estate.Root, "--json", "release", "withdraw", empty.Id,
            "--expected", empty.ComputedHash, "--provider", "fixture-releases", "--reason", "Replace the candidate.", "--by", f.Operator);
        Assert.Equal(1, withdrawn.Code);
        Assert.Contains(withdrawn.Json.GetProperty("problem").GetProperty("findings").EnumerateArray(), finding => finding.GetProperty("code").GetString() == "release.artifacts");
        CliHarness.Outcome moved = CliHarness.RunWithApi(f.Api, null, "--estate", f.Records.Estate.Root, "--json", "work", "move-plan", "PLAN-1",
            "--expected", f.Source.ComputedHash, "--expected-work", file, "--to", "PLAN-2", "--expected-target", f.Target.ComputedHash, "--by", f.Operator);
        Assert.Equal(1, moved.Code);
        Assert.Contains(moved.Json.GetProperty("problem").GetProperty("findings").EnumerateArray(), finding => finding.GetProperty("code").GetString() == "policy.placement");
        Assert.Equal(before, f.Model.Records.Count);
    }

    [Fact]
    public void ARefusedMovePrintsThePlacementErrorsAndTheMovedRecordsAdvisory()
    {
        CliHarness.Ok("work", "--help");
        using var f = new ReleasePlanningFixture();
        JsonObject body = PolicyFixture.Body(f.First);
        body["title"] = "Finish by October13";
        RecordEnvelope revised = f.Records.Add("work-order", body, supersedes: f.First.Id);
        f.Records.Add("work-status", new() { ["status"] = "retired", ["note"] = "Retired destination." }, subject: f.Target.Reference);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [revised.Id] = revised.ComputedHash,
            [f.Second.Id] = f.Second.ComputedHash,
        };
        string file = Path.Combine(f.Records.Estate.Root, "prepared-work.json");
        File.WriteAllText(file, JsonSerializer.Serialize(expected, ProtocolJson.Options));
        int before = f.Model.Records.Count;
        string[] args = ["--estate", f.Records.Estate.Root, "work", "move-plan", "PLAN-1",
            "--expected", f.Source.ComputedHash, "--expected-work", file, "--to", "PLAN-2", "--expected-target", f.Target.ComputedHash, "--by", f.Operator];

        CliHarness.Outcome json = CliHarness.RunWithApi(f.Api, null, [.. args, "--json"]);
        Assert.Equal(CommandContext.HasErrors, json.Code);
        WorkMovePlanResponse refused = json.Json.Deserialize<WorkMovePlanResponse>(ProtocolJson.Options)!;
        Assert.Empty(refused.Written);
        Assert.Equal("rejected", refused.Problem!.Code);
        Assert.Equal("The server rejected the proposed policy change after re-evaluating its sources.", refused.Problem.Message);
        FindingDto[] placement = refused.Problem.Findings.Where(finding => finding.Code == "policy.placement").ToArray();
        Assert.Equal(2, placement.Length);
        FindingDto advisory = Assert.Single(refused.Problem.Findings, finding => finding.Code == "writing.spacing");
        Assert.Equal("warning", advisory.Severity);
        Assert.Contains("October13", advisory.Message, StringComparison.Ordinal);
        Assert.StartsWith("records/work-order/", advisory.Location, StringComparison.Ordinal);
        Assert.Contains(placement, finding => advisory.Location == finding.Location + "#body.title:1");

        CliHarness.Outcome text = CliHarness.RunWithApi(f.Api, null, args);
        Assert.Equal(json.Code, text.Code);
        Assert.Contains(refused.Problem.Message, CliHarness.Unfold(text.Err), StringComparison.Ordinal);
        string details = CliHarness.Unfold(text.Out);
        Assert.Contains("WARNING writing.spacing records/work-order/", details, StringComparison.Ordinal);
        Assert.Contains(advisory.Message, details, StringComparison.Ordinal);
        Assert.Equal(2, details.Split("ERROR policy.placement records/work-order/", StringSplitOptions.None).Length - 1);
        Assert.Equal(before, f.Model.Records.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovePlanCarriesTheCompleteExpectedSetAndReturnsConflicts(bool version)
    {
        CliHarness.Ok("work", "move-plan", "--help");
        using var f = new ReleasePlanningFixture();
        string file = Path.Combine(f.Records.Estate.Root, "prepared-work.json");
        File.WriteAllText(file, JsonSerializer.Serialize(f.Move.ExpectedWork, ProtocolJson.Options));
        string[] destination = version ? ["--version", "1.2.0"] : ["--to", "PLAN-2", "--expected-target", f.Target.ComputedHash];
        string[] args = ["--estate", f.Records.Estate.Root, "--json", "work", "move-plan", "PLAN-1", "--by", f.Operator,
            "--expected", f.Source.ComputedHash, "--expected-work", file, .. destination];
        CliHarness.Outcome result = CliHarness.RunWithApi(f.Api, null, args);
        Assert.Equal(0, result.Code);
        WorkMovePlanResponse response = JsonSerializer.Deserialize<WorkMovePlanResponse>(result.Out, ProtocolJson.Options)!;
        Assert.True(response.Ok);
        Assert.Equal(version ? 3 : 2, response.Written.Count);
        int before = f.Model.Records.Count;
        result = CliHarness.RunWithApi(f.Api, null, args);
        Assert.Equal(2, result.Code);
        response = JsonSerializer.Deserialize<WorkMovePlanResponse>(result.Out, ProtocolJson.Options)!;
        Assert.Equal("conflict", response.Problem!.Code);
        Assert.Empty(response.Written);
        Assert.Equal(before, f.Model.Records.Count);
    }

    [Fact]
    public void WithdrawalReturnsBothReceiptsAndObservationLeavesDeletionToTheOperator()
    {
        CliHarness.Ok("release", "withdraw", "--help");
        using var f = new ReleasePlanningFixture();
        string[] args = ["--estate", f.Records.Estate.Root, "--json", "release", "withdraw", f.Candidate.Id, "--by", f.Operator,
            "--expected", f.Candidate.ComputedHash, "--provider", "fixture-releases", "--reason", "Replace this candidate."];
        CliHarness.Outcome result = CliHarness.RunWithApi(f.Api, null, args);
        Assert.Equal(0, result.Code);
        ReleaseResponse response = JsonSerializer.Deserialize<ReleaseResponse>(result.Out, ProtocolJson.Options)!;
        Assert.Equal("withdrawn", response.Status);
        Assert.NotNull(response.Release);
        Assert.NotNull(response.Operation);
        int before = f.Model.Records.Count;
        result = CliHarness.RunWithApi(f.Api, null, args);
        Assert.Equal(2, result.Code);
        Assert.Equal("conflict", result.Json.GetProperty("problem").GetProperty("code").GetString());
        result = CliHarness.RunWithApi(f.Api, null, "--estate", f.Records.Estate.Root, "--json", "release", "observe",
            "--version", "1.0.0", "--by", f.Operator, "--withdrawal", response.Operation.Id);
        Assert.Equal(2, result.Code);
        Assert.Contains("operator deletes", result.Err, StringComparison.Ordinal);
        Assert.Equal(before, f.Model.Records.Count);
    }

    [Fact]
    public void APartialPlacementConflictDoesNotMoveTheOtherMembers()
    {
        CliHarness.Ok("work", "--help");
        using var f = new ReleasePlanningFixture();
        string file = Path.Combine(f.Records.Estate.Root, "prepared-work.json");
        File.WriteAllText(file, JsonSerializer.Serialize(f.Move.ExpectedWork, ProtocolJson.Options));
        Assert.True(f.Api.WorkPlace("WORK-2", new(f.Operator, f.Second.ComputedHash, f.Target.ComputedHash, f.Target.Id)).Ok);
        int before = f.Model.Records.Count;
        CliHarness.Outcome result = CliHarness.RunWithApi(f.Api, null, "--estate", f.Records.Estate.Root, "--json", "work", "move-plan", "PLAN-1",
            "--by", f.Operator, "--expected", f.Source.ComputedHash, "--expected-work", file, "--to", "PLAN-2", "--expected-target", f.Target.ComputedHash);
        Assert.Equal(2, result.Code);
        Assert.Equal("conflict", result.Json.GetProperty("problem").GetProperty("code").GetString());
        Assert.Equal(before, f.Model.Records.Count);
        Assert.Equal(f.First.Id, f.Model.Latest(f.First).Id);
    }
}
