// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class WorkspaceCommitCoverageTests
{
    [Fact]
    public void PreparationAndASecondRunUseOnlyCommittedHeadAncestryAndRerunSetup()
    {
        using RunEstate run = PrepareOnlyWorkspaceTests.Ignoring(new RunEstate(recordFormat: 3));
        string main = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        RunEstate.Git(run.Clone, "checkout", "-qb", "unrelated");
        string unrelated = Commit(run.Clone, "outside.txt", "unrelated branch");
        RunEstate.Git(run.Clone, "checkout", "-q", "main");

        string setup = run.Report("setup");
        var store = new WorkerConfigurationStore();
        store.WriteSetup(null, run.Resource, new() { Command = FakeHarness.Command("setup-install", setup) });
        try
        {
            RunResponse first = run.Start("claude-code", "claude", run.Report("first"));
            Assert.True(first.Ok, first.Message);
            Assert.Equal("observed-success", run.Settled(first.Run).Status);
            string workspace = Assert.Single(FakeHarness.Reports(setup))["directory"]!.GetValue<string>();
            Assert.False(File.Exists(Path.Combine(workspace, ".git", "objects", "info", "alternates")));
            Assert.DoesNotContain(unrelated, RunEstate.Git(workspace, "cat-file", "--batch-all-objects", "--batch-check=%(objectname)"), StringComparison.Ordinal);

            string branch = Commit(workspace, "committed.txt", "kept change");
            string secret = Commit(workspace, "dangling.txt", "removed commit");
            RunEstate.Git(workspace, "reset", "--hard", branch);
            File.WriteAllText(Path.Combine(workspace, "README.md"), "uncommitted tracked text");
            File.WriteAllText(Path.Combine(workspace, "untracked.txt"), "uncommitted untracked text");
            string ignored = Path.Combine(workspace, "node_modules", "residue.txt");
            File.WriteAllText(ignored, "uncommitted ignored text");

            RunResponse second = run.Start("claude-code", "claude", run.Report("second"));
            Assert.True(second.Ok, second.Message);
            Assert.Equal("observed-success", run.Settled(second.Run).Status);
            Assert.Equal(workspace, FakeHarness.Reports(setup)[^1]["directory"]!.GetValue<string>());
            Assert.Equal(branch, RunEstate.Git(workspace, "rev-parse", "HEAD"));
            Assert.Equal("kept change", File.ReadAllText(Path.Combine(workspace, "committed.txt")));
            Assert.Equal("widget\n", File.ReadAllText(Path.Combine(workspace, "README.md")));
            Assert.False(File.Exists(Path.Combine(workspace, "untracked.txt")));
            Assert.False(File.Exists(ignored));
            Assert.DoesNotContain(secret, RunEstate.Git(workspace, "cat-file", "--batch-all-objects", "--batch-check=%(objectname)"), StringComparison.Ordinal);
            Assert.Equal(2, FakeHarness.Reports(setup).Count);
            Assert.Equal(main, RunEstate.Git(run.Clone, "rev-parse", "HEAD"));

            RecordEnvelope settlement = AgentRuns.Find(run.Estate.Load(), second.Run)!.Latest;
            Assert.Equal(branch, settlement.Body.GetProperty("commits").GetProperty("base").GetString());
            Assert.Equal(branch, settlement.Body.GetProperty("commits").GetProperty("head").GetString());
        }
        finally { store.ClearSetup(null, run.Resource); }
    }

    [Fact]
    public void RangesCoverOnlyReviewedCommitEdgesAndOneBaselineClearsAncestors()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var reviewer = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        string root = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        var source = new GitCommandAdapter();
        string estate = run.Service.Session.Manifest.Estate;
        Assert.True(RepositoryBaselines.Remember(estate, source.Inspect(run.Clone)));
        string added = Commit(run.Clone, "intermediate.txt", "outside text that disappears at the head");
        File.Delete(Path.Combine(run.Clone, "intermediate.txt"));
        RunEstate.Git(run.Clone, "commit", "-aq", "-m", "remove the intermediate file");
        string head = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        var git = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string directory = Path.Combine(run.Scratch, "preview");
        WorkspaceHistory history = git.CheckHistory(run.Clone, "work/preview", null, directory, run.Scratch);
        Assert.Null(history.Problem);
        Assert.Equal(head, history.Head);
        Assert.False(Directory.Exists(directory));

        RecordEnvelope resource = run.Estate.Load().ById[run.Resource];
        var range = new RepositoryReviewRange(root, head, null, null);
        Assert.Contains("outside text that disappears at the head", history.RenderRange!(root, head), StringComparison.Ordinal);
        var baseline = new RepositoryReviewRange(null, root, null, root);
        var lateBaseline = baseline with { Head = head };
        Assert.True(RepositoryBaselines.Remember(estate, source.Inspect(run.Clone)));
        Assert.Contains(Review(lateBaseline).Problem!.Findings,
            finding => finding.Code == "review.range-baseline");
        Assert.Equal(new[] { head, added, root }, Check().Uncovered);
        Assert.False(Review(range, "sha256:" + new string('0', 64)).Ok);
        Assert.Equal(new[] { head, added, root }, Check().Uncovered);
        string rangeId = RunEstate.Ok(Review(range)).Id;
        Assert.Equal(new[] { head, added, root }, RepositoryCommitCoverage.Check(run.Estate.Load(), resource, history, _ => false).Uncovered);
        Assert.Equal(new[] { root }, Check().Uncovered);
        Assert.Equal(rangeId, Assert.Single(Check().Reviews).Id);

        RunEstate.Ok(Review(baseline));
        Assert.Empty(Check().Uncovered);
        Assert.Equal(2, Check().Reviews.Count);
        Assert.Contains(Review(baseline).Problem!.Findings, f => f.Code == "review.range-baseline");

        RepositoryCommitCoverage.Coverage Check()
        {
            EstateModel model = run.Estate.Load();
            ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(model);
            return RepositoryCommitCoverage.Check(model, resource, history, review => origins.CanCut(review, history));
        }

        WriteOutcome Review(RepositoryReviewRange value, string? hash = null)
        {
            var body = new Dictionary<string, object>
            {
                ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "The review fixture checked the commits.",
                ["findings"] = Array.Empty<string>(),
            };
            if (hash is not null) body["renderedHash"] = hash;
            var rangeFields = new Dictionary<string, string> { ["head"] = value.Head };
            if (value.Base is string @base) rangeFields["base"] = @base;
            if (value.Root is string namedRoot) rangeFields["root"] = namedRoot;
            body["range"] = rangeFields;
            return reviewer.Submit(run, new("review", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body),
                $"resource:{resource.Id}:{resource.ComputedHash}"));
        }
    }

    [Theory]
    [InlineData(40, "\u001b[31m")]
    [InlineData(40, "\n")]
    [InlineData(39, "A")]
    [InlineData(39, "")]
    public void ACapturedHeadMustBeAFullLowerCaseGitObjectId(int lowerCaseLength, string suffix)
    {
        using var run = new RunEstate(recordFormat: 3);
        RepositoryObservation observation = new GitCommandAdapter().Inspect(run.Clone);
        string estate = run.Service.Session.Manifest.Estate;
        Assert.True(RepositoryBaselines.Remember(estate, observation));
        Assert.Equal(observation.Commit, RepositoryBaselines.CapturedHead(estate, observation.Remote, observation.RootCommit));

        string directory = Path.Combine(VericairnHome.Path(), "estates", estate, "repository-baselines");
        string capture = Assert.Single(Directory.GetFiles(directory));
        File.WriteAllText(capture, new string('a', lowerCaseLength) + suffix);
        Assert.Null(RepositoryBaselines.CapturedHead(estate, observation.Remote, observation.RootCommit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstructionReviewCannotGiveAContributorCommitCoverage(bool stored)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordEnvelope repository = run.Estate.Load().ById[run.Resource];
        string root = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        const string text = "Run the repository tests.\n";
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", text);
        var git = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        WorkspaceHistory history = git.CheckCommitHistory(run.Clone, commit);
        string person = run.Estate.Add("principal", run.Estate.OperatorId,
            """{"kind":"human","name":"Reviewing contributor","roles":["contributor"]}""").Id;
        using var device = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave", person);
        var body = JsonSerializer.SerializeToElement(new
        {
            independence = "independent-person",
            outcome = "pass",
            summary = "Reviewed the repository files and commits.",
            findings = Array.Empty<string>(),
            range = new { @base = root, head = commit },
            files = new[] { new { path = "AGENTS.md", hash = RepositoryInstructionAdmissionTests.Hash(text), commit } },
        });

        var request = new NewRecordRequest("review", person, body, $"resource:{repository.Id}:{repository.ComputedHash}");
        if (!stored)
        {
            string fileDevice = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(person, "Contributor fixture", "file"))).Id;
            RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(fileDevice, run.Estate.OperatorId, "Admit the contributor's fixture device.")));
            var refusal = run.Service.NewRecord(request);
            Assert.False(refusal.Ok);
            Assert.Contains(refusal.Problem!.Findings, finding => finding.Code == "review.independence");
            return;
        }

        using var reviewer = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        string allowed = reviewer.Write(run, request with
        {
            By = run.Estate.OperatorId,
            Body = RunEstate.Json(body.GetRawText().Replace("independent-person", "self", StringComparison.Ordinal)),
        });
        EstateModel afterReview = run.Estate.Load();
        ExposureOrigins origins = RunAdmissionServiceTests.Admission(run, new object()).Origins(afterReview);
        RepositoryCommitCoverage.Coverage covered = RepositoryCommitCoverage.Check(afterReview, repository, history,
            review => origins.CanCut(review, history));
        Assert.Equal([root], covered.Uncovered);
        Assert.Equal(allowed, Assert.Single(covered.Reviews).Id);

        // Isolate the reader from authoring checks using a signed combination from an older runtime.
        var draft = new RecordDraft("review", person, body, repository.Reference, Format: 3);
        CutRendering rendered = Assert.IsType<CutRendering>(CutRendering.Render(afterReview, draft, git, _ => null, _ => [], history));
        JsonObject independent = JsonNode.Parse(body.GetRawText())!.AsObject();
        independent[CutRendering.Field] = rendered.Hash;
        RecordEnvelope saved = run.Estate.Add("review", person, independent.ToJsonString(), repository.Reference, signer: device);
        EstateModel model = run.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(model, model.ById[saved.Id]));
        Assert.Contains(saved.Id, model.Current("review").Select(record => record.Id));
        RepositoryCommitCoverage.Coverage rejected = RepositoryCommitCoverage.Check(model, repository, history, review => review.Id == saved.Id);
        Assert.Equal([commit, root], rejected.Uncovered);
        Assert.Empty(rejected.Reviews);
    }

    [Fact]
    public void WorkerCreatedCommitContainsOnlyObservedPermittedChanges()
    {
        using var run = new RunEstate(recordFormat: 3);
        var git = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string directory = Path.Combine(run.Scratch, "workspace");
        PreparedWorkspace workspace = git.PrepareClean(run.Clone, "work/clean", null, directory, run.Scratch);
        WorkspaceSnapshot baseline = git.Capture(workspace);
        Assert.Null(baseline.Problem);
        File.Delete(Path.Combine(directory, "README.md"));
        File.WriteAllText(Path.Combine(directory, "changed.txt"), "observed contents");
        string[] permitted = ["path:README.md", "path:changed.txt"];
        var scope = git.CheckScope(workspace, baseline, permitted);
        Assert.Equal(2, scope.Changed);
        Assert.Equal(0, scope.OutsideCount);

        string created = Assert.IsType<string>(git.CommitCleanChanges(workspace, baseline, permitted, []));
        Assert.Equal(created, RunEstate.Git(directory, "rev-parse", "HEAD"));
        Assert.Equal(workspace.Commit, RunEstate.Git(directory, "rev-parse", "HEAD^"));
        Assert.Equal("observed contents", RunEstate.Git(directory, "show", "HEAD:changed.txt"));
        Assert.Equal(new WorkspaceCommits(workspace.Commit, created), git.SettlementCommits(workspace));
        Assert.Null(git.RetainForReview(workspace));
        Assert.Equal(created, RunEstate.Git(run.Clone, "rev-parse", "work/clean"));
    }

    [Fact]
    public void AnAlreadyCommittedChangeCannotBecomeTheWorkersObservedCommit()
    {
        using var run = new RunEstate(recordFormat: 3);
        var git = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string directory = Path.Combine(run.Scratch, "workspace");
        PreparedWorkspace workspace = git.PrepareClean(run.Clone, "work/clean", null, directory, run.Scratch);
        WorkspaceSnapshot baseline = git.Capture(workspace);
        string injected = Commit(directory, "injected.txt", "not created by this worker");
        string[] permitted = ["path:injected.txt", "path:changed.txt"];
        File.WriteAllText(Path.Combine(directory, "changed.txt"), "observed contents");
        Assert.Equal(0, git.CheckScope(workspace, baseline, permitted).OutsideCount);
        Assert.Null(git.CommitCleanChanges(workspace, baseline, permitted, []));
        Assert.Equal(new WorkspaceCommits(workspace.Commit, injected), git.SettlementCommits(workspace));
    }

    [Fact]
    public void OnlyAnExactLocallyObservedCleanSettlementCoversItsSingleCommit()
    {
        using var run = new RunEstate(recordFormat: 3);
        string baseline = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        string clean = Commit(run.Clone, "observed.txt", "the worker observed this");
        string unknown = Commit(run.Clone, "unobserved.txt", "no recorded worker observation");
        RecordEnvelope repository = run.Estate.Load().ById[run.Resource];
        var git = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        WorkspaceHistory history = git.CheckCommitHistory(run.Clone, unknown);
        string estate = run.Service.Session.Manifest.Estate;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        RecordEnvelope qualification = FoundationPolicyTests.R("harness-qualification", Ulid.NewUlid().ToString(), new
        {
            launcher = "claude-code", version = "1.2.3", status = "qualified",
            confinement = new
            {
                platform = HarnessConfinementProbe.Platform, reads = "blocked", writes = "blocked",
                keyCustody = HarnessConfinementRecord.KeyCustodies(HarnessConfinementProbe.Platform).ToDictionary(key => key, _ => "blocked"),
            },
        }, at: RecordParser.FormatTimestamp(now));
        RecordEnvelope intent = FoundationPolicyTests.R("operation", Ulid.NewUlid().ToString(), new
        {
            action = OperationType.AgentRun, provider = "claude-code",
            target = new { repository = run.Resource },
            execution = new
            {
                toolSet = "edit", harnessVersion = "1.2.3",
                confinement = new { record = qualification.Id, hash = qualification.ComputedHash },
                exposure = new
                {
                    facts = new[]
                    {
                        new { kind = "holds", name = "same-user file reach", state = "absent", source = qualification.Reference.ToString() },
                        new { kind = "reads", name = "uncovered workspace commits", state = "absent", source = repository.Reference.ToString() },
                        new { kind = "sends", name = "standard tool outward channels", state = "absent", source = "claude-code launcher" },
                    },
                },
            }
        }, at: RecordParser.FormatTimestamp(now.AddSeconds(1)));
        RecordEnvelope settled = FoundationPolicyTests.R("operation", Ulid.NewUlid().ToString(), new
        {
            action = OperationType.AgentRun, status = "observed-success", dispatchedAt = intent.At, commits = new { @base = baseline, head = clean },
        }, at: RecordParser.FormatTimestamp(now.AddSeconds(2)), supersedes: intent.Id);
        EstateModel model = PolicyBasisTests.Model([repository, qualification, intent, settled]);
        model.Manifest = run.Service.Session.Manifest;

        Assert.Equal(new[] { unknown, clean, baseline }, Check().Uncovered);
        WorkerCommitObservation.Remember(estate, intent.Id, new(settled.ExpectedPath, settled.Id, settled.ComputedHash), clean);
        Assert.Equal(new[] { unknown, baseline }, Check().Uncovered);
        Assert.Equal(settled.Id, Assert.Single(Check().Observations).Id);

        HarnessConfinement.MarkUnverified(estate, qualification.Id);
        Assert.Equal(new[] { unknown, clean, baseline }, Check().Uncovered);

        RepositoryCommitCoverage.Coverage Check() => RepositoryCommitCoverage.Check(model, repository, history, _ => false);
    }

    private static string Commit(string directory, string file, string text)
    {
        File.WriteAllText(Path.Combine(directory, file), text);
        RunEstate.Git(directory, "add", file);
        RunEstate.Git(directory, "commit", "-qm", text);
        return RunEstate.Git(directory, "rev-parse", "HEAD");
    }
}
