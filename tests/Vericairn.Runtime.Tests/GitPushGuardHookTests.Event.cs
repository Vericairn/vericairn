// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PersistedPrePushDisablementPreventsEnrollingAClone(bool install)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        TraditionalPrePushEvent.RequireSupport(probe);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string launcher = GuardLauncher(probe);
        string shim = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        probe.Git("config", "--local", TraditionalPrePushEvent.Setting, "off");

        var refusal = Assert.Throws<ProviderRefusedException>(() =>
        {
            if (install) GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
            else GitPushGuardHooks.CheckInstall(clone, probe.Root, "repository", keepExisting: false);
        });
        Assert.Contains(TraditionalPrePushEvent.Setting, refusal.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(shim));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoctorHonorsPrePushEventIncludesAndLaterEnablement(bool repair)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        TraditionalPrePushEvent.RequireSupport(probe);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
        string shim = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        byte[] installed = File.ReadAllBytes(shim);
        string include = Path.Combine(probe.Root, "hook-event-config");
        File.WriteAllText(include, "[hook \"pre-push\"]\n\tenabled = false\n");
        probe.Git("config", "--local", "--add", "include.path", include.Replace('\\', '/'));
        // Git ignores an invalid Boolean without undoing an earlier valid value.
        probe.Git("config", "--local", "--add", TraditionalPrePushEvent.Setting, "unrecognized-fixture-value");

        GitPushGuardHooks.Finding disabled = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher],
            repair, expectedIdentity: clone.Identity);
        Assert.Equal("missing", disabled.State);
        Assert.Contains(TraditionalPrePushEvent.Setting, disabled.Detail, StringComparison.Ordinal);
        Assert.Equal(installed, File.ReadAllBytes(shim));
        probe.Git("config", "--local", "--add", TraditionalPrePushEvent.Setting, "yes");
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher],
            repair: false, expectedIdentity: clone.Identity).State);
    }

    [Fact]
    public void CheckedHandoffUsesTheLinkedWorktreesPrePushEventSetting()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        TraditionalPrePushEvent.RequireSupport(probe);
        string linked = Path.Combine(probe.Root, "linked");
        probe.Git("worktree", "add", "--detach", linked);
        probe.Git("config", "--local", "extensions.worktreeConfig", "true");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
        probe.Git("-C", linked, "config", "--worktree", TraditionalPrePushEvent.Setting, "0");

        GitPushGuardHooks.RequirePresent(probe.Repository, probe.Repository, clone.Identity, probe.Root, "repository", [launcher]);
        var refused = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.RequirePresent(linked, probe.Repository, clone.Identity, probe.Root, "repository", [launcher]));
        Assert.Contains(TraditionalPrePushEvent.Setting, refused.InnerException!.Message, StringComparison.Ordinal);
        probe.Git("-C", linked, "config", "--worktree", "--unset", TraditionalPrePushEvent.Setting);
        GitPushGuardHooks.RequirePresent(linked, probe.Repository, clone.Identity, probe.Root, "repository", [launcher]);
    }
}

internal static class TraditionalPrePushEvent
{
    internal const string Setting = "hook.pre-push.enabled";

    internal static void RequireSupport(RepositoryProgramProbe probe)
    {
        string hook = Path.Combine(probe.Repository, ".git", "hooks", "pre-push");
        File.WriteAllText(hook, "#!/bin/sh\nexit 42\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            Assert.Equal(42, Observe("true"));
            int? disabled = Observe("false");
            Assert.SkipWhen(disabled == 42,
                "This Git still runs traditional pre-push hooks with the event switch disabled. Use Git 2.98.0-rc2 to qualify traditional-hook event switching.");
            Assert.Equal(0, disabled);
        }
        finally { File.Delete(hook); }

        int? Observe(string value)
        {
            var start = new ProcessStartInfo("git")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = probe.Repository,
            };
            RepositoryProgramProbe.Allowlist(start);
            foreach (string argument in new[] { "-c", Setting + "=" + value, "hook", "run", "--ignore-missing", "pre-push" })
                start.ArgumentList.Add(argument);
            ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(ProcessOutcome.Exited, result.Outcome);
            return result.ExitCode;
        }
    }
}
