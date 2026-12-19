// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text;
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
        const string marker = "saved-hook fixture";
        const string remoteAddress = "/an/address with a space/$literal";
        string remoteName = "inspect";
        if (OperatingSystem.IsWindows())
        {
            remoteName = "quoted ' remote & name";
            Executable(hook, "#!/bin/sh\n[ \"$VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT\" = 'saved-hook fixture' ] || exit 51\n"
                + "printf 'remote=<%s> address=<%s>\\n' \"$1\" \"$2\"; cat; exit 23\n");
        }
        else NativeSavedHookProbe.Write(hook);
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        bool verified = false;
        ProcessResult result = RunSavedFixture(probe, probe.Repository, invocation, input, remoteName, remoteAddress,
            environment: (environmentName, marker), afterVerification: () =>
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
            });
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
        Assert.Equal($"remote=<{remoteName}> address=<{remoteAddress}>\nold ref new ref\n", output);
        Assert.Equal(!OperatingSystem.IsWindows(), File.Exists(displaced));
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
        const string markerValue = "saved ' script fixture";
        const string refs = "refs/heads/a 0123 refs/heads/b 4567\nrefs/heads/c 89ab refs/heads/d cdef\n";
        File.WriteAllText(input, refs);
        Executable(hook, (interpreter is null ? string.Empty : "#!" + interpreter + "\n")
            + (interpreter == "/bin/bash" ? "[ \"$0\" = \"${BASH_SOURCE[0]}\" ] || exit 91\n" : string.Empty)
            + "[ \"$VERICAIRN_TEST_SAVED_SCRIPT_MARKER\" = \"saved ' script fixture\" ] || exit 93\n"
            + "printf 'name=<%s>\\nremote=<%s> address=<%s>\\n' \"$0\" \"$1\" \"$2\"\n"
            + "IFS= read -r first || exit 92\nprintf 'first=<%s>\\n' \"$first\"\ncat\n");

        ProcessResult control = Hook(probe.Repository, input, remoteName, remoteAddress, environment: (marker, markerValue));
        Assert.True(control is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, control.StandardError);
        string[] direct = control.StandardError.ReplaceLineEndings("\n").Split('\n', 2);
        Assert.Equal("name=<.git/hooks/pre-push>", direct[0]);
        Assert.Equal($"remote=<{remoteName}> address=<{remoteAddress}>\n"
            + "first=<refs/heads/a 0123 refs/heads/b 4567>\nrefs/heads/c 89ab refs/heads/d cdef\n", direct[1]);

        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
        byte[] active = File.ReadAllBytes(hook);
        ProcessResult chained = RunSavedFixture(probe, probe.Repository, Path.GetRelativePath(probe.Repository, hook),
            input, remoteName, remoteAddress, environment: (marker, markerValue), afterVerification: () =>
            {
                Executable(saved, "#!/bin/sh\nprintf 'in-place edit ran\\n'\nexit 22\n");
                File.Move(saved, saved + ".displaced");
                Executable(saved, "#!/bin/sh\nprintf 'replacement ran\\n'\nexit 23\n");
                Assert.Equal(active, File.ReadAllBytes(hook));
            });
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, chained.StandardError);
        string[] replayed = chained.StandardOutput.ReplaceLineEndings("\n").Split('\n', 2);
        Assert.StartsWith("name=<", replayed[0], StringComparison.Ordinal);
        string invoked = replayed[0][6..^1];
        Assert.Equal(GitPushGuardShim.Previous, Path.GetFileName(invoked));
        Assert.False(Directory.Exists(Path.GetDirectoryName(invoked)));
        Assert.Equal(direct[1], replayed[1]);
        Assert.Equal(active, File.ReadAllBytes(hook));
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
        Assert.StartsWith($"#!/bin/sh\n# vericairn push guard contract {GitPushGuardShim.Contract}\n", File.ReadAllText(hook), StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(saved));
        ProcessResult verified = RunSavedFixture(probe, probe.Repository, hook, Path.Combine(probe.Repository, "README.md"),
            remoteName, remoteAddress);
        Assert.Equal(0, verified.ExitCode);
        Assert.Equal("original\n", verified.StandardOutput.ReplaceLineEndings("\n"));

        static string ShellQuote(string text) => "'" + (OperatingSystem.IsWindows() ? text.Replace('\\', '/') : text)
            .Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("sh")]
    public void WindowsScriptDispatchReadsArgumentFieldsBeforeTheUnchangedRefBytes(string interpreter)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Hosted Windows covers the same dispatcher at its real Git boundary.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string hook = Path.Combine(probe.Repository, "saved ' [] hook");
        string header = Path.Combine(probe.Repository, "input");
        string reference = Path.Combine(probe.Repository, "observed-refs");
        string remote = new string('p', 9000) + """ tail ' " & \\""";
        const string address = """/fixture address/[match]?$literal""";
        byte[] refs = [0, 255, 10, 13, 1, 128, 0];
        byte[] arguments = Encoding.UTF8.GetBytes(remote + '\0' + address + '\0');
        File.WriteAllBytes(header,
            [.. GitPushGuardHooks.WindowsSavedScriptHeader("_=captured underscore fixture", hook, remote, address), .. refs]);
        Executable(hook, "#!/bin/" + interpreter + "\n"
            + "[ \"${_-}\" = 'captured underscore fixture' ] || exit 53\n"
            + "[ \"${REPLY-}\" = 'original reply fixture' ] || exit 51\n" + NativeSavedHookProbe.ObserveShellArguments
            + "/bin/cat > observed-refs\n");
        var start = new ProcessStartInfo("/bin/bash")
        {
            WorkingDirectory = probe.Repository, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment["REPLY"] = "original reply fixture";
        start.Environment["_"] = "dispatch input fixture";
        foreach (string argument in new[] { "-c", "/bin/cat \"$1\" | /bin/bash -c \"$2\"", "dispatch fixture",
            header, GitPushGuardHooks.WindowsSavedScriptDispatch })
            start.ArgumentList.Add(argument);

        ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, NativeSavedHookProbe.DescribeHookResult(result));
        Assert.True(arguments.SequenceEqual(File.ReadAllBytes(Path.Combine(probe.Repository, NativeSavedHookProbe.ArgumentObservation))),
            "The dispatcher changed an inert argument.");
        Assert.True(refs.SequenceEqual(File.ReadAllBytes(reference)), "The dispatcher changed the binary ref fixture.");
    }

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
        Task<ProcessResult> run = Task.Run(() => RunSavedFixture(probe, probe.Repository, hook,
            Path.Combine(probe.Repository, "README.md"), "origin", "https://example.invalid/a.git",
            cancellationToken: stop.Token), TestContext.Current.CancellationToken);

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

    private static ProcessResult RunSavedFixture(RepositoryProgramProbe probe, string directory, string shim, string input,
        string remoteName, string remoteAddress, (string Name, string Value)? environment = null, Action? afterVerification = null,
        CancellationToken? cancellationToken = null)
    {
        var start = new ProcessStartInfo();
        RepositoryProgramProbe.Allowlist(start);
        if (environment is { } marker) start.Environment[marker.Name] = marker.Value;
        CancellationToken token = cancellationToken ?? TestContext.Current.CancellationToken;
        using var transport = new MemoryStream();
        using (var writer = new StreamWriter(transport, new System.Text.UTF8Encoding(false), leaveOpen: true))
        {
            foreach (var entry in start.Environment) writer.Write(entry.Key + "=" + entry.Value + '\0');
            writer.Write('\0');
            writer.Write(shim + '\0' + SavedHookShell(probe) + '\0' + remoteName + '\0' + remoteAddress + '\0');
        }
        using (FileStream refs = File.OpenRead(input)) refs.CopyTo(transport);
        transport.WriteByte(0);
        transport.Position = 0;
        using GitPushGuardInput kept = GitPushGuardInput.Read(transport, token);
        return GitPushGuardHooks.RunSavedHook(directory, kept, probe.Root, "repository", afterVerification, token);
    }

    private static string? SavedHookShell(RepositoryProgramProbe probe)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string shell = Path.GetFullPath(Path.Combine(probe.Git("--exec-path"), "..", "..", "..", "usr", "bin", "sh.exe"));
        Assert.True(File.Exists(shell), $"Git for Windows' POSIX shell was not found at {shell}.");
        return shell;
    }
}
