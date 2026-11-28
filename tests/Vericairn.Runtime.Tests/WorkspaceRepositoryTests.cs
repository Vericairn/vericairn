// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public class WorkspaceRepositoryTests
{
    [Fact]
    public void AWorkspaceOwnsItsIndexReferencesAndNewObjects()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/own", null, Path.Combine(run.Scratch, "workspace"));
        Assert.True(Directory.Exists(Path.Combine(workspace.Path, ".git")));
        Assert.Equal(HarnessWorkspace.Canonical(Path.Combine(workspace.Path, ".git")).Replace('\\', '/'),
            RunEstate.Git(workspace.Path, "rev-parse", "--path-format=absolute", "--git-common-dir"));
        Assert.False(File.Exists(Path.Combine(workspace.Path, ".git", "objects", "info", "alternates")));
        Assert.Equal(workspace.Commit, RunEstate.Git(workspace.Path, "rev-parse", "HEAD"));
        File.WriteAllText(Path.Combine(workspace.Path, "allowed.txt"), "an agent's commit\n");
        RunEstate.Git(workspace.Path, "add", "allowed.txt");
        RunEstate.Git(workspace.Path, "commit", "-q", "-m", "Permitted work");
        string head = RunEstate.Git(workspace.Path, "rev-parse", "HEAD");
        Assert.NotEqual(workspace.Commit, head);
        Assert.Equal(workspace.Commit, RunEstate.Git(run.Clone, "rev-parse", "HEAD"));
        Assert.Empty(RunEstate.Git(run.Clone, "branch", "--list", workspace.Branch));
        Assert.Empty(RunEstate.Git(workspace.Path, "remote"));
        Assert.True(File.Exists(Path.Combine(workspace.Path, ".git", "objects", head[..2], head[2..])));
        Assert.False(File.Exists(Path.Combine(run.Clone, ".git", "objects", head[..2], head[2..])));
    }

    [Fact]
    public void WorkerGitEnablesLongPathsWithoutAmbientConfiguration()
    {
        using var run = new RunEstate();
        RunEstate.Git(run.Clone, "config", "core.longpaths", "false");
        Assert.Equal("true", WorkspaceGitCommand.Require(run.Clone, "config", "--bool", "--get", "core.longpaths"));
    }

    [Fact]
    public void ALongBranchCanBePreparedAndRecoveredBeforeContentValidation()
    {
        using var run = new RunEstate();
        string root = Path.Combine(Vericairn.Records.Signing.VericairnHome.Path(), "estates", run.Service.Session.Manifest.Estate, "workspaces");
        string branch = "work/" + new string('a', 40);
        string path = Path.Combine(root, branch.Replace('/', '-'));
        // The staging name plus this ref's lock crosses MAX_PATH in the Windows CI home, even though the final ref fits.
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, branch, null, path, root);
        Assert.Equal(RunEstate.Git(run.Clone, "rev-parse", "HEAD"), workspace.Commit);
        Assert.True(provider.Prepare(run.Clone, branch, null, path, root).Reused);
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        Assert.Null(baseline.Problem);
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
    }

    [Fact]
    public void PreparingAWorkspaceNeverExecutesTheClonesCheckoutHook()
    {
        using var run = new RunEstate();
        string hooks = Path.Combine(run.Scratch, "hooks");
        Directory.CreateDirectory(hooks);
        string marker = Path.Combine(run.Scratch, "hook-ran");
        string hook = Path.Combine(hooks, "post-checkout");
        File.WriteAllText(hook, "#!/bin/sh\nprintf ran > '" + marker.Replace("'", "'\\''", StringComparison.Ordinal) + "'\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RunEstate.Git(run.Clone, "config", "core.hooksPath", hooks);
        var provider = new GitWorktreeWorkspaces();
        string workspace = Path.Combine(run.Scratch, "workspace");
        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => provider.Prepare(run.Clone, "work/hook", null, workspace));
        Assert.Contains("core.hookspath", refused.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(workspace));
        Assert.False(File.Exists(marker));

        RepositoryObservation observed = new GitCommandAdapter().Inspect(run.Clone);
        PreparedWorkspace prepared = provider.Prepare(run.Clone, "work/hook", null, workspace, run.Scratch,
            [new RepositoryConfigurationReview(observed.ConfigurationHash!, observed.WorktreeConfigurationHash)]);
        Assert.True(Directory.Exists(prepared.Path));
        Assert.False(File.Exists(marker));
        if (!OperatingSystem.IsWindows())
        {
            RunEstate.Git(run.Clone, "checkout", "--quiet", "--detach", "HEAD");
            Assert.True(File.Exists(marker));
        }
    }

    [Fact]
    public void TheWorkerNeverLoadsWorkspaceConfigurationWhenResumingAuditingOrFetching()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/hostile", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        File.WriteAllText(Path.Combine(workspace.Path, "README.md"), "outside the brief\n");
        RunEstate.Git(workspace.Path, "add", ".");
        RunEstate.Git(workspace.Path, "commit", "-q", "-m", "Outside change");
        string head = RunEstate.Git(workspace.Path, "rev-parse", "HEAD");
        string marker = Path.Combine(run.Scratch, "configuration-ran");
        string command = "printf ran > '" + marker.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        foreach (string key in new[] { "core.fsmonitor", "diff.external", "diff.hostile.textconv", "filter.hostile.clean", "filter.hostile.smudge",
            "filter.hostile.process", "core.pager", "core.sshCommand", "core.alternateRefsCommand", "uploadpack.packObjectsHook" })
            RunEstate.Git(workspace.Path, "config", key, command);
        string hooks = Path.Combine(workspace.Path, ".git", "hostile-hooks");
        Directory.CreateDirectory(hooks);
        foreach (string name in new[] { "post-checkout", "reference-transaction", "pre-auto-gc" })
        {
            string hook = Path.Combine(hooks, name);
            File.WriteAllText(hook, "#!/bin/sh\n" + command + "\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        RunEstate.Git(workspace.Path, "config", "core.hooksPath", hooks);
        // A deliberately unreadable format proves even non-executing workspace configuration is not parsed.
        RunEstate.Git(workspace.Path, "config", "core.repositoryformatversion", "999");
        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path));
        Assert.Contains("signed review", refused.Message, StringComparison.Ordinal);
        RunScope scope = provider.CheckScope(workspace, baseline, ["widget/**"]);
        Assert.Null(scope.Problem);
        Assert.Contains("README.md", scope.Outside);
        Assert.Null(provider.RetainForReview(workspace));
        Assert.Equal(head, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + workspace.Branch));
        Assert.False(File.Exists(marker));
        Assert.Equal(workspace.Commit, RunEstate.Git(run.Clone, "rev-parse", "HEAD"));
    }

    [Fact]
    public void RetentionAddsOnlyTheRunsNewObjectsToTheClone()
    {
        using var run = new RunEstate();
        // A history of its own in the clone, which a retained run must not copy again.
        for (int i = 0; i < 20; i++)
        {
            File.WriteAllText(Path.Combine(run.Clone, $"history-{i}.txt"), $"history {i}\n");
            RunEstate.Git(run.Clone, "add", ".");
            RunEstate.Git(run.Clone, "commit", "-q", "-m", $"History {i}");
        }

        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/incremental", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        Directory.CreateDirectory(Path.Combine(workspace.Path, "widget"));
        File.WriteAllText(Path.Combine(workspace.Path, "widget", "new.txt"), "the run's one new file\n");
        RunEstate.Git(workspace.Path, "add", ".");
        RunEstate.Git(workspace.Path, "commit", "-q", "-m", "The run's change");
        string head = RunEstate.Git(workspace.Path, "rev-parse", "HEAD");
        Assert.Null(provider.CheckScope(workspace, baseline, ["widget/**"]).Problem);

        string packs = Path.Combine(run.Clone, ".git", "objects", "pack");
        string[] before = Directory.Exists(packs) ? Directory.GetFiles(packs, "*.pack") : [];
        Assert.Null(provider.RetainForReview(workspace));
        Assert.Equal(head, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + workspace.Branch));
        string added = Assert.Single(Directory.GetFiles(packs, "*.pack").Except(before));
        // The run's commit, its root tree, the widget tree and the new blob: four objects, never the clone's 60-odd.
        string listed = RunEstate.Git(run.Clone, "verify-pack", "-v", Path.ChangeExtension(added, ".idx"));
        int objects = listed.Split('\n').Count(line => line.Length > 40 && line[40] == ' ' && !line.StartsWith("chain", StringComparison.Ordinal));
        Assert.InRange(objects, 1, 6);
        RunEstate.Git(run.Clone, "fsck", "--connectivity-only", "--no-dangling");
    }

    [Fact]
    public void ARunWithNoCommitOnANewBranchAddsNoPack()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/nothing", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        Assert.Null(provider.CheckScope(workspace, baseline, ["widget/**"]).Problem);

        string packs = Path.Combine(run.Clone, ".git", "objects", "pack");
        int before = Directory.Exists(packs) ? Directory.GetFiles(packs, "*.pack").Length : 0;
        Assert.Null(provider.RetainForReview(workspace));
        Assert.Equal(workspace.Commit, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + workspace.Branch));
        Assert.Equal(before, Directory.Exists(packs) ? Directory.GetFiles(packs, "*.pack").Length : 0);
    }

    [Fact]
    public void RetentionCarriesACommitAReusedWorkspaceNeverRetained()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string path = Path.Combine(run.Scratch, "workspace");
        PreparedWorkspace first = provider.Prepare(run.Clone, "work/reused", null, path);
        Directory.CreateDirectory(Path.Combine(path, "widget"));
        File.WriteAllText(Path.Combine(path, "widget", "one.txt"), "never retained\n");
        RunEstate.Git(path, "add", ".");
        RunEstate.Git(path, "commit", "-q", "-m", "A commit never retained");
        string unretained = RunEstate.Git(path, "rev-parse", "HEAD");

        // The workspace is reused for the next run, whose commit sits on the one never retained.
        PreparedWorkspace second = provider.Prepare(run.Clone, first.Branch, null, path);
        WorkspaceSnapshot baseline = provider.Capture(second);
        File.WriteAllText(Path.Combine(path, "widget", "two.txt"), "retained\n");
        RunEstate.Git(path, "add", ".");
        RunEstate.Git(path, "commit", "-q", "-m", "The retained commit");
        string head = RunEstate.Git(path, "rev-parse", "HEAD");
        Assert.Null(provider.CheckScope(second, baseline, ["widget/**"]).Problem);

        Assert.Null(provider.RetainForReview(second));
        Assert.Equal(head, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + second.Branch));
        Assert.Equal("commit", RunEstate.Git(run.Clone, "cat-file", "-t", unretained));
        RunEstate.Git(run.Clone, "fsck", "--connectivity-only", "--no-dangling");
    }

    [Fact]
    public void AShallowFileInAWorkspaceRefusesItsAuditAndRetention()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/shallow", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        File.WriteAllText(Path.Combine(workspace.Path, "README.md"), "outside the brief\n");
        RunEstate.Git(workspace.Path, "add", ".");
        RunEstate.Git(workspace.Path, "commit", "-q", "-m", "Outside change");
        Directory.CreateDirectory(Path.Combine(workspace.Path, "widget"));
        File.WriteAllText(Path.Combine(workspace.Path, "widget", "inside.txt"), "inside\n");
        RunEstate.Git(workspace.Path, "add", ".");
        RunEstate.Git(workspace.Path, "commit", "-q", "-m", "Inside change");
        // The agent writes a shallow file naming its head, which would hide the outside commit from the audit and the transfer.
        File.WriteAllText(Path.Combine(workspace.Path, ".git", "shallow"), RunEstate.Git(workspace.Path, "rev-parse", "HEAD") + "\n");

        string shallow = Path.Combine(workspace.Path, ".git", "shallow");
        RunScope scope = provider.CheckScope(workspace, baseline, ["widget/**"]);
        Assert.Contains("shallow file", scope.Problem, StringComparison.Ordinal);
        Assert.NotNull(provider.RetainForReview(workspace));

        // Without the file the audit sees the outside commit; a shallow file written after the audit still refuses retention.
        File.Delete(shallow);
        Assert.Contains("README.md", provider.CheckScope(workspace, baseline, ["widget/**"]).Outside);
        File.WriteAllText(shallow, RunEstate.Git(workspace.Path, "rev-parse", "HEAD") + "\n");
        Assert.Contains("shallow file", provider.RetainForReview(workspace), StringComparison.Ordinal);
        Assert.DoesNotContain("refs/heads/" + workspace.Branch, RunEstate.Git(run.Clone, "for-each-ref", "--format=%(refname)", "refs/heads"), StringComparison.Ordinal);
    }

    [Fact]
    public void AWorkspaceFetchTakesTheNamedCommitWithoutSubmoduleAdministrationOrInstall()
    {
        using var run = new RunEstate();
        string baseCommit = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(run.Clone, ".gitmodules"),
            "[submodule \"child\"]\n\tpath = child\n\turl = https://example.invalid/child\n");
        File.WriteAllText(Path.Combine(run.Clone, "package.json"), """{"name":"workspace-fixture","scripts":{"install":"unused-fixture-entry"}}""");
        RunEstate.Git(run.Clone, "add", ".gitmodules", "package.json");
        RunEstate.Git(run.Clone, "update-index", "--add", "--cacheinfo", "160000," + baseCommit + ",child");
        RunEstate.Git(run.Clone, "commit", "-qm", "Gitlink and inert install fixture");
        string named = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        RunEstate.Git(run.Clone, "tag", "extra-tag");
        RunEstate.Git(run.Clone, "commit", "--allow-empty", "-qm", "Unrequested descendant");
        string descendant = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        string child = Path.Combine(run.Clone, "child");
        Directory.CreateDirectory(child);
        File.WriteAllText(Path.Combine(child, ".git"), "gitdir: unavailable-fixture\n");
        using (FileStream large = File.Create(Path.Combine(child, "large"))) large.SetLength(AcquisitionWorkingTree.MaximumWorkingFileBytes + 1);
        Assert.True(new GitCommandAdapter().Inspect(run.Clone).Clean);

        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/named", named, Path.Combine(run.Scratch, "workspace"));

        Assert.Equal(named, workspace.Commit);
        Assert.False(Path.Exists(Path.Combine(workspace.Path, "child", ".git")));
        Assert.False(Path.Exists(Path.Combine(workspace.Path, ".git", "modules")));
        Assert.Empty(RunEstate.Git(workspace.Path, "tag", "--list"));
        Assert.NotEqual(0, WorkspaceGitCommand.Run(workspace.Path, out _, "cat-file", "-e", descendant));
        Assert.False(Path.Exists(Path.Combine(workspace.Path, "node_modules")));
    }

    [Fact]
    public void GoalStepCheckRequiresTheSameExactConfigurationReviewAsLaunch()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string goal = FlowStepRoutingTests.Run(run);
        string config = Path.Combine(run.Clone, ".git", "config");
        File.AppendAllText(config, "[future]\n\tsetting = inert-test-data\n");
        var request = new GoalStepRequest(run.Estate.OperatorId, run.Resource) { Check = true };
        Action restoreOperatorKey = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        int records = run.Estate.Load().ById.Count;

        GoalStepResponse refused = run.Service.GoalStep(goal, request);
        Assert.False(refused.Ok);
        Assert.Contains("signed review", refused.Message, StringComparison.Ordinal);
        Assert.Contains("future.setting", refused.Message, StringComparison.Ordinal);
        Assert.Equal(records, run.Estate.Load().ById.Count);
        Assert.Empty(run.Service.Runs().Runs);

        restoreOperatorKey();
        string subject = $"resource:{run.Resource}:{run.Service.Record(run.Resource)!.Hash}";
        RepositoryObservation observation = new GitCommandAdapter().Inspect(run.Clone);
        var review = RunEstate.Json($$$"""
            {"independence":"self","outcome":"pass","summary":"Read the exact configuration.","findings":[],
             "repositoryConfiguration":{"config":"{{{observation.ConfigurationHash}}}"}}
            """);
        RunEstate.Ok(run.Service.NewRecord(new("review", run.Estate.OperatorId, review, subject)));
        RunEstate.WithholdFixtureKeys(run.OperatorDevice);

        GoalStepResponse accepted = run.Service.GoalStep(goal, request);
        Assert.True(accepted.Ok, accepted.Message);
        Assert.Empty(run.Service.Runs().Runs);

        File.AppendAllText(config, "# new bytes invalidate the review\n");
        GoalStepResponse stale = run.Service.GoalStep(goal, request);
        Assert.False(stale.Ok);
        Assert.Contains("signed review", stale.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
    }

    [Fact]
    public void AnIgnoredSettingRequiresReviewOfTheExactConfigurationBytes()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string config = Path.Combine(run.Clone, ".git", "config");
        File.AppendAllText(config, "[future]\n\tsetting = inert-test-data\n");
        var adapter = new GitCommandAdapter();
        RepositoryObservation observation = adapter.Inspect(run.Clone);
        Assert.Contains("future.setting", observation.IgnoredConfiguration);

        string report = run.Report("prepare");
        RunStartRequest request = PrepareOnlyWorkspaceTests.Request(run, report);
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() =>
            provider.Prepare(run.Clone, "work/review", null, Path.Combine(run.Scratch, "workspace")));
        Assert.Contains("future.setting", refused.Message, StringComparison.Ordinal);

        string subject = $"resource:{run.Resource}:{run.Service.Record(run.Resource)!.Hash}";
        System.Text.Json.JsonElement body = RunEstate.Json($$"""
            {"independence":"self","outcome":"pass","summary":"Read the exact configuration.","findings":[],
             "repositoryConfiguration":{"config":"{{observation.ConfigurationHash}}"} }
            """);
        WriteOutcome foreign = run.Service.NewRecord(new NewRecordRequest("review", run.Estate.BuilderId, body, subject));
        Assert.False(foreign.Ok);
        Assert.Contains(foreign.Problem!.Findings, finding => finding.Code == "review.repository-configuration");
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("review", run.Estate.OperatorId, body, subject)));
        new FileKeyStore(VericairnHome.Path()).Remove(run.OperatorDevice);

        RunResponse prepared = run.Service.RunPrepare(request);
        Assert.True(prepared.Ok, prepared.Message);
        Assert.False(File.Exists(report));
        File.AppendAllText(config, "# changes the reviewed bytes without changing any setting\n");
        RunResponse stale = run.Service.RunPrepare(request);
        Assert.False(stale.Ok);
        Assert.Contains("signed review", stale.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetentionRefusesACloneBranchThatMovedOrAppeared(bool existed)
    {
        using var run = new RunEstate();
        const string branch = "work/moved";
        if (existed) RunEstate.Git(run.Clone, "branch", branch);
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, branch, null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        RunEstate.Git(workspace.Path, "commit", "--allow-empty", "-q", "-m", "Agent work");
        RunEstate.Git(run.Clone, "commit", "--allow-empty", "-q", "-m", "Concurrent operator work");
        string moved = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        RunEstate.Git(run.Clone, "update-ref", "refs/heads/" + branch, moved);
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        Assert.Contains("moved unexpectedly", provider.RetainForReview(workspace), StringComparison.Ordinal);
        Assert.Equal(moved, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + branch));
    }

    [Fact]
    public void RetentionRefusesAConflictingPackedReference()
    {
        using var run = new RunEstate();
        const string branch = "work/packed";
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, branch, null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        RunEstate.Git(workspace.Path, "commit", "--allow-empty", "-q", "-m", "Agent change");
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        RunEstate.Git(run.Clone, "branch", branch + "/child");
        RunEstate.Git(run.Clone, "pack-refs", "--all");

        Assert.Contains("a packed branch name conflicts", provider.RetainForReview(workspace), StringComparison.Ordinal);
        Assert.Equal(branch + "/child", RunEstate.Git(run.Clone, "for-each-ref", "--format=%(refname:short)", "refs/heads/work"));
        Assert.False(File.Exists(Path.Combine(run.Clone, ".git", "packed-refs.lock")));
    }

    [Fact]
    public void RetentionRequiresTheAuditedHeadAndCanBeRepeated()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/pinned", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        Assert.Contains("audit", ((IWorkspaceProvider)provider).RetainForReview(workspace), StringComparison.Ordinal);
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        RunEstate.Git(workspace.Path, "commit", "--allow-empty", "-q", "-m", "After the audit");
        Assert.Contains("changed after the scope audit", provider.RetainForReview(workspace), StringComparison.Ordinal);
        Assert.Empty(RunEstate.Git(run.Clone, "branch", "--list", workspace.Branch));
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        Assert.Null(provider.RetainForReview(workspace));
        Assert.Null(provider.RetainForReview(workspace));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABranchMoveDuringFetchCannotBeOverwritten(bool deleted)
    {
        using var run = new RunEstate();
        const string branch = "work/race";
        RunEstate.Git(run.Clone, "branch", branch);
        string? moved = null;
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand(), beforeReferenceUpdate: () =>
        {
            if (deleted) RunEstate.Git(run.Clone, "branch", "-D", branch);
            else
            {
                RunEstate.Git(run.Clone, "commit", "--allow-empty", "-q", "-m", "Concurrent move during fetch");
                moved = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
                RunEstate.Git(run.Clone, "update-ref", "refs/heads/" + branch, moved);
            }
        });
        PreparedWorkspace workspace = provider.Prepare(run.Clone, branch, null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        RunEstate.Git(workspace.Path, "commit", "--allow-empty", "-q", "-m", "Agent change");
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        Assert.Contains("guarded branch update", provider.RetainForReview(workspace), StringComparison.Ordinal);
        if (deleted) Assert.Empty(RunEstate.Git(run.Clone, "branch", "--list", branch));
        else Assert.Equal(moved, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + branch));
    }

    [Fact]
    public void RecoveryRefusesAnUnexpectedCloneBranchMoveBetweenRuns()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/between", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        Assert.Null(provider.RetainForReview(workspace));
        RunEstate.Git(run.Clone, "commit", "--allow-empty", "-q", "-m", "Operator work between runs");
        string moved = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        RunEstate.Git(run.Clone, "update-ref", "refs/heads/" + workspace.Branch, moved);
        string refusal = Assert.Throws<ProviderRefusedException>(() => new GitWorktreeWorkspaces().Prepare(run.Clone, workspace.Branch, null, workspace.Path)).Message;
        Assert.Contains("moved unexpectedly", refusal, StringComparison.Ordinal);
        Assert.Equal(moved, RunEstate.Git(run.Clone, "rev-parse", "refs/heads/" + workspace.Branch));
    }

    [Fact]
    public void PreparationCannotFollowADanglingWorkspaceLinkIntoTheClone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic-link creation requires a Windows privilege not granted by this fixture.");
        using var run = new RunEstate();
        string workspace = Path.Combine(run.Scratch, "workspace-link");
        string target = Path.Combine(run.Clone, ".git", "planted");
        Directory.CreateSymbolicLink(workspace, target);
        try
        {
            Assert.Throws<ProviderRefusedException>(() => new GitWorktreeWorkspaces().Prepare(run.Clone, "work/link", null, workspace));
            Assert.False(Directory.Exists(target));
        }
        finally { File.Delete(workspace); }
    }

    [Fact]
    public void AFailedPreparationLeavesNoPartialWorkspaceAndCanBeRetried()
    {
        using var run = new RunEstate();
        const string branch = "work/retry";
        string reference = Path.Combine(run.Clone, ".git", "refs", "heads", "work", "retry");
        Directory.CreateDirectory(Path.GetDirectoryName(reference)!);
        // A damaged clone can name a commit whose object is missing. Failure must not publish an empty checkout.
        File.WriteAllText(reference, new string('1', 40) + "\n");
        string root = Path.Combine(run.Scratch, "workspaces");
        string path = Path.Combine(root, "workspace");
        var provider = new GitWorktreeWorkspaces();
        Assert.Throws<ProviderRefusedException>(() => provider.Prepare(run.Clone, branch, null, path, root));
        Assert.False(Directory.Exists(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        File.Delete(reference);
        PreparedWorkspace workspace = provider.Prepare(run.Clone, branch, null, path, root);
        Assert.False(workspace.Reused);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "README.md")));
        Assert.Equal(RunEstate.Git(run.Clone, "rev-parse", "HEAD"), workspace.Commit);
    }

    [Fact]
    public void ReopeningAndCleaningAnIndependentWorkspacePreservesItsSettledBranch()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/recover", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot baseline = provider.Capture(workspace);
        RunEstate.Git(workspace.Path, "commit", "--allow-empty", "-q", "-m", "Retain this commit");
        File.WriteAllText(Path.Combine(workspace.Path, "uncommitted.txt"), "keep this too");
        var reopened = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace recovered = reopened.Prepare(run.Clone, workspace.Branch, null, workspace.Path);
        Assert.True(recovered.Reused);
        Assert.True(File.Exists(Path.Combine(recovered.Path, "uncommitted.txt")));
        Assert.NotEqual(workspace.Commit, recovered.Commit);
        Assert.Null(provider.CheckScope(workspace, baseline, ["**"]).Problem);
        Assert.Null(provider.RetainForReview(workspace));
        // Cleanup is the operator's, after preserving uncommitted files. No worktree registration needs removal.
        WorkspaceCleanup.Delete(workspace.Path);
        PreparedWorkspace fresh = reopened.Prepare(run.Clone, workspace.Branch, null, workspace.Path);
        Assert.False(fresh.Reused);
        Assert.Equal(recovered.Commit, fresh.Commit);
        Assert.Single(RunEstate.Git(run.Clone, "worktree", "list", "--porcelain").Split("worktree ", StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALegacyWorkspaceIsRecognizedPreservedAndRecreatedAfterOperatorCleanup(bool outsideRoot)
    {
        using var run = new RunEstate();
        string old = Path.Combine(run.Scratch, "legacy");
        RunEstate.Git(run.Clone, "worktree", "add", "-b", "work/legacy", old);
        RunEstate.Git(old, "commit", "--allow-empty", "-q", "-m", "Legacy work");
        string head = RunEstate.Git(old, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(old, "uncommitted.txt"), "preserve before cleanup");
        var provider = new GitWorktreeWorkspaces();
        string root = outsideRoot ? Path.Combine(run.Scratch, "new-root") : run.Scratch;
        string path = Path.Combine(root, "workspace");
        string refusal = Assert.Throws<ProviderRefusedException>(() => provider.Prepare(run.Clone, "work/legacy", null, path, root)).Message;
        Assert.Contains("legacy linked worktree", refusal, StringComparison.Ordinal);
        Assert.Contains("git worktree remove", refusal, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(old, "uncommitted.txt")));
        File.Move(Path.Combine(old, "uncommitted.txt"), Path.Combine(run.Scratch, "saved.txt"));
        RunEstate.Git(run.Clone, "worktree", "remove", old);
        PreparedWorkspace fresh = provider.Prepare(run.Clone, "work/legacy", null, path, root);
        Assert.Equal(head, fresh.Commit);
        Assert.True(Directory.Exists(Path.Combine(fresh.Path, ".git")));
    }

    [Fact]
    public void AWorkerRunCommitsLocallyAndFetchesItsSettledBranch()
    {
        using var run = new RunEstate();
        RunResponse started = run.Start("generic", "workspace-commit", run.Report("committing"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        RunObservedState? observed = new RunDirectory(run.Service.Session.Manifest.Estate, started.Run).Read();
        Assert.Equal("observed-success", observed?.Settled);
        Assert.Null(observed?.Problem);
        Assert.Equal("observed-success", settled.Status);
        Assert.Null(settled.Scope!.Problem);
        Assert.Equal(0, settled.Scope.OutsideCount);
        Assert.DoesNotContain(settled.Signals ?? [], signal => signal.Summary.Contains("not fetched", StringComparison.Ordinal) || signal.Summary.Contains("not retained", StringComparison.Ordinal));
        Assert.Equal("permitted work", RunEstate.Git(run.Clone, "show", "work/w-1:widget/permitted.txt"));
        Assert.Equal("main", RunEstate.Git(run.Clone, "branch", "--show-current"));
        Assert.Empty(RunEstate.Git(run.Clone, "status", "--porcelain"));
    }

    [Fact]
    public void APostSettlementTransferRefusalIsVisibleWithoutChangingTheSettlement()
    {
        using var run = new RunEstate();
        run.Service.Providers.Register(new HookedLauncher(new ReportedLauncher(new GenericLauncher()),
            command: () => RunEstate.Git(run.Clone, "branch", "work/w-1")));
        RunResponse started = run.Start("generic", "workspace-commit", run.Report("refused-transfer"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal("observed-success", settled.Status);
        RunSignal refusal = Assert.Single(settled.Signals!, s => s.Summary.Contains("moved unexpectedly", StringComparison.Ordinal));
        Assert.Equal("warning", refusal.Severity);
        Assert.DoesNotContain(run.Scratch, refusal.Summary, StringComparison.Ordinal);
        Assert.Equal(RunEstate.Git(run.Clone, "rev-parse", "HEAD"), RunEstate.Git(run.Clone, "rev-parse", "work/w-1"));
        run.Reopen();
        Assert.Contains(run.Row(started.Run).Signals!, s => s.Summary == refusal.Summary);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void CodexWritableRootsNeverIncludeTheRegisteredClone()
    {
        using var run = new RunEstate();
        PreparedWorkspace workspace = new GitWorktreeWorkspaces().Prepare(run.Clone, "work/sandbox", null, Path.Combine(run.Scratch, "workspace"));
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        var context = new LaunchContext(workspace.Path, "Commit the permitted change.", "brief.md", "mcp.json", ["vericairn"], empty, empty, empty,
            Execution: RunEstate.Json("""{"requested":{"model":"model-a","effort":"high"}}"""));
        IReadOnlyList<string> command = new CodexLauncher().Command(context);
        Assert.Equal(workspace.Path, command[command.ToList().IndexOf("--cd") + 1]);
        Assert.Equal("workspace-write", command[command.ToList().IndexOf("--sandbox") + 1]);
        Assert.DoesNotContain("--add-dir", command);
        Assert.DoesNotContain(command, value => value.Contains(run.Clone, StringComparison.Ordinal));
        string writable = Assert.Single(command, value => value.Contains("writable_roots", StringComparison.Ordinal));
        const string prefix = "sandbox_workspace_write={writable_roots=";
        Assert.StartsWith(prefix, writable, StringComparison.Ordinal);
        int end = writable.IndexOf(']', prefix.Length) + 1;
        Assert.Equal([Path.Combine(workspace.Path, ".git")], System.Text.Json.JsonSerializer.Deserialize<string[]>(writable[prefix.Length..end])!);
        Assert.Equal(",exclude_tmpdir_env_var=true,exclude_slash_tmp=true}", writable[end..]);
        Assert.True(Directory.Exists(Path.Combine(workspace.Path, ".git")));
    }
}
