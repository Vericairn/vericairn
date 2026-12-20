// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string FixtureHeader = "#!/bin/bash\n"
        + "[ \"$#\" -eq 7 ] && [ \"$7\" = --run-saved-hook ] || exit 42\n"
        + "while IFS= read -r -d '' entry && [ -n \"$entry\" ]; do :; done\nunset entry\n"
        + "IFS= read -r -d '' shim && IFS= read -r -d '' shell && IFS= read -r -d '' remote && IFS= read -r -d '' address || exit 43\n";

    private const string AllowedLauncher = FixtureHeader
        + "refs=$(tr -d '\\000' && printf .) || exit 44\n"
        + "refs=${refs%.}\nprintf '%s' \"$refs\"\n"
        + "printf '%s' \"$refs\" | \"$(dirname -- \"$shim\")/pre-push.before-vericairn\" \"$remote\" \"$address\"\n";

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
        (string remoteName, string remoteAddress) = RetainedHook(hook, "printf 'before:%s:%s\\n' \"$1\" \"$2\"\ncat\n",
            "before:origin:https://example.invalid/a.git", replay: true);
        Executable(launcher, FixtureHeader
            + (OperatingSystem.IsWindows()
                ? "case \"$shim:$shell\" in [a-zA-Z]:/*:[a-zA-Z]:/*) ;; *) exit 45 ;; esac\n"
                    + "[ \"$MSYS2_ARG_CONV_EXCL\" = '*' ] || exit 46\n"
                : "[ -n \"$shim\" ] && [ -z \"$shell\" ] || exit 45\n"
                    + "[ \"$MSYS2_ARG_CONV_EXCL\" = inherited ] || exit 46\n")
            + "printf 'guard:%s:%s:%s:%s:%s:%s:%s:%s:%s\\n' \"$1\" \"$2\" \"$3\" \"$4\" \"$5\" \"$6\" -- \"$remote\" \"$address\"\n"
            + "tr -d '\\000'\nexit 2\n");
        GitPushGuardHooks.Install(location, estate, "repository", [launcher], keepExisting: true);
        string expectedEstate = OperatingSystem.IsWindows() ? estate.Replace('\\', '/') : estate;

        ProcessResult refused = Hook(probe.Repository, input, remoteName, remoteAddress, argumentConversion: "inherited");
        Assert.Equal(2, refused.ExitCode);
        Assert.Equal($"guard:changes:guard:--estate:{expectedEstate}:--repository:repository:--:{remoteName}:{remoteAddress}\na b c d\ne f g h\n",
            refused.StandardError.Replace("\r\n", "\n", StringComparison.Ordinal));

        File.WriteAllText(launcher, AllowedLauncher);
        ProcessResult allowed = Hook(probe.Repository, input, remoteName, remoteAddress);
        Assert.Equal(0, allowed.ExitCode);
        Assert.Equal("a b c d\ne f g h\nbefore:origin:https://example.invalid/a.git\na b c d\ne f g h\n",
            allowed.StandardError.Replace("\r\n", "\n", StringComparison.Ordinal));

        File.Delete(launcher);
        ProcessResult unavailable = Hook(probe.Repository, input, remoteName, remoteAddress);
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

    [Fact]
    public void MovingTheCloneChainsToItsOwnSavedHookAndLeavesTheOldPathAlone()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, AllowedLauncher);
        GitPushGuardHooks.Location original = GitPushGuardHooks.Locate(probe.Repository);
        (string remoteName, string remoteAddress) = RetainedHook(Path.Combine(original.Hooks, GitPushGuardShim.Hook),
            "printf 'the moved clone\\n'; cat", "the moved clone", replay: true);
        GitPushGuardHooks.Install(original, probe.Root, "repository", [launcher], keepExisting: true);

        string moved = Path.Combine(probe.Root, "moved clone");
        Directory.Move(probe.Repository, moved);
        Directory.CreateDirectory(original.Hooks);
        Executable(Path.Combine(original.Hooks, GitPushGuardShim.Previous), "#!/bin/sh\nprintf 'the old location\\n'\nexit 19\n");
        string input = Path.Combine(moved, "README.md");
        ProcessResult invoked = Hook(moved, input, remoteName, remoteAddress);
        Assert.Equal(0, invoked.ExitCode);
        Assert.Contains("the moved clone", invoked.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("the old location", invoked.StandardError, StringComparison.Ordinal);

        GitPushGuardHooks.Location relocated = GitPushGuardHooks.Locate(moved);
        Assert.Equal(original.Identity, relocated.Identity);
        ProcessResult saved = RunSavedFixture(probe, moved, Path.Combine(relocated.Hooks, GitPushGuardShim.Hook), input,
            remoteName, remoteAddress);
        Assert.Equal(0, saved.ExitCode);
        Assert.Contains("the moved clone", saved.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void AReplacementSavedHookWithTheSameBytesIsNotRun()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        (string remoteName, string remoteAddress) = RetainedHook(hook, "printf 'saved hook\\n'", "saved hook");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        File.Move(saved, saved + ".original");
        File.Copy(saved + ".original", saved);

        Assert.Equal("missing", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher], repair: true).State);
        Assert.Throws<ProviderRefusedException>(() => RunSavedFixture(probe, probe.Repository, hook,
            Path.Combine(probe.Repository, "README.md"), remoteName, remoteAddress));
    }

    [Fact]
    public void DoctorRefusesUnchangedBytesWhenGitCannotExecuteTheHook()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            Assert.Skip("This test needs Unix owner execute permissions under an unprivileged account.");
            return;
        }
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(location.Hooks, GitPushGuardShim.Hook);
        GitPushGuardHooks.Install(location, probe.Root, "repository", [launcher], keepExisting: false);
        byte[] unchanged = File.ReadAllBytes(hook);
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupExecute);

        ProcessResult refused = Hook(probe.Repository, Path.Combine(probe.Repository, "README.md"));
        Assert.NotEqual(0, refused.ExitCode);
        GitPushGuardHooks.Finding finding = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher], repair: false);
        Assert.Equal("missing", finding.State);
        Assert.Contains("not executable", finding.Detail, StringComparison.Ordinal);
        Assert.Equal(unchanged, File.ReadAllBytes(hook));
    }

    [Fact]
    public void DoctorAndCheckedWorktreeRefuseALauncherWithoutOwnerExecuteAccess()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            Assert.Skip("This test needs Unix owner execute permissions under an unprivileged account.");
            return;
        }
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string target = Path.Combine(probe.Root, "command");
        string launcher = Path.Combine(probe.Root, "command alias");
        Executable(target, "#!/bin/sh\nexit 0\n");
        File.CreateSymbolicLink(launcher, target);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: false);
        string worktree = Path.Combine(probe.Root, "linked");
        probe.Git("worktree", "add", "--detach", worktree, "HEAD");

        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher], repair: false).State);
        GitPushGuardHooks.RequirePresent(worktree, probe.Repository, clone.Identity, probe.Root, "repository", [launcher]);

        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupExecute);
        GitPushGuardHooks.Finding refused = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher], repair: true);
        Assert.Equal("missing", refused.State);
        Assert.Contains("current command line cannot run", refused.Detail, StringComparison.Ordinal);
        Assert.Throws<ProviderRefusedException>(() =>
            GitPushGuardHooks.RequirePresent(worktree, probe.Repository, clone.Identity, probe.Root, "repository", [launcher]));
    }

    private static ProcessResult Hook(string repository, string input, string remoteName = "origin", string remoteAddress = "https://example.invalid/a.git",
        string? argumentConversion = null, (string Name, string Value)? environment = null)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = repository, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        RepositoryProgramProbe.Allowlist(info);
        if (environment is { } marker) info.Environment[marker.Name] = marker.Value;
        if (argumentConversion is not null) info.Environment["MSYS2_ARG_CONV_EXCL"] = argumentConversion;
        foreach (string argument in new[] { "hook", "run", "--to-stdin=" + input, "pre-push", "--", remoteName, remoteAddress })
            info.ArgumentList.Add(argument);
        return BoundedProcess.Run(info, TimeSpan.FromSeconds(10));
    }

    private static void Executable(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static (string RemoteName, string RemoteAddress) RetainedHook(string path, string script, string message, bool replay = false)
    {
        if (OperatingSystem.IsWindows())
        {
            Executable(path, "#!/bin/sh\n" + script + "\n");
            return ("origin", "https://example.invalid/a.git");
        }
        NativeSavedHookProbe.Write(path);
        return (replay ? "replay" : "print", message);
    }
}
