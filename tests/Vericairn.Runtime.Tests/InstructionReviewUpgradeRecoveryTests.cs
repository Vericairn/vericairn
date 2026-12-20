// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class InstructionReviewUpgradeRecoveryTests
{
    private const string Release = "0.9.5";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialUpgradeReturnsTheInstructionRequestSigningRefusal(bool hasInstructions)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        if (hasInstructions)
            RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        Configure(run.Service, published, client);

        var upgrade = new UpgradeRequest(Release, run.Estate.OperatorId, false) { OneWay = true };
        var (plan, problem) = RunEstate.WithFixtureKeysOffWorker(() => run.Service.Upgrade(upgrade), run.OperatorDevice);

        Assert.Null(plan);
        AssertSigningRefusal(problem, run.Estate.OperatorId);
        EstateModel model = run.Estate.Load();
        Assert.Null(model.Manifest!.Release);
        Assert.Empty(model.OfType("migration"));
        Assert.Empty(model.OfType("operator-request"));

        var (applied, retryProblem) = run.Service.Upgrade(upgrade);
        Assert.Null(retryProblem);
        Assert.True(applied!.Applied);
        model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.OfType("operator-request"));
        Assert.True(SignatureChecks.IsAuthentic(model, request));
        Assert.Equal(!hasInstructions, InstructionReviewUpgrade.Settled(model, request));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResumeRequiresTheMigrationAuthorsKeyAndWritesOneSignedRequestWithIt(bool proposedUnsignedRequest)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        Configure(run.Service, published, client);

        run.Service.BeforeStoringTogether = record =>
        {
            if (InstructionReviewUpgrade.IsRequest(record.Envelope))
                throw new IOException("The test stops the upgrade batch before it stores the request.");
        };
        var (interrupted, interruption) = run.Service.Upgrade(new(Release, run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(interrupted);
        Assert.Equal("reconcile-required", interruption?.Code);
        EstateModel partial = run.Estate.Load();
        RecordEnvelope migration = Assert.Single(partial.OfType("migration"));
        Assert.Empty(partial.OfType("operator-request"));
        Assert.Contains(partial.Findings, finding => finding.Code == "upgrade.incomplete");
        Assert.Null(partial.Manifest!.Release);

        run.Reopen();
        Configure(run.Service, published, client);
        if (proposedUnsignedRequest)
        {
            WriteOutcome written = RunEstate.WithFixtureKeysOffWorker(() =>
                run.Service.NewRecord(InventoryRequest(run, migration, InstructionReviewUpgrade.EmptyText)), run.OperatorDevice);
            Assert.False(written.Ok);
            Assert.Contains(written.Problem!.Findings, finding => finding.Code == "signature.required");
            Assert.Empty(run.Estate.Load().OfType("operator-request"));
        }

        var resume = new UpgradeRequest(Release, run.Estate.BuilderId, false) { OneWay = true };
        var (refused, problem) = RunEstate.WithFixtureKeysOffWorker(() => run.Service.Upgrade(resume), run.OperatorDevice);
        Assert.Null(refused);
        AssertSigningRefusal(problem, migration.By);
        partial = run.Estate.Load();
        Assert.Empty(partial.OfType("operator-request"));
        Assert.Null(partial.Manifest!.Release);

        var (applied, retryProblem) = run.Service.Upgrade(resume);
        Assert.Null(retryProblem);
        Assert.True(applied!.Applied);
        Assert.Equal(migration.Id, applied.Migration!.Id);
        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.OfType("operator-request"));
        Assert.Equal(migration.Reference, request.Subject);
        Assert.Equal(migration.By, request.By);
        Assert.Equal(run.OperatorDevice, Assert.Single(request.Signatures).Device);
        Assert.True(SignatureChecks.IsAuthentic(model, request));
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.NotNull(model.Manifest!.Release);

        var (repeated, repeatProblem) = run.Service.Upgrade(resume);
        Assert.Null(repeatProblem);
        Assert.False(repeated!.Applied);
        Assert.Equal(request.Id, Assert.Single(run.Estate.Load().OfType("operator-request")).Id);
    }

    [Fact]
    public void AnInterruptedUpgradeKeepsTheAdoptionBaselineWhenTheCloneMovesBeforeResume()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        run.Service.Providers.Register(new GitCommandAdapter());
        string root = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        string adoptionHead = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        string estate = run.Service.Session.Manifest.Estate;
        var baseline = new RepositoryReviewRange(null, adoptionHead, null, root);
        Assert.False(RepositoryBaselines.Matches(estate, baseline));

        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        var upgrade = new UpgradeRequest(Release, run.Estate.OperatorId, false) { OneWay = true };
        RecordEnvelope migration = InterruptBeforeInstructionRequest(run, published, client, upgrade);
        string later = RepositoryInstructionAdmissionTests.Commit(run, "README.md", "A change before the resume.\n");

        var (applied, problem) = run.Service.Upgrade(upgrade);
        Assert.Null(problem);
        Assert.True(applied!.Applied);
        Assert.Equal(migration.Id, applied.Migration!.Id);
        Assert.True(RepositoryBaselines.Matches(estate, baseline));
        Assert.False(RepositoryBaselines.Matches(estate, baseline with { Head = later }));
    }

    [Fact]
    public void AnInterruptedUpgradeRefusesAnEmptyFirstRequestWhenHeadContainsInstructions()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        var upgrade = new UpgradeRequest(Release, run.Estate.OperatorId, false) { OneWay = true };
        RecordEnvelope migration = InterruptBeforeInstructionRequest(run, published, client, upgrade);

        WriteOutcome written = run.Service.NewRecord(InventoryRequest(run, migration, InstructionReviewUpgrade.EmptyText));
        Assert.False(written.Ok);
        Assert.Contains("disagrees with the committed repository instruction inventory", written.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(run.Estate.Load().OfType("operator-request"));

        var (applied, problem) = run.Service.Upgrade(upgrade);
        Assert.Null(problem);
        Assert.True(applied!.Applied);
        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        Assert.Contains("AGENTS.md", request.Body.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(request.Id, Assert.Single(OperatorRequests.Open(model)).Id);
        Assert.False(run.Service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)).Ok);
    }

    [Fact]
    public void AnEmptyRequestCannotCloseAfterHeadAddsInstructionsAndTheUpgradeCanRecover()
    {
        const string path = "AGENTS.md";
        const string instruction = "Review the submission locally.\n";
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        var upgrade = new UpgradeRequest(Release, run.Estate.OperatorId, false) { OneWay = true };
        RecordEnvelope migration = InterruptBeforeInstructionRequest(run, published, client, upgrade);

        RecordWritten written = RunEstate.Ok(run.Service.NewRecord(InventoryRequest(run, migration, InstructionReviewUpgrade.EmptyText)));
        EstateModel model = run.Estate.Load();
        RecordEnvelope request = model.ById[written.Id];
        Assert.Equal(run.OperatorDevice, Assert.Single(request.Signatures).Device);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        string hash = RepositoryInstructionAdmissionTests.Hash(instruction);

        WriteOutcome closed = run.Service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash));
        Assert.False(closed.Ok);
        Assert.Contains("disagrees with the committed repository instruction inventory", closed.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(OperatorRequests.Closures(run.Service.Session.Load(), request));

        var (refused, problem) = run.Service.Upgrade(upgrade);
        Assert.Null(refused);
        Assert.Contains(request.Id, problem!.Message, StringComparison.Ordinal);
        Assert.Contains("disagrees with the committed repository instruction inventory", problem.Message, StringComparison.Ordinal);
        Assert.Null(run.Estate.Load().Manifest!.Release);

        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        RecordEnvelope resource = model.ById[run.Resource];
        string inventory = InstructionReviewUpgrade.Text(new(resource.Reference, new(path, hash, commit)));
        string revised = presence.Write(run, InventoryRequest(run, migration, inventory, request.Id));

        var (applied, retryProblem) = run.Service.Upgrade(upgrade);
        Assert.Null(retryProblem);
        Assert.True(applied!.Applied);
        RecordEnvelope current = Assert.Single(run.Estate.Load().Current("operator-request"));
        Assert.Equal(revised, current.Id);
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit, hash);
        RunEstate.Ok(run.Service.OperatorRequestDone(current.Id, new(run.Estate.OperatorId, current.ComputedHash)));
        Assert.Single(OperatorRequests.Closures(run.Service.Session.Load(), current));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReviewedRequestClosesWhenHeadMovesWithoutChangingInstructionBytes(bool switchBranch)
    {
        const string path = "AGENTS.md";
        const string instruction = "Review the submission locally.\n";
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string root = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        Configure(run.Service, published, client);
        var (upgrade, problem) = run.Service.Upgrade(new(Release, run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(upgrade!.Applied);

        RecordEnvelope request = Assert.Single(run.Estate.Load().Current("operator-request"));
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit,
            RepositoryInstructionAdmissionTests.Hash(instruction));
        if (switchBranch) RunEstate.Git(run.Clone, "checkout", "-qb", "different-branch", root);
        string head = RepositoryInstructionAdmissionTests.Commit(run, "README.md", "An unrelated change.\n");
        if (switchBranch) head = RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        Assert.NotEqual(commit, head);

        var queue = OperatorRequests.WaitingOf(run.Estate.Load(), run.Estate.OperatorId, DateTimeOffset.UtcNow);
        RunEstate.Ok(run.Service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)));
        Assert.Single(OperatorRequests.Closures(run.Service.Session.Load(), request));
        Assert.Contains("same paths and bytes", Assert.Single(queue.Withdrawn).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AGENTS.md")]
    [InlineData("subdirectory/AGENTS.md")]
    public void AReviewedRequestNamesChangedInstructionFilesAndKeepsTheOtherReviews(string changedPath)
    {
        const string path = "AGENTS.md";
        const string instruction = "Review the submission locally.\n";
        const string unchangedPath = "GEMINI.md";
        const string unchanged = "Keep existing reviews.\n";
        const string replacement = "Use the local test fixtures.\n";
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, path, instruction);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, unchangedPath, unchanged);
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        Configure(run.Service, published, client);
        var (upgrade, problem) = run.Service.Upgrade(new(Release, run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(upgrade!.Applied);

        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        RecordEnvelope migration = Assert.Single(model.OfType("migration"));
        RecordReference repository = model.ById[run.Resource].Reference;
        string hash = RepositoryInstructionAdmissionTests.Hash(instruction);
        string unchangedHash = RepositoryInstructionAdmissionTests.Hash(unchanged);
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit,
            hash);
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", unchangedPath, commit, unchangedHash);
        Assert.True(InstructionReviewUpgrade.Settled(run.Estate.Load(), request));
        string head = RepositoryInstructionAdmissionTests.Commit(run, changedPath, replacement);

        WriteOutcome closed = run.Service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash));
        Assert.False(closed.Ok);
        Assert.Contains("disagrees with the committed repository instruction inventory", closed.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains($"\"{changedPath}\"", closed.Problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"GEMINI.md\"", closed.Problem.Message, StringComparison.Ordinal);
        Assert.Contains("presence-signed revision", closed.Problem.Message, StringComparison.Ordinal);
        Assert.Contains("new reviews of exactly the changed or new files", closed.Problem.Message, StringComparison.Ordinal);
        Assert.Empty(OperatorRequests.Closures(run.Service.Session.Load(), request));

        string newHash = RepositoryInstructionAdmissionTests.Hash(replacement);
        var pins = new List<string>
        {
            InstructionReviewUpgrade.Text(new(repository, new(unchangedPath, unchangedHash, commit))),
            InstructionReviewUpgrade.Text(new(repository, new(changedPath, newHash, head))),
        };
        if (changedPath != path) pins.Add(InstructionReviewUpgrade.Text(new(repository, new(path, hash, commit))));
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        string revisedId = presence.Write(run, InventoryRequest(run, migration, pins, request.Id));
        RecordEnvelope revised = run.Estate.Load().ById[revisedId];
        Assert.False(run.Service.OperatorRequestDone(revised.Id, new(run.Estate.OperatorId, revised.ComputedHash)).Ok);
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", changedPath, head, newHash);
        RunEstate.Ok(run.Service.OperatorRequestDone(revised.Id, new(run.Estate.OperatorId, revised.ComputedHash)));
        Assert.Single(OperatorRequests.Closures(run.Service.Session.Load(), revised));
    }

    private static RecordEnvelope InterruptBeforeInstructionRequest(RunEstate run, PublishedReleaseFixture published, HttpClient client,
        UpgradeRequest upgrade)
    {
        Configure(run.Service, published, client);
        run.Service.BeforeStoringTogether = record =>
        {
            if (InstructionReviewUpgrade.IsRequest(record.Envelope))
                throw new IOException("The test stops the upgrade before it stores the request.");
        };
        Assert.Equal("reconcile-required", run.Service.Upgrade(upgrade).Item2?.Code);
        EstateModel model = run.Estate.Load();
        Assert.Empty(model.OfType("operator-request"));
        RecordEnvelope migration = Assert.Single(model.OfType("migration"));
        run.Reopen();
        Configure(run.Service, published, client);
        return migration;
    }

    private static NewRecordRequest InventoryRequest(RunEstate run, RecordEnvelope migration, string text, string? supersedes = null) =>
        InventoryRequest(run, migration, [text], supersedes);

    private static NewRecordRequest InventoryRequest(RunEstate run, RecordEnvelope migration, IReadOnlyList<string> inventory, string? supersedes)
    {
        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            to = run.Estate.OperatorId,
            askedBy = migration.By,
            action = "Review repository instruction files.",
            why = "Record the instruction inventory.",
            recommendation = "Check the committed inventory.",
            consequence = "Runs wait for file reviews.",
            kind = "action",
            destination = InstructionReviewUpgrade.Destination,
            content = inventory.Select(text => new { kind = "text", hash = RepositoryInstructionAdmissionTests.Hash(text), text }).ToArray(),
        });
        return new("operator-request", migration.By, body, $"migration:{migration.Id}:{migration.ComputedHash}", supersedes);
    }

    private static void Configure(EstateService service, PublishedReleaseFixture published, HttpClient client)
    {
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = published.Build;
        service.DependencyPlatform = "linux-x64";
    }

    private static void AssertSigningRefusal(Problem? problem, string author)
    {
        Assert.NotNull(problem);
        Assert.Equal("rejected", problem.Code);
        Assert.Contains(author, problem.Message, StringComparison.Ordinal);
        Assert.Contains("holds one of that author's admitted device keys", problem.Message, StringComparison.Ordinal);
        Assert.Equal("signature.required", Assert.Single(problem.Findings).Code);
    }
}
