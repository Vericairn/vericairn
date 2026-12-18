// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class InstructionReviewUpgradeTests
{
    [Fact]
    public void UpgradingRequestsOneExactInventoryAndTheOperatorClosesItAfterReview()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        const string instruction = "Review the submission locally.\n";
        const string release = "0.9.5";
        const string path = "deep/example \u202E/claude.MD";
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        string hash = RepositoryInstructionAdmissionTests.Hash(instruction);
        using var fixture = new PublishedReleaseFixture(release);
        using var client = new HttpClient(fixture);
        EstateService service = run.Service;
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";

        var (check, problem) = service.Upgrade(new(release, null, true));
        Assert.Null(problem);
        Assert.False(check!.Applied);
        Assert.Empty(run.Estate.Load().OfType("operator-request"));

        var (plan, applyProblem) = service.Upgrade(new(release, run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(applyProblem);
        Assert.True(plan!.Applied);
        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.OfType("operator-request"));
        Assert.Equal(plan.Migration!.Id, request.Subject?.Id);
        Assert.Contains(request.Body.GetProperty("content").EnumerateArray(), item =>
            item.GetProperty("text").GetString() is string text && text.Contains(commit, StringComparison.Ordinal)
                && text.Contains(hash, StringComparison.Ordinal) && text.EndsWith(JsonSerializer.Serialize(path), StringComparison.Ordinal)
                && !text.Contains(path, StringComparison.Ordinal));
        Assert.Single(OperatorRequests.Open(model));
        Assert.False(service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)).Ok);

        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit, hash);
        model = run.Estate.Load();
        OperatorRequests.Waiting queue = OperatorRequests.WaitingOf(model, run.Estate.OperatorId, DateTimeOffset.UtcNow);
        Assert.Empty(queue.Open);
        Assert.Equal("settled", Assert.Single(queue.Withdrawn).State);
        RunEstate.Ok(service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)));
        Assert.Empty(OperatorRequests.WaitingOf(service.Session.Load(), run.Estate.OperatorId, DateTimeOffset.UtcNow).Withdrawn);

        var (again, repeated) = service.Upgrade(new(release, run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(repeated);
        Assert.False(again!.Applied);
        Assert.Single(run.Estate.Load().OfType("operator-request"));
    }

    [Fact]
    public void ARefusedInstructionCloseKeepsTheFindingsOfTheBatchsOtherItems()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        const string instruction = "Review the submission locally.\n";
        const string path = "AGENTS.md";
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = run.Service;
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        var (_, applyProblem) = service.Upgrade(new("0.9.5", run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(applyProblem);
        RecordEnvelope request = Assert.Single(run.Estate.Load().OfType("operator-request"));
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit, RepositoryInstructionAdmissionTests.Hash(instruction));
        // The clone's instructions change after the review, so the write gate refuses the close of the reviewed inventory by name.
        RepositoryInstructionAdmissionTests.Commit(run, path, "Read the changed instructions first.\n");
        string op = run.Estate.OperatorId;
        WriteOutcome alone = service.OperatorRequestDone(request.Id, new(op, request.ComputedHash));
        Assert.Equal("rejected", alone.Problem!.Code);
        Assert.NotEqual(InstructionReviewUpgrade.IncompleteMessage, alone.Problem.Message);
        FindingDto instructions = Assert.Single(alone.Problem.Findings);
        Assert.Equal("operator-request.instructions", instructions.Code);
        int count = run.Estate.Load().Records.Count;

        // The same close in one batch with a person whose record fails the content checks.
        var access = (EstateRecordAccess)typeof(EstateService).GetField("recordAccess", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
        Problem problem;
        lock (access.Gate)
        {
            EstateModel model = access.Session.Load();
            AuthoredRecord close = Authored(access.AuthorLocked(new RecordDraft("operator-request-close", op, RunEstate.Json("""{"outcome":"done"}"""), request.Reference), model));
            string machinePath = string.Join('/', "", "Users", "example", "notes");
            AuthoredRecord person = Authored(access.AuthorLocked(new RecordDraft("principal", op,
                RunEstate.Json($$"""{"kind":"human","name":"Reads {{machinePath}}","roles":["contributor"]}""")), model));
            problem = access.StoreTogetherLocked([close, person], "A close and a person in one batch.", null).Problem!;
        }

        Assert.Equal(("rejected", alone.Problem.Message), (problem.Code, problem.Message));
        Assert.Contains(instructions with { Location = problem.Findings.Single(f => f.Code == instructions.Code).Location }, problem.Findings);
        Assert.Contains(problem.Findings, finding => finding.Code == "portability.absolute-path" && finding.Location.StartsWith("records/principal/", StringComparison.Ordinal));
        Assert.Equal(count, run.Estate.Load().Records.Count);

        static AuthoredRecord Authored((AuthoredRecord? Record, Problem? Problem) authored) =>
            authored.Record ?? throw new InvalidOperationException(authored.Problem?.Message);
    }
}
