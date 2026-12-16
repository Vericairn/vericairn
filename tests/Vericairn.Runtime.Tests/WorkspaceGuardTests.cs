// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public class WorkspaceGuardTests
{
    private const string UpgradeBranch = "work/upgrade-guard";
    private const string UpgradeChildRoot = "VERICAIRN_TEST_WORKSPACE_GUARD_ROOT";
    private const string UpgradeChildHome = "VERICAIRN_TEST_WORKSPACE_GUARD_HOME";
    private const string UpgradeChildStep = "VERICAIRN_TEST_WORKSPACE_GUARD_STEP";
    private const string UpgradeReady = "workspace-guard-ready";
    private const string UpgradeContender = "workspace-guard-contender";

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
        RepositoryProgramProbe.Allowlist(command);
        command.Environment["GIT_CONFIG_GLOBAL"] = config;
        const string address = "https://fixture.invalid/organization/repository.git";
        foreach (string argument in new[] { "hook", "run", "pre-push", "--", "origin", address }) command.ArgumentList.Add(argument);
        ProcessResult refusal = BoundedProcess.Run(command, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, refusal.ExitCode);
        Assert.Contains("stand-in workspace guard refused origin " + address, refusal.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, WorkspaceGitCommand.Run(workspace.Path, out _, "hook", "run", "--ignore-missing", "pre-push", "--", "origin", address));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledPrePushEventInvalidatesWorkspaceCoverage(bool settlement)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        TraditionalPrePushEvent.RequireSupport(probe);
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = provider.Prepare(run.Clone, "work/event-guard", null, Path.Combine(run.Scratch, "workspace"));
        WorkspaceSnapshot beforeDisablement = provider.Capture(workspace);
        WorkspaceGitCommand.Require(workspace.Path, "config", "--local", TraditionalPrePushEvent.Setting, "no");

        if (settlement)
        {
            _ = provider.CheckScope(workspace, beforeDisablement, []);
            Assert.Single(provider.SettlementSignals(workspace, DateTimeOffset.UtcNow), signal => signal.Code == "workspace.guard-changed");
        }
        else
        {
            var unreviewed = Assert.Throws<ProviderRefusedException>(() =>
                provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path));
            Assert.Contains("signed review of Git configuration", unreviewed.Message, StringComparison.Ordinal);
            RepositoryObservation observed = new GitCommandAdapter().Inspect(workspace.Path);
            var refusal = Assert.Throws<ProviderRefusedException>(() =>
                provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path, run.Scratch,
                    [new RepositoryConfigurationReview(observed.ConfigurationHash!, observed.WorktreeConfigurationHash)]));
            Assert.Contains(TraditionalPrePushEvent.Setting, refusal.Message, StringComparison.Ordinal);
        }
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
    public void UnixReusedPreparationRefusesASharedCheckout()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises Unix checkout sharing.");
            return;
        }
        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = LegacyWorkspace(run, provider);
        string administration = Path.Combine(workspace.Path, ".git");
        string hooks = Path.Combine(administration, "hooks");
        string config = Path.Combine(administration, "config");
        byte[] original = File.ReadAllBytes(config);
        UnixFileMode mode = File.GetUnixFileMode(hooks);
        File.SetUnixFileMode(hooks, mode | UnixFileMode.GroupWrite);
        try
        {
            ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() =>
                provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path));
            Assert.Contains("shares its Git administration", refusal.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(hooks, "pre-push")));
            Assert.Equal(original, File.ReadAllBytes(config));
        }
        finally { File.SetUnixFileMode(hooks, mode); }
    }

    [Fact]
    public void WindowsReusedPreparationRefusesASuffixedIncumbent()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Git for Windows selects the executable suffix when the extensionless hook is absent.");
            return;
        }

        using var run = new RunEstate();
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        PreparedWorkspace workspace = LegacyWorkspace(run, provider);
        string hooks = Path.Combine(workspace.Path, ".git", "hooks");
        string executable = Path.Combine(hooks, "pre-push.exe");
        NativeSavedHookProbe.Write(executable);
        byte[] original = File.ReadAllBytes(executable);
        string config = Path.Combine(workspace.Path, ".git", "config");
        byte[] originalConfig = File.ReadAllBytes(config);

        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() =>
            provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path));

        Assert.Contains("pre-push.exe", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(hooks, "pre-push")));
        Assert.Equal(original, File.ReadAllBytes(executable));
        Assert.Equal(originalConfig, File.ReadAllBytes(config));
        Assert.Equal("preserve this work", File.ReadAllText(Path.Combine(workspace.Path, "uncommitted.txt")));
    }

    [Theory]
    [InlineData("hook-published", false)]
    [InlineData("config-published", false)]
    [InlineData("hook-published", true)]
    public async Task KilledReusedPreparationCanRetryWithoutReplacingWorkspaceFiles(string step, bool differentRuntimeDirectories)
    {
        if (differentRuntimeDirectories && OperatingSystem.IsWindows())
        {
            Assert.Skip("The Unix lock is exercised across distinct runtime directories.");
            return;
        }

        using var run = new RunEstate();
        List<string> launcher = FakeHarness.ScopeCommand();
        var provider = new GitWorktreeWorkspaces(launcher);
        PreparedWorkspace workspace = LegacyWorkspace(run, provider);
        string hooks = Path.Combine(workspace.Path, ".git", "hooks");
        string config = Path.Combine(workspace.Path, ".git", "config");
        string lockPath = config + ".lock";
        byte[] before = File.ReadAllBytes(config);
        File.WriteAllText(lockPath, "another Git operation");
        Assert.Throws<ProviderRefusedException>(() => provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path));
        Assert.Equal("another Git operation", File.ReadAllText(lockPath));
        Assert.Equal(before, File.ReadAllBytes(config));
        Assert.False(File.Exists(Path.Combine(hooks, "pre-push")));
        File.Delete(lockPath);

        ProcessStartInfo start = PreparationChild(launcher, run.Scratch, step,
            differentRuntimeDirectories ? "guard-runtime-holder" : null);
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The preparation child did not start.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellation);
        Task errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellation);
        string ready = Path.Combine(run.Scratch, UpgradeReady);
        try
        {
            var wait = Stopwatch.StartNew();
            while (!File.Exists(ready) && !child.HasExited && wait.Elapsed < TimeSpan.FromSeconds(30))
                await Task.Delay(50, cancellation);
            Assert.True(File.Exists(ready) || child.HasExited, "The preparation child did not reach the selected checkpoint.");
            Assert.False(child.HasExited, child.HasExited ? $"The preparation child exited with {child.ExitCode}." : string.Empty);
            Assert.Equal(step, File.ReadAllText(ready));
            Assert.True(File.Exists(lockPath));
            Assert.True(File.Exists(Path.Combine(hooks, "pre-push")));
            Assert.Equal(step == "hook-published", before.AsSpan().SequenceEqual(File.ReadAllBytes(config)));

            if (differentRuntimeDirectories)
            {
                byte[] liveLock = File.ReadAllBytes(lockPath);
                ProcessStartInfo contender = PreparationChild(launcher, run.Scratch, UpgradeContender, "guard-runtime-contender");
                ProcessResult result = BoundedProcess.Run(contender, TestTiming.HangTimeout, cancellationToken: cancellation);
                string marker = Path.Combine(run.Scratch, UpgradeContender);
                string status = File.Exists(marker) ? File.ReadAllText(marker) : "missing";
                Assert.True(result.Outcome == ProcessOutcome.Exited && result.ExitCode == 0 && status == "busy",
                    $"The contender should stop at the administration lock. Result: {result.Outcome}/{result.ExitCode}. Marker: {status}.");
                Assert.False(child.HasExited);
                Assert.Equal(liveLock, File.ReadAllBytes(lockPath));
                Assert.Equal(before, File.ReadAllBytes(config));
            }
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
            await Task.WhenAll(output, errors).WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        }

        PreparedWorkspace reused = provider.Prepare(run.Clone, workspace.Branch, null, workspace.Path);

        Assert.True(reused.Reused);
        Assert.Equal(workspace.Commit, reused.Commit);
        Assert.False(File.Exists(lockPath));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(config)!, ".vericairn-guard-*"));
        Assert.True(File.Exists(Path.Combine(hooks, "pre-push")));
        Assert.Equal(".git/hooks", WorkspaceGitCommand.Require(workspace.Path, "config", "--local", "--get", "core.hooksPath"));
        Assert.Equal("preserve this work", File.ReadAllText(Path.Combine(workspace.Path, "uncommitted.txt")));
    }

    private static ProcessStartInfo PreparationChild(List<string> launcher, string root, string step, string? runtimeDirectory)
    {
        var start = new ProcessStartInfo(launcher[0])
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment[UpgradeChildRoot] = root;
        start.Environment[UpgradeChildHome] = VericairnHome.Path();
        start.Environment[UpgradeChildStep] = step;
        if (runtimeDirectory is not null && !OperatingSystem.IsWindows())
        {
            string path = Path.Combine(root, runtimeDirectory);
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            start.Environment["XDG_RUNTIME_DIR"] = path;
            if (OperatingSystem.IsMacOS()) start.Environment["TMPDIR"] = path;
        }
        foreach (string argument in launcher.Skip(1)) start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--filter-method");
        start.ArgumentList.Add(typeof(WorkspaceGuardTests).FullName + "." + nameof(ReusedPreparationChild));
        return start;
    }

    [Fact]
    public void ReusedPreparationChild()
    {
        if (Environment.GetEnvironmentVariable(UpgradeChildRoot) is not { } root) return;
        string step = Environment.GetEnvironmentVariable(UpgradeChildStep)!;
        string home = Environment.GetEnvironmentVariable(UpgradeChildHome)!;
        Func<string?>? original = VericairnHome.Scope;
        VericairnHome.Scope = () => home;
        try
        {
            string clone = Path.Combine(root, "widget"), workspace = Path.Combine(root, "workspace");
            if (step == UpgradeContender)
            {
                var contender = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
                string status = "entered";
                try { contender.Prepare(clone, UpgradeBranch, null, workspace); }
                catch (ProviderRefusedException exception)
                {
                    status = exception.Message.Contains("another operation is managing this clone's pre-push guard", StringComparison.Ordinal)
                        ? "busy" : "other-refusal";
                }
                File.WriteAllText(Path.Combine(root, UpgradeContender), status);
                Assert.Equal("busy", status);
                return;
            }

            var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand(), guardCheckpoint: reached =>
            {
                if (reached != step) return;
                string ready = Path.Combine(root, UpgradeReady);
                File.WriteAllText(ready + ".tmp", reached);
                File.Move(ready + ".tmp", ready);
                // The parent keeps this pipe open until it has checked the lock and killed the holder.
                _ = Console.Read();
            });
            provider.Prepare(clone, UpgradeBranch, null, workspace);
            Assert.Fail("The parent must terminate the preparation child.");
        }
        finally { VericairnHome.Scope = original; }
    }

    private static PreparedWorkspace LegacyWorkspace(RunEstate run, GitWorktreeWorkspaces provider)
    {
        PreparedWorkspace workspace = provider.Prepare(run.Clone, UpgradeBranch, null, Path.Combine(run.Scratch, "workspace"));
        File.Delete(Path.Combine(workspace.Path, ".git", "hooks", "pre-push"));
        WorkspaceGitCommand.Require(workspace.Path, "config", "--local", "--unset", "core.hooksPath");
        File.WriteAllText(Path.Combine(workspace.Path, "uncommitted.txt"), "preserve this work");
        return workspace;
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
