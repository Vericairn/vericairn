// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string ReplacementChildRoot = "VERICAIRN_TEST_GUARD_REPLACEMENT_ROOT";
    private const string ReplacementChildStep = "VERICAIRN_TEST_GUARD_REPLACEMENT_STEP";
    private const string ReplacementChildRepair = "VERICAIRN_TEST_GUARD_REPLACEMENT_REPAIR";
    private const string ReplacementChildKeep = "VERICAIRN_TEST_GUARD_REPLACEMENT_KEEP";
    private const string Intent = "pre-push.vericairn-intent";
    private const string Parked = "pre-push.vericairn-parked";

    [Theory]
    [InlineData(false, "intent")]
    [InlineData(false, "preserved")]
    [InlineData(false, "published")]
    [InlineData(false, "cleaned")]
    [InlineData(true, "intent")]
    [InlineData(true, "preserved")]
    [InlineData(true, "published")]
    [InlineData(true, "cleaned")]
    public void AProcessKilledDuringReplacementLeavesAnActiveHookAndRecovers(bool repair, string step)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string old = Path.Combine(probe.Root, "old launcher");
        string current = Path.Combine(probe.Root, "new launcher");
        Executable(old, "#!/bin/sh\nexit 0\n");
        Executable(current, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [old], keepExisting: false);

        InterruptReplacement(probe, repair, step, () =>
        {
            Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md")).ExitCode);
            Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
        });

        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: false).State);
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Parked)));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
        Assert.Empty(Directory.EnumerateFiles(clone.Hooks, ".vericairn-guard-*"));
    }

    [Fact]
    public void DoctorRecoversAVerifiedParkedManagedHookWhenTheActiveNameIsMissing()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string old = Path.Combine(probe.Root, "old launcher");
        string current = Path.Combine(probe.Root, "new launcher");
        Executable(old, "#!/bin/sh\nexit 0\n");
        Executable(current, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [old], keepExisting: false);
        InterruptReplacement(probe, repair: true, "preserved", () => { });

        File.Delete(Path.Combine(clone.Hooks, GitPushGuardShim.Hook));
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: false).State);
        Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md")).ExitCode);
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Parked)));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
    }

    [Theory]
    [InlineData("intent")]
    [InlineData("preserved")]
    [InlineData("published")]
    [InlineData("cleaned")]
    public void InterruptedEnrollmentCanResumeAndRestoresTheOriginalOnRemoval(string step)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string current = Path.Combine(probe.Root, "new launcher");
        (string remote, string address) = RetainedHook(hook, "exit 0", "prior hook");
        Executable(current, "#!/bin/sh\nexit 0\n");
        byte[] original = File.ReadAllBytes(hook);

        InterruptReplacement(probe, repair: false, step, () =>
        {
            Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md"), remote, address).ExitCode);
            Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
        }, keepExisting: true);

        GitPushGuardHooks.Install(clone, probe.Root, "repository", [current], keepExisting: true);
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: false).State);
        GitPushGuardHooks.Remove(clone, probe.Root, "repository");
        Assert.Equal(original, File.ReadAllBytes(hook));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, GitPushGuardShim.Previous)));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
    }

    [Fact]
    public void CleanupPreservesAReplacementAtTheParkedNameForRecovery()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string old = Path.Combine(probe.Root, "old launcher");
        string current = Path.Combine(probe.Root, "new launcher");
        string parked = Path.Combine(clone.Hooks, Parked);
        Executable(old, "#!/bin/sh\nexit 0\n");
        Executable(current, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [old], keepExisting: false);

        Assert.Throws<IOException>(() => GitPushGuardHooks.Install(clone, probe.Root, "repository", [current],
            keepExisting: false, checkpoint: step =>
            {
                if (step != "published") return;
                File.Move(parked, parked + "-original");
                File.WriteAllText(parked, "a new file at the parked name");
            }));

        Assert.Equal("a new file at the parked name", File.ReadAllText(parked));
        Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
        Assert.Equal("missing", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: true).State);
        File.Move(parked, parked + "-replacement");
        File.Move(parked + "-original", parked);
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: true).State);
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
    }

    [Fact]
    public void ReplacementChild()
    {
        if (Environment.GetEnvironmentVariable(ReplacementChildRoot) is not { } root) return;
        string phase = Environment.GetEnvironmentVariable(ReplacementChildStep)!;
        string repository = Path.Combine(root, "repository");
        string launcher = Path.Combine(root, "new launcher");
        void Checkpoint(string step)
        {
            if (step != phase) return;
            File.WriteAllText(Path.Combine(root, "replacement-checkpoint"), step);
            Thread.Sleep(TimeSpan.FromSeconds(45));
        }
        if (Environment.GetEnvironmentVariable(ReplacementChildRepair) == "1")
            GitPushGuardHooks.Probe(repository, root, "repository", [launcher], repair: true, checkpoint: Checkpoint);
        else
            GitPushGuardHooks.Install(GitPushGuardHooks.Locate(repository), root, "repository", [launcher],
                keepExisting: Environment.GetEnvironmentVariable(ReplacementChildKeep) == "1", checkpoint: Checkpoint);
        Assert.Fail("The parent must terminate the child at the selected checkpoint.");
    }

    private static void InterruptReplacement(RepositoryProgramProbe probe, bool repair, string step, Action whileStopped, bool keepExisting = false)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(typeof(GitPushGuardHookTests).Assembly.Location);
        info.ArgumentList.Add("--filter-method");
        info.ArgumentList.Add(typeof(GitPushGuardHookTests).FullName + "." + nameof(ReplacementChild));
        info.Environment[ReplacementChildRoot] = probe.Root;
        info.Environment[ReplacementChildStep] = step;
        info.Environment[ReplacementChildRepair] = repair ? "1" : "0";
        info.Environment[ReplacementChildKeep] = keepExisting ? "1" : "0";
        using Process child = Process.Start(info)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> errors = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string ready = Path.Combine(probe.Root, "replacement-checkpoint");
        try
        {
            Assert.True(SpinWait.SpinUntil(() => File.Exists(ready) || child.HasExited, TimeSpan.FromSeconds(30)));
            if (child.HasExited) Assert.Fail(output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
            whileStopped();
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
        }
    }
}
