// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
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
        using var run = new RunEstate(recordFormat: 3);
        string root = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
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
        string rendered = RepositoryCommitCoverage.RenderedHash(resource, range, history)!;
        Assert.Contains("outside text that disappears at the head", history.RenderRange!(root, head), StringComparison.Ordinal);
        var baseline = new RepositoryReviewRange(null, root, null, root);
        Assert.Equal(new[] { head, added, root }, Check().Uncovered);
        RunEstate.Ok(Review(range, "sha256:" + new string('0', 64)));
        Assert.Equal(new[] { head, added, root }, Check().Uncovered);
        string rangeId = RunEstate.Ok(Review(range, rendered)).Id;
        Assert.Equal(new[] { head, added, root }, RepositoryCommitCoverage.Check(run.Estate.Load(), resource, history, _ => false).Uncovered);
        Assert.Equal(new[] { root }, Check().Uncovered);
        Assert.Equal(rangeId, Assert.Single(Check().Reviews).Id);

        string baselineHash = RepositoryCommitCoverage.RenderedHash(resource, baseline, history)!;
        RunEstate.Ok(Review(baseline, baselineHash));
        Assert.Empty(Check().Uncovered);
        Assert.Equal(2, Check().Reviews.Count);
        Assert.Equal("review.range-baseline", Assert.Single(Review(baseline, baselineHash).Problem!.Findings, f => f.Code == "review.range-baseline").Code);

        RepositoryCommitCoverage.Coverage Check() => RepositoryCommitCoverage.Check(run.Estate.Load(), resource, history, _ => true);

        WriteOutcome Review(RepositoryReviewRange value, string hash)
        {
            var body = new Dictionary<string, object>
            {
                ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "The review fixture checked the commits.",
                ["findings"] = Array.Empty<string>(), ["renderedHash"] = hash,
            };
            var rangeFields = new Dictionary<string, string> { ["head"] = value.Head };
            if (value.Base is string @base) rangeFields["base"] = @base;
            if (value.Root is string namedRoot) rangeFields["root"] = namedRoot;
            body["range"] = rangeFields;
            return run.Service.NewRecord(new("review", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body),
                $"resource:{resource.Id}:{resource.ComputedHash}"));
        }
    }

    private static string Commit(string directory, string file, string text)
    {
        File.WriteAllText(Path.Combine(directory, file), text);
        RunEstate.Git(directory, "add", file);
        RunEstate.Git(directory, "commit", "-qm", text);
        return RunEstate.Git(directory, "rev-parse", "HEAD");
    }
}
