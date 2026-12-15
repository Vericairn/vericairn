// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    [Fact]
    public void AReplacementAfterVerificationCannotChangeTheSavedHookInvocation()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        string input = Path.Combine(probe.Root, "ref lines ' to replay");
        File.WriteAllText(input, "old ref new ref\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string invocation = OperatingSystem.IsWindows() ? hook : Path.GetRelativePath(probe.Repository, hook);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        string displaced = saved + ".displaced";
        const string environmentName = "VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT";
        const string remoteAddress = "/an/address with a space/$literal";
        string remoteName = "inspect";
        if (OperatingSystem.IsWindows())
        {
            remoteName = "quoted ' remote & name";
            Executable(hook, "#!/bin/sh\nprintf 'remote=<%s> address=<%s>\\n' \"$1\" \"$2\"; printf '%s\\n' \"$VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT\"; cat; exit 23\n");
        }
        else NativeSavedHookProbe.Write(hook);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        bool verified = false;
        string? priorEnvironment = Environment.GetEnvironmentVariable(environmentName);
        Environment.SetEnvironmentVariable(environmentName, "inherited environment");
        try
        {
            ProcessResult result = GitPushGuardHooks.RunSavedHook(probe.Repository, invocation, input, probe.Root, "repository", remoteName,
                remoteAddress, cancellationToken: TestContext.Current.CancellationToken, afterVerification: () =>
                {
                    verified = true;
                    if (OperatingSystem.IsWindows())
                    {
                        Assert.ThrowsAny<IOException>(() => File.Move(saved, displaced));
                        Assert.ThrowsAny<IOException>(() =>
                        {
                            using var held = new FileStream(saved, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                        });
                    }
                    else
                    {
                        File.Move(saved, displaced);
                        Executable(saved, "#!/bin/sh\nprintf 'replacement ran\\n'\nexit 19\n");
                    }
                }, windowsLaunch: SavedHookLaunch(probe));
            Assert.True(verified);
            Assert.Equal(23, result.ExitCode);
            string output = result.StandardOutput.ReplaceLineEndings("\n");
            if (!OperatingSystem.IsWindows())
            {
                string[] lines = output.Split('\n', 2);
                Assert.StartsWith("argv0=<", lines[0], StringComparison.Ordinal);
                string snapshot = lines[0][7..^1];
                Assert.Equal(GitPushGuardShim.Previous, Path.GetFileName(snapshot));
                Assert.False(Directory.Exists(Path.GetDirectoryName(snapshot)));
                output = lines[1];
            }
            Assert.Equal($"remote=<{remoteName}> address=<{remoteAddress}>\ninherited environment\nold ref new ref\n", output);
            Assert.Equal(!OperatingSystem.IsWindows(), File.Exists(displaced));
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, priorEnvironment);
        }
    }

    [Theory]
    [InlineData("/bin/sh")]
    [InlineData("/bin/bash")]
    [InlineData(null)]
    public void UnixScriptsSeeTheVerifiedSavedCopyWithDirectGitInput(string? interpreter)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises Unix interpreter and snapshot execution.");
            return;
        }
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        string input = Path.Combine(probe.Root, "Git's ref lines");
        const string remoteName = "inspect ' a $literal";
        const string remoteAddress = "https://example.invalid/a b.git";
        const string marker = "VERICAIRN_TEST_SAVED_SCRIPT_MARKER";
        const string refs = "refs/heads/a 0123 refs/heads/b 4567\nrefs/heads/c 89ab refs/heads/d cdef\n";
        File.WriteAllText(input, refs);
        Executable(hook, (interpreter is null ? string.Empty : "#!" + interpreter + "\n")
            + (interpreter == "/bin/bash" ? "[ \"$0\" = \"${BASH_SOURCE[0]}\" ] || exit 91\n" : string.Empty)
            + "printf 'name=<%s>\\nremote=<%s> address=<%s>\\nmarker=<%s>\\n' \"$0\" \"$1\" \"$2\" \"$VERICAIRN_TEST_SAVED_SCRIPT_MARKER\"\n"
            + "IFS= read -r first || exit 92\nprintf 'first=<%s>\\n' \"$first\"\ncat\n");

        string? prior = Environment.GetEnvironmentVariable(marker);
        Environment.SetEnvironmentVariable(marker, "inherited ' marker");
        try
        {
            ProcessResult control = Hook(probe.Repository, input, remoteName, remoteAddress, environment: (marker, "inherited ' marker"));
            Assert.True(control is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, control.StandardError);
            string[] direct = control.StandardError.ReplaceLineEndings("\n").Split('\n', 2);
            Assert.Equal("name=<.git/hooks/pre-push>", direct[0]);
            Assert.Equal($"remote=<{remoteName}> address=<{remoteAddress}>\nmarker=<inherited ' marker>\n"
                + "first=<refs/heads/a 0123 refs/heads/b 4567>\nrefs/heads/c 89ab refs/heads/d cdef\n", direct[1]);

            GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
            byte[] active = File.ReadAllBytes(hook);
            ProcessResult chained = GitPushGuardHooks.RunSavedHook(probe.Repository, Path.GetRelativePath(probe.Repository, hook),
                input, probe.Root, "repository", remoteName, remoteAddress, afterVerification: () =>
                {
                    Executable(saved, "#!/bin/sh\nprintf 'in-place edit ran\\n'\nexit 22\n");
                    File.Move(saved, saved + ".displaced");
                    Executable(saved, "#!/bin/sh\nprintf 'replacement ran\\n'\nexit 23\n");
                    Assert.Equal(active, File.ReadAllBytes(hook));
                }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, chained.StandardError);
            string[] replayed = chained.StandardOutput.ReplaceLineEndings("\n").Split('\n', 2);
            Assert.StartsWith("name=<", replayed[0], StringComparison.Ordinal);
            string invoked = replayed[0][6..^1];
            Assert.Equal(GitPushGuardShim.Previous, Path.GetFileName(invoked));
            Assert.False(Directory.Exists(Path.GetDirectoryName(invoked)));
            Assert.Equal(direct[1], replayed[1]);
            Assert.Equal(active, File.ReadAllBytes(hook));
        }
        finally { Environment.SetEnvironmentVariable(marker, prior); }
    }

    [Fact]
    public void DoctorUpgradesThePriorContractAndKeepsTheSavedHook()
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        (string remoteName, string remoteAddress) = RetainedHook(hook, "printf 'original\\n'", "original");
        byte[] original = File.ReadAllBytes(hook);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
        string fields = File.ReadLines(hook).ElementAt(2);
        string command = ShellQuote(launcher);
        string estate = ShellQuote(probe.Root);
        string prior = $"#!/bin/sh\n# vericairn push guard contract 2\n{fields}\n"
            + (OperatingSystem.IsWindows() ? "export MSYS2_ARG_CONV_EXCL='*'\n" : string.Empty)
            + $"if [ ! -f {command} ]; then\n"
            + "    printf '%s\\n' 'guard.unavailable: the installed command line is missing. Run vericairn doctor --repair-guard.' >&2\n"
            + "    exit 1\nfi\n"
            + "umask 077\ninput=$(mktemp \"${TMPDIR:-/tmp}/vericairn-guard.XXXXXXXX\") || exit 1\n"
            + "trap 'rm -f -- \"$input\"' EXIT\ntrap 'exit 1' HUP INT TERM\ncat > \"$input\" || exit 1\nshim=$0\nsaved_input=$input\n"
            + (OperatingSystem.IsWindows() ? "shim=$(cygpath -am -- \"$shim\") || exit 1\nsaved_input=$(cygpath -am -- \"$input\") || exit 1\n" : string.Empty)
            + $"{command} changes guard --estate {estate} --repository 'repository' --run-saved-hook \"$shim\" --saved-hook-input \"$saved_input\" -- \"$@\" < \"$input\"\n";
        File.WriteAllText(hook, prior);

        GitPushGuardHooks.Finding stale = GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher], repair: false);
        Assert.Equal("missing", stale.State);
        Assert.Contains("prior contract", stale.Detail, StringComparison.Ordinal);
        Assert.Equal("present", GitPushGuardHooks.Probe(probe.Repository, probe.Root, "repository", [launcher], repair: true).State);
        Assert.StartsWith("#!/bin/sh\n# vericairn push guard contract 3\n", File.ReadAllText(hook), StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(saved));
        ProcessResult verified = GitPushGuardHooks.RunSavedHook(probe.Repository, hook, Path.Combine(probe.Repository, "README.md"),
            probe.Root, "repository", remoteName, remoteAddress, windowsLaunch: SavedHookLaunch(probe),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(0, verified.ExitCode);
        Assert.Equal("original\n", verified.StandardOutput.ReplaceLineEndings("\n"));

        static string ShellQuote(string text) => "'" + (OperatingSystem.IsWindows() ? text.Replace('\\', '/') : text)
            .Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
    }

    [Theory]
    [InlineData(@"an interior \\ pair", "\"an interior \\\\\\\\ pair\"")]
    [InlineData(@"name\with ""quote""", "\"name\\\\with \\\"quote\\\"\"")]
    [InlineData(@"interior\and trailing\", "\"interior\\\\and trailing\\\\\"")]
    public void WindowsSavedScriptArgumentsUseGitMsysQuoting(string argument, string expected)
        => Assert.Equal(expected, GitPushGuardHooks.QuoteMsysArgument(argument));

    [Fact]
    public async Task CancelingAWindowsSavedScriptEndsItsNativeChildAndReleasesTheHook()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises the Windows process job and saved-file sharing.");
            return;
        }

        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        Executable(launcher, "#!/bin/sh\nexit 0\n");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string saved = Path.Combine(clone.Hooks, GitPushGuardShim.Previous);
        string ready = Path.Combine(probe.Root, "native child");
        string childScript = Path.Combine(probe.Root, "child with spaces.ps1");
        string native = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        File.WriteAllText(childScript, "[IO.File]::WriteAllText($args[0], [string]$PID); Start-Sleep -Seconds 60");
        Executable(hook, "#!/bin/sh\n"
            + "case \"${GIT_CONFIG_PARAMETERS-}\" in *alias.vericairn-saved-hook*) exit 41 ;; esac\n"
            + $"exec {Quote(native)} -NoLogo -NoProfile -NonInteractive -File {Quote(childScript)} {Quote(ready)}\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        GitPushGuardHooks.WindowsSavedHookLaunch? shell = SavedHookLaunch(probe);
        Task<ProcessResult> run = Task.Run(() => GitPushGuardHooks.RunSavedHook(probe.Repository, hook,
            Path.Combine(probe.Repository, "README.md"), probe.Root, "repository", "origin", "https://example.invalid/a.git",
            windowsLaunch: shell, cancellationToken: stop.Token), TestContext.Current.CancellationToken);

        Process? child = null;
        try
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TestTiming.HangTimeout && !run.IsCompleted)
            {
                if (File.Exists(ready) && int.TryParse(File.ReadAllText(ready), CultureInfo.InvariantCulture, out int id))
                {
                    child = Process.GetProcessById(id);
                    break;
                }
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }
            Assert.NotNull(child);
            Assert.False(child.HasExited);
            Assert.ThrowsAny<IOException>(() => File.Move(saved, saved + ".displaced"));
            stop.Cancel();
            ProcessResult result = await run.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.Equal(ProcessOutcome.Canceled, result.Outcome);
            Assert.True(child.WaitForExit(TestTiming.HangTimeoutMilliseconds));
            File.Move(saved, saved + ".displaced");
        }
        finally
        {
            stop.Cancel();
            try { await run.WaitAsync(TestTiming.HangTimeout, CancellationToken.None); }
            finally { child?.Dispose(); }
        }

        static string Quote(string text) => "'" + text.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    private static GitPushGuardHooks.WindowsSavedHookLaunch? SavedHookLaunch(RepositoryProgramProbe probe)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string shell = Path.GetFullPath(Path.Combine(probe.Git("--exec-path"), "..", "..", "..", "usr", "bin", "sh.exe"));
        Assert.True(File.Exists(shell), $"Git for Windows' POSIX shell was not found at {shell}.");
        return new(shell, Environment.GetEnvironmentVariable("MSYS2_ARG_CONV_EXCL"));
    }
}
