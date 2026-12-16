// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    [Fact]
    public void CaseDistinctEffectiveHooksPreventInstallationEvenWhenDefaultHooksAreAbsent()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        (string hooks, string alternate) = CaseDistinctHooks(probe);
        Directory.Move(hooks, Path.Combine(probe.Root, "initial-hooks"));
        SetEffectiveHooks(probe, probe.Repository, alternate);
        string launcher = GuardLauncher(probe);

        GitPushGuardHooks.Location shadowed = GitPushGuardHooks.Locate(probe.Repository);
        var refusal = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.Install(shadowed, probe.Root, "repository", [launcher], keepExisting: false));
        Assert.Contains("core.hooksPath", refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(hooks));
        Assert.Empty(Directory.EnumerateFileSystemEntries(alternate));

        probe.Git("config", "--local", "--unset", "core.hooksPath");
        GitPushGuardHooks.Location unshadowed = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(unshadowed, probe.Root, "repository", [launcher], keepExisting: false);
        Assert.True(File.Exists(Path.Combine(hooks, GitPushGuardShim.Hook)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(alternate));
    }

    [Fact]
    public void DoctorRejectsCaseDistinctEffectiveHooksAndDoesNotRepairEitherDirectory()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        (string hooks, string alternate) = CaseDistinctHooks(probe);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [launcher], keepExisting: false);
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher],
            repair: false, expectedIdentity: location.Identity).State);
        string shim = Path.Combine(hooks, GitPushGuardShim.Hook);
        byte[] installed = File.ReadAllBytes(shim);
        SetEffectiveHooks(probe, probe.Repository, alternate);

        foreach (bool repair in new[] { false, true })
        {
            GitPushGuardHooks.Finding finding = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher],
                repair, expectedIdentity: location.Identity);
            Assert.Equal("missing", finding.State);
            Assert.Contains("core.hooksPath", finding.Detail, StringComparison.Ordinal);
        }
        Assert.Equal(installed, File.ReadAllBytes(shim));
        Assert.Empty(Directory.EnumerateFileSystemEntries(alternate));
    }

    [Fact]
    public void LinkedWorktreeRejectsItsCaseDistinctEffectiveHooksWhileTheCloneRemainsGuarded()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        var (_, alternate) = CaseDistinctHooks(probe);
        string linked = Path.Combine(probe.Root, "linked");
        probe.Git("worktree", "add", "--detach", linked);
        probe.Git("config", "--local", "extensions.worktreeConfig", "true");
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [launcher], keepExisting: false);
        GitPushGuardHooks.RequirePresent(linked, probe.Repository, location.Identity, probe.Root, "repository", [launcher]);

        SetEffectiveHooks(probe, linked, alternate, "--worktree");

        GitPushGuardHooks.RequirePresent(probe.Repository, probe.Repository, location.Identity, probe.Root, "repository", [launcher]);
        var refusal = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.RequirePresent(linked, probe.Repository, location.Identity, probe.Root, "repository", [launcher]));
        Assert.Contains("core.hooksPath", refusal.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACaseDistinctCheckoutCannotBorrowTheRegisteredClonesGuard()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string parent = Directory.CreateDirectory(Path.Combine(probe.Root, "case-sensitive")).FullName;
        EnableWindowsCaseSensitivity(probe, parent);
        string registered = Path.Combine(parent, "Clone");
        string other = Path.Combine(parent, "clone");
        probe.Git("clone", "--no-hardlinks", "--", probe.Repository, registered);
        RequireIndependentName(other);
        probe.Git("clone", "--no-hardlinks", "--", probe.Repository, other);

        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(registered);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [launcher], keepExisting: false);
        SetEffectiveHooks(probe, other, location.Hooks);
        GitPushGuardHooks.RequirePresent(registered, registered, location.Identity, probe.Root, "repository", [launcher]);
        var refusal = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.RequirePresent(other, registered, location.Identity, probe.Root, "repository", [launcher]));
        Assert.Contains("does not share", refusal.InnerException!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("installed")]
    [InlineData("replacement")]
    [InlineData("removal")]
    public void WindowsCaseDistinctEstatesCannotShareAGuardOrItsRecovery(string phase)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This test exercises case-sensitive Windows directories.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string parent = Directory.CreateDirectory(Path.Combine(probe.Root, "estates")).FullName;
        EnableWindowsCaseSensitivity(probe, parent);
        string estate = Directory.CreateDirectory(Path.Combine(parent, "Estate")).FullName;
        string other = Path.Combine(parent, "estate");
        RequireIndependentName(other);
        Directory.CreateDirectory(other);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string launcher = GuardLauncher(probe);
        const string repository = "repository";
        string shim = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);

        if (phase == "replacement")
        {
            Assert.Throws<InvalidOperationException>(() =>
                GitPushGuardHooks.Install(clone, estate, repository, [launcher], keepExisting: false,
                    checkpoint: stage =>
                    {
                        if (stage == "staging") throw new InvalidOperationException("fixture interruption");
                    }));
            Assert.Throws<ProviderRefusedException>(() =>
                GitPushGuardHooks.CheckInstall(clone, other, repository, keepExisting: false));
            Assert.False(File.Exists(shim));
            GitPushGuardHooks.Install(clone, estate, repository, [launcher], keepExisting: false);
            Assert.True(File.Exists(shim));
            return;
        }

        GitPushGuardHooks.Install(clone, estate, repository, [launcher], keepExisting: false);
        byte[] installed = File.ReadAllBytes(shim);
        if (phase == "installed")
        {
            Assert.Throws<ProviderRefusedException>(() =>
                GitPushGuardHooks.CheckInstall(clone, other, repository, keepExisting: false));
            GitPushGuardHooks.CheckInstall(clone, estate, repository, keepExisting: false);
            Assert.Equal(installed, File.ReadAllBytes(shim));
            return;
        }

        string? evidence = null;
        Assert.Throws<InvalidOperationException>(() =>
            GitPushGuardHooks.Remove(clone, estate, repository, begin: plan => evidence = plan,
                publish: () => throw new InvalidOperationException("fixture interruption")));
        Assert.NotNull(evidence);
        Assert.False(File.Exists(shim));
        Assert.Throws<ProviderRefusedException>(() => GitPushGuardHooks.Remove(clone, other, repository, evidence));
        bool completed = false;
        GitPushGuardHooks.Remove(clone, estate, repository, evidence, publish: () => completed = true);
        Assert.True(completed);
        Assert.False(File.Exists(shim));
    }

    [Fact]
    public void AnEstateRootAliasIsAcceptedOnlyForTheSameDirectory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This fixture uses a Unix directory alias.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string estate = Directory.CreateDirectory(Path.Combine(probe.Root, "estate")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(probe.Root, "other-estate")).FullName;
        string alias = Path.Combine(probe.Root, "estate-alias");
        Directory.CreateSymbolicLink(alias, estate);
        try
        {
            GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
            string launcher = GuardLauncher(probe);
            GitPushGuardHooks.Install(clone, estate, "repository", [launcher], keepExisting: false);
            GitPushGuardHooks.CheckInstall(clone, alias, "repository", keepExisting: false);
            Directory.Delete(alias);
            Directory.CreateSymbolicLink(alias, other);
            Assert.Throws<ProviderRefusedException>(() =>
                GitPushGuardHooks.CheckInstall(clone, alias, "repository", keepExisting: false));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public void OnePhysicalHooksDirectoryCanBeVerifiedThroughACaseAlias()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string administration = Path.Combine(probe.Repository, ".git");
        string hooks = Directory.CreateDirectory(Path.Combine(administration, "hooks")).FullName;
        string alias = Path.Combine(administration, "HOOKS");
        if (!Directory.Exists(alias)) Assert.Skip("This test needs a case alias for an existing directory.");
        Directory.Move(hooks, Path.Combine(probe.Root, "initial-hooks"));
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [launcher], keepExisting: false);
        Assert.True(File.Exists(Path.Combine(hooks, GitPushGuardShim.Hook)));

        ConfigureEffectiveHooks(probe, probe.Repository, alias, "--local");
        string reported = probe.Git("rev-parse", "--path-format=absolute", "--git-path", "hooks");
        using (var expected = RegularFileHandle.OpenUnredirectedRoot(hooks, windowsRelativeEntries: true))
        using (var effective = RegularFileHandle.OpenUnredirectedRoot(reported, windowsRelativeEntries: true))
            Assert.Equal(expected.Identity, effective.Identity);
        location = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [launcher], keepExisting: false);
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher],
            repair: false, expectedIdentity: location.Identity).State);
        GitPushGuardHooks.RequirePresent(probe.Repository, probe.Repository, location.Identity, probe.Root, "repository", [launcher]);
    }

    private static (string Default, string Alternate) CaseDistinctHooks(RepositoryProgramProbe probe)
    {
        string administration = Path.Combine(probe.Repository, ".git");
        if (OperatingSystem.IsWindows())
        {
            // The Windows flag must be set while the directory is empty.
            string temporary = Path.Combine(probe.Root, "original-administration");
            Directory.Move(administration, temporary);
            Directory.CreateDirectory(administration);
            EnableWindowsCaseSensitivity(probe, administration);
            foreach (FileSystemInfo entry in new DirectoryInfo(temporary).EnumerateFileSystemInfos())
                if (entry is DirectoryInfo directory) directory.MoveTo(Path.Combine(administration, entry.Name));
                else File.Move(entry.FullName, Path.Combine(administration, entry.Name));
        }

        string hooks = Directory.CreateDirectory(Path.Combine(administration, "hooks")).FullName;
        string alternate = Path.Combine(administration, "HOOKS");
        RequireIndependentName(alternate);
        Directory.CreateDirectory(alternate);
        return (hooks, alternate);
    }

    private static void RequireIndependentName(string alternate)
    {
        if (!OperatingSystem.IsWindows() && Directory.Exists(alternate))
            Assert.Skip("This test needs independent case-distinct directory names.");
        Assert.False(Directory.Exists(alternate));
    }

    private static void EnableWindowsCaseSensitivity(RepositoryProgramProbe probe, string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        var start = new ProcessStartInfo("fsutil")
        {
            WorkingDirectory = probe.Root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        foreach (string argument in new[] { "file", "setCaseSensitiveInfo", path, "enable" })
            start.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.StandardError + result.StandardOutput);
    }

    private static string GuardLauncher(RepositoryProgramProbe probe)
    {
        string launcher = Path.Combine(probe.Root, "guard-launcher");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        return launcher;
    }

    private static void SetEffectiveHooks(RepositoryProgramProbe probe, string checkout, string path, string scope = "--local")
    {
        ConfigureEffectiveHooks(probe, checkout, path, scope);
        string effective = probe.Git("-C", checkout, "rev-parse", "--path-format=absolute", "--git-path", "hooks");
        Assert.Equal(Path.GetFileName(path), Path.GetFileName(effective));
    }

    private static void ConfigureEffectiveHooks(RepositoryProgramProbe probe, string checkout, string path, string scope)
        => probe.Git("-C", checkout, "config", scope, "core.hooksPath", path.Replace('\\', '/'));
}
