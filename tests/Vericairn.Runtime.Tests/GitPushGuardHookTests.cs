// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed class GitPushGuardHookTests
{
    [Fact]
    public void GitRunsTheSameShimOnEveryPlatformAndOnlyChainsTheExistingHookAfterSuccess()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string estate = Path.Combine(probe.Root, "estate ' with spaces");
        Directory.CreateDirectory(estate);
        string launcher = Path.Combine(estate, "command ' with spaces");
        string input = Path.Combine(estate, "ref lines");
        File.WriteAllText(input, "a b c d\ne f g h\n");
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(location.Hooks, GitPushGuardShim.Hook);
        Executable(hook, "#!/bin/sh\nprintf 'before:%s:%s\\n' \"$1\" \"$2\"\ncat\n");
        Executable(launcher, "#!/bin/sh\nprintf 'guard:%s:%s:%s:%s:%s:%s:%s:%s:%s\\n' \"$1\" \"$2\" \"$3\" \"$4\" \"$5\" \"$6\" \"$7\" \"$8\" \"$9\"\ncat\nexit 2\n");
        GitPushGuardHooks.Install(location, estate, "repository", [launcher], keepExisting: true);
        string expectedEstate = OperatingSystem.IsWindows() ? estate.Replace('\\', '/') : estate;

        ProcessResult refused = Hook(probe.Repository, input);
        Assert.Equal(2, refused.ExitCode);
        Assert.Equal($"guard:changes:guard:--estate:{expectedEstate}:--repository:repository:--:origin:https://example.invalid/a.git\na b c d\ne f g h\n",
            refused.StandardError.Replace("\r\n", "\n", StringComparison.Ordinal));

        File.WriteAllText(launcher, "#!/bin/sh\ncat\n");
        ProcessResult allowed = Hook(probe.Repository, input);
        Assert.Equal(0, allowed.ExitCode);
        Assert.Equal("a b c d\ne f g h\nbefore:origin:https://example.invalid/a.git\na b c d\ne f g h\n",
            allowed.StandardError.Replace("\r\n", "\n", StringComparison.Ordinal));

        File.Delete(launcher);
        ProcessResult unavailable = Hook(probe.Repository, input);
        Assert.NotEqual(0, unavailable.ExitCode);
        Assert.Contains("guard.unavailable", unavailable.StandardError, StringComparison.Ordinal);
        Assert.Empty(unavailable.StandardOutput);
    }

    [Fact]
    public void RepairRewritesAnOlderLaunchPathAndPreservesAForeignHook()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string old = Path.Combine(probe.Root, "old command");
        string current = Path.Combine(probe.Root, "new command");
        Executable(current, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(location.Hooks, GitPushGuardShim.Hook);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [old], keepExisting: false);

        GitPushGuardHooks.Finding stale = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: false);
        Assert.Equal("missing", stale.State);
        Assert.Contains("stale", stale.Detail, StringComparison.Ordinal);
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: true).State);
        Assert.Equal(0, Hook(probe.Repository, Path.Combine(probe.Repository, "README.md")).ExitCode);

        string foreign = string.Join('\n', File.ReadLines(hook).Take(3)) + "\nexit 21\n";
        File.WriteAllText(hook, foreign);
        Assert.Equal("missing", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [current], repair: true).State);
        Assert.Equal(foreign, File.ReadAllText(hook));
    }

    private static ProcessResult Hook(string repository, string input)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = repository, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in new[] { "hook", "run", "--to-stdin=" + input, "pre-push", "--", "origin", "https://example.invalid/a.git" })
            info.ArgumentList.Add(argument);
        return BoundedProcess.Run(info, TimeSpan.FromSeconds(10));
    }

    private static void Executable(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
