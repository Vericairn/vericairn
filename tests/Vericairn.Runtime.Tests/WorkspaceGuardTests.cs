// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public class WorkspaceGuardTests
{
    [Fact]
    public void GitRunsTheWorkspaceGuardDespiteTheGlobalHooksPath()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.PrepareClean(run.Clone, "work/guard", null,
            Path.Combine(run.Scratch, "workspace with spaces 'and quotes'"), run.Scratch);
        string config = Path.Combine(run.Scratch, "global-config");
        File.WriteAllText(config, "[core]\n\thooksPath = .git/global-hooks\n");
        Assert.Equal(".git/hooks", RunEstate.Git(workspace.Path, "config", "--local", "--get", "core.hooksPath"));
        Assert.False(File.Exists(Path.Combine(run.Clone, ".git", "hooks", "pre-push")));

        var command = new ProcessStartInfo("git")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = workspace.Path,
        };
        command.Environment["GIT_CONFIG_GLOBAL"] = config;
        const string address = "https://fixture.invalid/organization/repository.git";
        foreach (string argument in new[] { "hook", "run", "pre-push", "--", "origin", address }) command.ArgumentList.Add(argument);
        ProcessResult refusal = BoundedProcess.Run(command, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, refusal.ExitCode);
        Assert.Contains("stand-in workspace guard refused origin " + address, refusal.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, WorkspaceGitCommand.Run(workspace.Path, out _, "hook", "run", "--ignore-missing", "pre-push", "--", "origin", address));
    }

    [Fact]
    public void PrepareOnlyGuardsAnOlderWorkspaceWithoutReplacingItsFiles()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/upgrade-guard", null, Path.Combine(run.Scratch, "workspace"));
        string hook = Path.Combine(workspace.Path, ".git", "hooks", "pre-push");
        if (File.Exists(hook))
        {
            File.Delete(hook);
            RunEstate.Git(workspace.Path, "config", "--local", "--unset", "core.hooksPath");
        }
        string saved = Path.Combine(workspace.Path, "uncommitted.txt");
        File.WriteAllText(saved, "preserve this work");

        PreparedWorkspace reused = provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path);

        Assert.True(reused.Reused);
        Assert.Equal(workspace.Commit, reused.Commit);
        Assert.True(File.Exists(hook));
        Assert.Equal(".git/hooks", RunEstate.Git(workspace.Path, "config", "--local", "--get", "core.hooksPath"));
        Assert.Equal("preserve this work", File.ReadAllText(saved));
    }

    [Fact]
    public void PrepareOnlyPreservesAnExistingWorkspaceWithAStaleGuard()
    {
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/old-guard", null, Path.Combine(run.Scratch, "workspace"));
        string hook = Path.Combine(workspace.Path, ".git", "hooks", "pre-push");
        string saved = Path.Combine(workspace.Path, "uncommitted.txt");
        File.WriteAllText(saved, "preserve this work");
        File.Delete(hook);

        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() =>
            provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path));

        Assert.Contains("push guard is missing or stale", refused.Message, StringComparison.Ordinal);
        Assert.Equal("preserve this work", File.ReadAllText(saved));
    }

    [Theory]
    [InlineData("workspace-guard-missing")]
    [InlineData("workspace-guard-edited")]
    [InlineData("workspace-guard-shadowed")]
    [InlineData("workspace-guard-worktree")]
    [InlineData("workspace-guard-layout")]
    public void ChangedGuardIsRecordedAsASettlementWarning(string scenario)
    {
        using var run = new RunEstate();
        RunResponse started = run.Start("generic", scenario, run.Report(scenario));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);

        Assert.Equal("observed-success", settled.Status);
        Assert.Null(settled.Scope!.Problem);
        Assert.Equal(0, settled.Scope.OutsideCount);
        RunSignal warning = Assert.Single(settled.Signals!, s => s.Code == "workspace.guard-changed");
        Assert.Equal("warning", warning.Severity);
        Assert.DoesNotContain(run.Scratch, warning.Summary, StringComparison.Ordinal);
        Assert.Equal("permitted work", RunEstate.Git(run.Clone, "show", "work/w-1:widget/permitted.txt"));
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void UnresolvedGitCommonDirectoryProducesASettlementWarning()
    {
        using var run = new RunEstate();
        const string scenario = "workspace-guard-common";
        RunResponse started = run.Start("generic", scenario, run.Report(scenario));
        Assert.True(started.Ok, started.Message);

        RunRow settled = run.Settled(started.Run);

        RunSignal warning = Assert.Single(settled.Signals!, signal => signal.Code == "workspace.guard-changed");
        Assert.Equal("warning", warning.Severity);
        Assert.DoesNotContain(run.Scratch, warning.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnchangedGuardProducesNoWarning()
    {
        using var run = new RunEstate();
        RunResponse started = run.Start("generic", "workspace-guard-unchanged", run.Report("untouched-guard"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal("observed-success", settled.Status);
        Assert.DoesNotContain(settled.Signals!, s => s.Code == "workspace.guard-changed");
    }
}
