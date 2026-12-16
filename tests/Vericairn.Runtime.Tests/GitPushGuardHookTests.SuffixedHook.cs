// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    [Theory]
    [InlineData("preserved")]
    [InlineData("published")]
    [InlineData("suffix-cleaned")]
    public void KilledWindowsEnrollmentKeepsAndRestoresASuffixedNativeHook(string step)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises Git for Windows' executable suffix fallback.");
            return;
        }

        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string executable = Path.Combine(clone.Hooks, GitPushGuardShim.HookWithExecutableSuffix);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        string launcher = Path.Combine(probe.Root, "new launcher");
        string input = Path.Combine(probe.Repository, "README.md");
        Executable(launcher, "#!/bin/sh\nexit 61\n");
        NativeSavedHookProbe.Write(executable);
        NativeSavedHookProbe.ConfigureHooksPath(probe, clone.Hooks);
        byte[] original = File.ReadAllBytes(executable);

        InterruptReplacement(probe, repair: false, step, () =>
        {
            ProcessResult active = Hook(probe.Repository, input);
            int expectedExit = step == "preserved" ? 0 : 61;
            Assert.True(active is { Outcome: ProcessOutcome.Exited } && active.ExitCode == expectedExit,
                NativeSavedHookProbe.DescribeHookResult(active));
            Assert.Equal(step == "preserved", active.StandardError.Contains("remote=<origin>", StringComparison.Ordinal));
            Assert.Equal(step != "suffix-cleaned", File.Exists(executable));
            Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
        }, keepExisting: true);

        GitPushGuardHooks.CheckInstall(clone, probe.Root, GuardRepository, keepExisting: true);
        GitPushGuardHooks.Install(clone, probe.Root, GuardRepository, [launcher], keepExisting: true);
        Assert.Equal("present", GitPushGuardHooks.Probe(clone.Root, probe.Root, GuardRepository, [launcher], repair: false).State);
        Assert.False(File.Exists(executable));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
        Assert.Equal(original, File.ReadAllBytes(saved));
        GitPushGuardHooks.Remove(clone, probe.Root, GuardRepository);
        Assert.False(File.Exists(hook));
        Assert.False(File.Exists(saved));
        Assert.Equal(original, File.ReadAllBytes(executable));
        ProcessResult restored = Hook(probe.Repository, input);
        Assert.True(restored is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, NativeSavedHookProbe.DescribeHookResult(restored));
        Assert.Contains("remote=<origin>", restored.StandardError, StringComparison.Ordinal);
    }
}
