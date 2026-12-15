// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string ReplacementChildRoot = "VERICAIRN_TEST_GUARD_REPLACEMENT_ROOT";
    private const string ReplacementChildStep = "VERICAIRN_TEST_GUARD_REPLACEMENT_STEP";
    private const string ReplacementChildRepair = "VERICAIRN_TEST_GUARD_REPLACEMENT_REPAIR";
    private const string ReplacementChildKeep = "VERICAIRN_TEST_GUARD_REPLACEMENT_KEEP";
    private const string ReplacementChildRegister = "VERICAIRN_TEST_GUARD_REPLACEMENT_REGISTER";
    private const string SourceResource = "repository-current";
    private const string GuardRepository = "repository";
    private const string Staging = "pre-push.vericairn-staging";
    private const string Intent = "pre-push.vericairn-intent";
    private const string Parked = "pre-push.vericairn-parked";
    private static readonly string[] RegistrationCheckpoints = ["registering", "registered", "cleaned"];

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

    [Theory]
    [InlineData("staging", true)]
    [InlineData("stage-created", false)]
    [InlineData("stage-created", true)]
    [InlineData("stage-opened", true)]
    [InlineData("staged", true)]
    [InlineData("intent", true)]
    [InlineData("preserved", true)]
    [InlineData("published", true)]
    [InlineData("registering", true)]
    [InlineData("registered", true)]
    [InlineData("cleaned", true)]
    public void KilledEnrollmentRetainsTheCheckpointUntilSourceRegistrationCompletes(string step, bool existing)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        using var prior = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Location old = GitPushGuardHooks.Locate(prior.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string launcher = Path.Combine(probe.Root, "new launcher");
        string inventoryPath = Path.Combine(probe.Root, "clones.json");
        (string remote, string address) = existing
            ? RetainedHook(hook, "exit 0", "prior hook") : ("origin", "https://example.invalid/a.git");
        byte[]? original = existing ? File.ReadAllBytes(hook) : null;
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        using (var initial = new RepositoryClones.Inventory(inventoryPath))
            initial.Register(SourceResource, old.Root, GuardRepository, old.Identity);

        InterruptReplacement(probe, repair: false, step, () =>
        {
            if (existing)
                Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md"), remote, address).ExitCode);
            else
                Assert.False(File.Exists(hook));
            Assert.True(File.Exists(Path.Combine(clone.Hooks, Staging)));
        }, keepExisting: true, register: true);

        string? unverified = null;
        const string unverifiedContents = "A file placed at the unpublished stage name.";
        if (step == "stage-created")
        {
            Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
            unverified = Assert.Single(Directory.EnumerateFiles(clone.Hooks, ".vericairn-guard-*"));
            Assert.Empty(File.ReadAllBytes(unverified));
            File.Move(unverified, Path.Combine(probe.Root, "interrupted-stage"));
            File.WriteAllText(unverified, unverifiedContents);
        }

        bool registered = step is "registered" or "cleaned";
        Assert.Equal("missing", GitPushGuardHooks.Probe(clone.Root, probe.Root, GuardRepository, [launcher], repair: true).State);
        Assert.True(File.Exists(Path.Combine(clone.Hooks, Staging)));
        if (step is not ("staging" or "stage-created"))
            Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));

        using (var inventory = new RepositoryClones.Inventory(inventoryPath))
        {
            Assert.Equal(registered ? clone.Root : old.Root, Assert.Single(inventory.Known(), row => row.Registered).Path);
            Assert.Equal(registered ? old.Root : clone.Root, Assert.Single(inventory.Known(), row => !row.Registered).Path);
            Assert.Throws<ProviderRefusedException>(() => GitPushGuardHooks.Install(clone, probe.Root, GuardRepository,
                [launcher], keepExisting: true, publish: () => Assert.Fail("A different registration cannot complete enrollment."),
                registration: "another-resource"));
            RegisterGuard(inventory, clone, probe.Root, launcher);
            Assert.Equal(clone.Root, Assert.Single(inventory.Known(), row => row.Registered).Path);
            Assert.Equal(old.Root, Assert.Single(inventory.Known(), row => !row.Registered).Path);
        }

        Assert.Equal("present", GitPushGuardHooks.Probe(clone.Root, probe.Root, GuardRepository, [launcher], repair: false).State);
        Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md"), remote, address).ExitCode);
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Staging)));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
        if (unverified is null)
            Assert.Empty(Directory.EnumerateFiles(clone.Hooks, ".vericairn-guard-*"));
        else
        {
            Assert.Equal(unverified, Assert.Single(Directory.EnumerateFiles(clone.Hooks, ".vericairn-guard-*")));
            Assert.Equal(unverifiedContents, File.ReadAllText(unverified));
        }
        GitPushGuardHooks.Remove(clone, probe.Root, GuardRepository);
        if (original is null) Assert.False(File.Exists(hook));
        else Assert.Equal(original, File.ReadAllBytes(hook));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedRegistrationLeavesThePublishedHookAndCanOnlyResumeTheSameEnrollment(bool existing)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        using var prior = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Location old = GitPushGuardHooks.Locate(prior.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string launcher = Path.Combine(probe.Root, "new launcher");
        (string remote, string address) = existing
            ? RetainedHook(hook, "exit 0", "prior hook") : ("origin", "https://example.invalid/a.git");
        byte[]? original = existing ? File.ReadAllBytes(hook) : null;
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        using var inventory = new RepositoryClones.Inventory(Path.Combine(probe.Root, "clones.json"));
        inventory.Register(SourceResource, old.Root, GuardRepository, old.Identity);

        Assert.Throws<IOException>(() => RegisterGuard(inventory, clone, probe.Root, launcher,
            publish: () => throw new IOException("Registration publication failed.")));
        Assert.True(File.Exists(Path.Combine(clone.Hooks, Staging)));
        Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
        byte[] installed = File.ReadAllBytes(hook);
        Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md"), remote, address).ExitCode);
        Assert.Equal(old.Root, Assert.Single(inventory.Known(), row => row.Registered).Path);
        Assert.Equal(clone.Root, Assert.Single(inventory.Known(), row => !row.Registered).Path);
        Assert.Throws<ProviderRefusedException>(() => GitPushGuardHooks.CheckInstall(clone, probe.Root, GuardRepository,
            keepExisting: true, registration: "another-resource"));

        var checkpoints = new List<string>();
        RegisterGuard(inventory, clone, probe.Root, launcher, checkpoints.Add);
        Assert.Equal(RegistrationCheckpoints, checkpoints);
        Assert.Equal(installed, File.ReadAllBytes(hook));
        Assert.Equal(clone.Root, Assert.Single(inventory.Known(), row => row.Registered).Path);
        Assert.Equal(old.Root, Assert.Single(inventory.Known(), row => !row.Registered).Path);
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Staging)));
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
        GitPushGuardHooks.Remove(clone, probe.Root, GuardRepository);
        if (original is null) Assert.False(File.Exists(hook));
        else Assert.Equal(original, File.ReadAllBytes(hook));
    }

    [Fact]
    public void KilledEnrollmentOfAnAlreadyGuardedCloneCanFinishSourceRegistration()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        using var prior = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string launcher = Path.Combine(probe.Root, "new launcher");
        string inventoryPath = Path.Combine(probe.Root, "clones.json");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Install(clone, probe.Root, GuardRepository, [launcher], keepExisting: true);
        GitPushGuardHooks.Location old = GitPushGuardHooks.Locate(prior.Repository);
        using (var initial = new RepositoryClones.Inventory(inventoryPath))
        {
            initial.Register(SourceResource, old.Root, GuardRepository, old.Identity);
            initial.TrackGuard(GuardRepository, clone.Root, clone.Identity);
        }

        InterruptReplacement(probe, repair: false, "registering", () =>
        {
            Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
            Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md")).ExitCode);
        }, keepExisting: true, register: true);

        Assert.Equal("missing", GitPushGuardHooks.Probe(clone.Root, probe.Root, GuardRepository, [launcher], repair: false).State);
        Assert.True(File.Exists(Path.Combine(clone.Hooks, Intent)));
        using var inventory = new RepositoryClones.Inventory(inventoryPath);
        Assert.Equal(old.Root, Assert.Single(inventory.Known(), row => row.Registered).Path);
        RegisterGuard(inventory, clone, probe.Root, launcher);
        Assert.Equal(clone.Root, Assert.Single(inventory.Known(), row => row.Registered).Path);
        Assert.False(File.Exists(Path.Combine(clone.Hooks, Intent)));
    }

    private static void RegisterGuard(RepositoryClones.Inventory inventory, GitPushGuardHooks.Location clone,
        string estate, string launcher, Action<string>? checkpoint = null, Action? publish = null)
    {
        GitPushGuardHooks.CheckInstall(clone, estate, GuardRepository, keepExisting: true, registration: SourceResource);
        inventory.TrackGuard(GuardRepository, clone.Root, clone.Identity);
        GitPushGuardHooks.Install(clone, estate, GuardRepository, [launcher], keepExisting: true,
            publish: publish ?? (() => inventory.Register(SourceResource, clone.Root, GuardRepository, clone.Identity)),
            checkpoint: checkpoint, registration: SourceResource);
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
        else if (Environment.GetEnvironmentVariable(ReplacementChildRegister) == "1")
        {
            using var inventory = new RepositoryClones.Inventory(Path.Combine(root, "clones.json"));
            RegisterGuard(inventory, GitPushGuardHooks.Locate(repository), root, launcher, Checkpoint);
        }
        else
            GitPushGuardHooks.Install(GitPushGuardHooks.Locate(repository), root, "repository", [launcher],
                keepExisting: Environment.GetEnvironmentVariable(ReplacementChildKeep) == "1", checkpoint: Checkpoint);
        Assert.Fail("The parent must terminate the child at the selected checkpoint.");
    }

    private static void InterruptReplacement(RepositoryProgramProbe probe, bool repair, string step, Action whileStopped,
        bool keepExisting = false, bool register = false)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        RepositoryProgramProbe.Allowlist(info);
        info.ArgumentList.Add(typeof(GitPushGuardHookTests).Assembly.Location);
        info.ArgumentList.Add("--filter-method");
        info.ArgumentList.Add(typeof(GitPushGuardHookTests).FullName + "." + nameof(ReplacementChild));
        info.Environment[ReplacementChildRoot] = probe.Root;
        info.Environment[ReplacementChildStep] = step;
        info.Environment[ReplacementChildRepair] = repair ? "1" : "0";
        info.Environment[ReplacementChildKeep] = keepExisting ? "1" : "0";
        info.Environment[ReplacementChildRegister] = register ? "1" : "0";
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
