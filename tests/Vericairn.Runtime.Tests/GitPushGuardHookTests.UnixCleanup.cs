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
    private const string CleanupFixtureRoot = "VERICAIRN_TEST_SNAPSHOT_CLEANUP_ROOT";

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    public void UnixSnapshotCleanupPreservesTheHookResult(int exitCode)
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "This fixture uses the private Unix snapshot.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string launcher = GuardLauncher(probe);
        Executable(hook, "#!/bin/sh\nprintf retained > \"${0%/*}/sibling\"\n"
            + $"printf '%s' \"$0\" > {QuotePipePath(probe.Marker)}\nexit {exitCode}\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        ProcessResult result = RunSavedFixture(probe, probe.Repository, hook, Path.Combine(probe.Repository, "README.md"),
            "origin", PipeAddress);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains("guard.cleanup", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("the clone's hooks directory and current temporary root", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("a different temporary root is retried when that root is used again", result.StandardError, StringComparison.Ordinal);
        string snapshot = Path.GetDirectoryName(File.ReadAllText(probe.Marker))!;
        Assert.Equal("retained", File.ReadAllText(Path.Combine(snapshot, "sibling")));
        string foreign = snapshot[..^32] + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, ".vericairn-snapshot"), "unrelated fixture");
        try
        {
            Assert.Equal("present", GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false).State);
            Assert.False(Directory.Exists(snapshot));
            Assert.True(Directory.Exists(foreign));
        }
        finally { Directory.Delete(foreign, recursive: true); }
    }

    [Theory]
    [InlineData("group")]
    [InlineData("all")]
    [InlineData("0660")]
    public void UnixSharedCloneRefusesInstallationAndDoctorReportsIt(string sharing)
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "This fixture checks Unix shared checkout configuration.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        probe.Git("config", "--local", "core.sharedRepository", sharing);

        GitPushGuardHooks.Location shared = GitPushGuardHooks.Locate(probe.Repository);
        ProviderRefusedException error = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.Install(shared, probe.Root, "repository", [launcher], keepExisting: false));
        Assert.Contains("shares its Git administration", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(hook));
        GitPushGuardHooks.Finding report = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: true);
        Assert.Equal("missing", report.State);
        Assert.Equal(error.Message, report.Detail);
    }

    [Fact]
    public void UnixDoctorReportsAPreviouslyInstalledGuardInASharedClone()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This fixture checks Unix shared checkout permissions.");
            return;
        }

        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
        UnixFileMode original = File.GetUnixFileMode(clone.Hooks);
        File.SetUnixFileMode(clone.Hooks, original | UnixFileMode.GroupWrite);
        try
        {
            GitPushGuardHooks.Finding report = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: true);
            Assert.Equal("missing", report.State);
            Assert.Contains("shares its Git administration", report.Detail, StringComparison.Ordinal);
        }
        finally { File.SetUnixFileMode(clone.Hooks, original); }
    }

    [Theory]
    [InlineData("mode")]
    [InlineData("Darwin ACL")]
    [InlineData("POSIX ACL")]
    public void UnixGuardRefusesOtherAccountsReadAndSearchAccess(string grant)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This fixture checks Unix directory access.");
            return;
        }
        Assert.SkipWhen(grant == "Darwin ACL" && !OperatingSystem.IsMacOS(), "This row uses macOS extended ACLs.");
        Assert.SkipWhen(grant == "POSIX ACL" && !OperatingSystem.IsLinux(), "This row uses Linux POSIX ACLs.");
        const string setfacl = "/usr/bin/setfacl";
        if (grant == "POSIX ACL") Assert.SkipUnless(File.Exists(setfacl), "The Linux setfacl fixture tool is unavailable.");

        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(clone.Root, owner | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        File.SetUnixFileMode(clone.Administration, owner);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
        Assert.Equal("present", GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false).State);

        if (grant == "mode")
            File.SetUnixFileMode(clone.Administration, owner | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        else
        {
            ProcessResult acl = grant == "Darwin ACL"
                ? RunUnixFixture(probe, "/bin/chmod", "+a", "everyone allow list,search", clone.Administration)
                : RunUnixFixture(probe, setfacl, "-m", "u:65534:r-x", clone.Administration);
            Assert.SkipWhen(acl is { Outcome: ProcessOutcome.Exited, ExitCode: 1 }
                && acl.StandardError.Contains("Operation not supported", StringComparison.OrdinalIgnoreCase),
                "The fixture filesystem does not support this access control list.");
            Assert.True(acl is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, $"The ACL fixture reported {acl.Outcome}/{acl.ExitCode}.");
        }

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false));
        Assert.Contains("shares its Git administration", refusal.Message, StringComparison.Ordinal);
        GitPushGuardHooks.Finding report = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: true);
        Assert.Equal("missing", report.State);
        Assert.Equal(refusal.Message, report.Detail);
    }

    [Theory]
    [InlineData("mode")]
    [InlineData("Darwin ACL")]
    [InlineData("POSIX ACL")]
    public void UnixGuardRefusesReplaceableAdministrationInASharedCheckout(string grant)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This fixture checks Unix checkout entry permissions.");
            return;
        }
        Assert.SkipWhen(grant == "Darwin ACL" && !OperatingSystem.IsMacOS(), "This row uses macOS extended ACLs.");
        Assert.SkipWhen(grant == "POSIX ACL" && !OperatingSystem.IsLinux(), "This row uses Linux POSIX ACLs.");
        const string setfacl = "/usr/bin/setfacl";
        if (grant == "POSIX ACL") Assert.SkipUnless(File.Exists(setfacl), "The Linux setfacl fixture tool is unavailable.");

        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = GuardLauncher(probe);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode searchable = owner | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(clone.Root, searchable);
        File.SetUnixFileMode(clone.Administration, owner);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
        byte[] installed = File.ReadAllBytes(hook);

        if (grant == "mode")
        {
            const UnixFileMode writable = searchable | UnixFileMode.OtherWrite;
            File.SetUnixFileMode(clone.Root, writable | UnixFileMode.StickyBit);
            Assert.Equal("present", GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false).State);
            File.SetUnixFileMode(clone.Root, writable);
        }
        else
        {
            ProcessResult acl = grant == "Darwin ACL"
                ? RunUnixFixture(probe, "/bin/chmod", "+a", "everyone allow search,delete_child,add_subdirectory", clone.Root)
                : RunUnixFixture(probe, setfacl, "-m", "u:65534:rwx", clone.Root);
            Assert.SkipWhen(acl is { Outcome: ProcessOutcome.Exited, ExitCode: 1 }
                && acl.StandardError.Contains("Operation not supported", StringComparison.OrdinalIgnoreCase),
                "The fixture filesystem does not support this access control list.");
            Assert.True(acl is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, $"The ACL fixture reported {acl.Outcome}/{acl.ExitCode}.");
        }

        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false));
        Assert.Contains("lets them replace its directory entry", refusal.Message, StringComparison.Ordinal);
        GitPushGuardHooks.Finding report = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: true);
        Assert.Equal("missing", report.State);
        Assert.Equal(refusal.Message, report.Detail);
        Assert.Equal(installed, File.ReadAllBytes(hook));
    }

    [Fact]
    public async Task UnixDoctorRecoversTheSnapshotAfterAKilledLauncherAndLiveHook()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "This fixture uses the private Unix snapshot.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string launcher = Path.Combine(probe.Root, "fixture-launcher");
        string release = Path.Combine(probe.Root, "release-hook");
        string finished = Path.Combine(probe.Root, "hook-finished");
        string launcherPid = Path.Combine(probe.Root, "launcher-pid");
        string child = typeof(GitPushGuardHookTests).FullName + "." + nameof(UnixSnapshotLauncherChild);
        Executable(launcher, "#!/bin/sh\n"
            + $"printf '%s' \"$$\" > {QuotePipePath(launcherPid)}\n"
            + $"exec {QuotePipePath(ProgramPath.Resolve("dotnet"))} {QuotePipePath(typeof(GitPushGuardHookTests).Assembly.Location)} "
            + $"--filter-method {child}\n");
        Executable(hook, "#!/bin/sh\n"
            + $"printf '%s' \"$0\" > {QuotePipePath(probe.Marker)}\n"
            + $"n=0; while [ ! -f {QuotePipePath(release)} ] && [ \"$n\" -lt 3600 ]; do /bin/sleep 0.05; n=$((n+1)); done\n"
            + $"printf '%s' fixture > {QuotePipePath(finished)}\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
        var start = new ProcessStartInfo(hook)
        {
            UseShellExecute = false, WorkingDirectory = probe.Repository,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add("origin");
        start.ArgumentList.Add(PipeAddress);
        RepositoryProgramProbe.Allowlist(start);
        start.Environment[CleanupFixtureRoot] = probe.Root;
        using Process shim = Process.Start(start) ?? throw new InvalidOperationException("The fixture shim did not start.");
        shim.StandardInput.Close();
        CancellationToken stop = TestContext.Current.CancellationToken;
        try
        {
            string ownPath = await WaitForUnixFixtureMarker(probe.Marker, stop);
            string snapshot = Path.GetDirectoryName(ownPath)!;
            string pid = await WaitForUnixFixtureMarker(launcherPid, stop);
            using Process guard = Process.GetProcessById(int.Parse(pid, System.Globalization.CultureInfo.InvariantCulture));
            guard.Kill();
            Assert.True(shim.WaitForExit(TestTiming.HangTimeoutMilliseconds));
            Assert.NotEqual(0, shim.ExitCode);

            GitPushGuardHooks.Finding Doctor() => GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false);
            Assert.Equal("present", Doctor().State);
            Assert.True(File.Exists(ownPath), "Doctor removed the snapshot while the kept hook was still running.");
            File.WriteAllText(release, "fixture release");
            var watch = Stopwatch.StartNew();
            while (Directory.Exists(snapshot) && watch.Elapsed < TestTiming.HangTimeout)
            {
                Assert.Equal("present", Doctor().State);
                await Task.Delay(25, stop);
            }
            Assert.False(Directory.Exists(snapshot), "Doctor did not recover the killed launcher's verified snapshot.");
        }
        finally
        {
            File.WriteAllText(release, "fixture release");
            if (!shim.HasExited)
            {
                shim.Kill(entireProcessTree: true);
                shim.WaitForExit(TestTiming.HangTimeoutMilliseconds);
            }
            if (File.Exists(probe.Marker) && File.ReadAllText(probe.Marker) is { Length: > 0 } observed)
            {
                string leftover = Path.GetDirectoryName(observed)!;
                var cleanup = Stopwatch.StartNew();
                while (Directory.Exists(leftover) && cleanup.Elapsed < TimeSpan.FromSeconds(5))
                {
                    if (File.Exists(finished))
                        _ = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false);
                    await Task.Delay(25, CancellationToken.None);
                }
            }
        }
    }

    [Fact]
    public void UnixSnapshotLauncherChild()
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable(CleanupFixtureRoot) is not { } root) return;
        CancellationToken stop = TestContext.Current.CancellationToken;
        using GitPushGuardInput hook = GitPushGuardInput.Read(Console.OpenStandardInput(), stop);
        ProcessResult result = GitPushGuardHooks.RunSavedHook(Path.Combine(root, "repository"), hook, root, "repository",
            cancellationToken: stop);
        Assert.Equal(0, result.ExitCode);
    }

    private static async Task<string> WaitForUnixFixtureMarker(string path, CancellationToken stop)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TestTiming.HangTimeout)
        {
            if (File.Exists(path) && File.ReadAllText(path) is { Length: > 0 } value) return value;
            await Task.Delay(25, stop);
        }
        throw new InvalidOperationException("The fixture did not write its marker.");
    }
}
