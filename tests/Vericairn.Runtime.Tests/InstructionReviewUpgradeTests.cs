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
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        (RecordEnvelope request, Problem alone) = ChangedAfterReview(run, client, fixture);
        FindingDto instructions = Assert.Single(alone.Findings);
        Assert.Equal("operator-request.instructions", instructions.Code);
        int count = run.Estate.Load().Records.Count;

        // The same close in one batch with a person whose record fails the content checks.
        string machinePath = string.Join('/', "", "Users", "example", "notes");
        Problem problem = StoreWithClose(run, request, new RecordDraft("principal", run.Estate.OperatorId,
            RunEstate.Json($$"""{"kind":"human","name":"Reads {{machinePath}}","roles":["contributor"]}""")));

        Assert.Equal(("rejected", alone.Message), (problem.Code, problem.Message));
        Assert.Contains(instructions with { Location = problem.Findings.Single(f => f.Code == instructions.Code).Location }, problem.Findings);
        Assert.Contains(problem.Findings, finding => finding.Code == "portability.absolute-path" && finding.Location.StartsWith("records/principal/", StringComparison.Ordinal));
        Assert.Equal(count, run.Estate.Load().Records.Count);
    }

    [Fact]
    public void ARefusedInstructionCloseKeepsTheAdvisoriesOfTheBatchsOtherItems()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        (RecordEnvelope request, Problem alone) = ChangedAfterReview(run, client, fixture);
        int count = run.Estate.Load().Records.Count;
        string op = run.Estate.OperatorId, at = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddMinutes(-1));

        // A decision without a synthesis is valid with an advisory, which belongs with the batch's refusal.
        Problem problem = StoreWithClose(run, request, new RecordDraft("decision", op, RunEstate.Json($$"""
            {"title":"Keep the notes","statement":"Keep the notes.","summary":"The notes are kept.","effects":["Keep them."],"affects":[],
             "decidedBy":"{{op}}","decidedAt":"{{at}}","stake":"low","notAuthorized":[]}
            """)));

        Assert.Equal(("rejected", alone.Message), (problem.Code, problem.Message));
        Assert.Contains(problem.Findings, finding => finding.Code == "operator-request.instructions");
        Assert.Contains(problem.Findings, finding => (finding.Severity, finding.Code) == ("warning", "decision.synthesis")
            && finding.Location.StartsWith("records/decision/", StringComparison.Ordinal));
        Assert.Equal(count, run.Estate.Load().Records.Count);
    }

    // From 0.9.7 (FIX-220): an upgrade's instruction request, reviewed, whose clone's instructions then change, so that the write gate
    // refuses its close by name; with that refusal of the close alone.
    private static (RecordEnvelope Request, Problem Alone) ChangedAfterReview(RunEstate run, HttpClient client, PublishedReleaseFixture fixture)
    {
        const string instruction = "Review the submission locally.\n";
        const string path = "AGENTS.md";
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        EstateService service = run.Service;
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        var (_, applyProblem) = service.Upgrade(new("0.9.5", run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(applyProblem);
        RecordEnvelope request = Assert.Single(run.Estate.Load().OfType("operator-request"));
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit, RepositoryInstructionAdmissionTests.Hash(instruction));
        RepositoryInstructionAdmissionTests.Commit(run, path, "Read the changed instructions first.\n");
        WriteOutcome alone = service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash));
        Assert.Equal("rejected", alone.Problem!.Code);
        Assert.NotEqual(InstructionReviewUpgrade.IncompleteMessage, alone.Problem.Message);
        return (request, alone.Problem);
    }

    // The request's close and one other record, authored and stored in one batch through the runtime's shared record boundary.
    private static Problem StoreWithClose(RunEstate run, RecordEnvelope request, RecordDraft other)
    {
        var access = (EstateRecordAccess)typeof(EstateService).GetField("recordAccess", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(run.Service)!;
        lock (access.Gate)
        {
            EstateModel model = access.Session.Load();
            AuthoredRecord close = Authored(access.AuthorLocked(new RecordDraft("operator-request-close", run.Estate.OperatorId,
                RunEstate.Json("""{"outcome":"done"}"""), request.Reference), model));
            AuthoredRecord second = Authored(access.AuthorLocked(other, model));
            return access.StoreTogetherLocked([close, second], "A close and another record in one batch.", null).Problem!;
        }

        static AuthoredRecord Authored((AuthoredRecord? Record, Problem? Problem) authored) =>
            authored.Record ?? throw new InvalidOperationException(authored.Problem?.Message);
    }
}
