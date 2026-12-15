// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string PipeChildRoot = "VERICAIRN_TEST_PIPE_HOOK_ROOT";
    private const string PipeChildShim = "VERICAIRN_TEST_PIPE_HOOK_SHIM";
    private const string PipeChildInput = "VERICAIRN_TEST_PIPE_HOOK_INPUT";
    private const string PipeChildShell = "VERICAIRN_TEST_PIPE_HOOK_SHELL";
    private const string PipeChildRemote = "VERICAIRN_TEST_PIPE_HOOK_REMOTE";
    private const string PipeChildAddress = "VERICAIRN_TEST_PIPE_HOOK_ADDRESS";
    private const string PipeAddress = "https://example.invalid/a space/$literal.git";
    private const string PipeMarker = "VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT";

    [Theory]
    [InlineData("native")]
    [InlineData("bash")]
    [InlineData("sh")]
    public void SavedHooksReceiveTheExactRefBytesThroughANonSeekablePipe(string interpreter)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string launcher = Path.Combine(probe.Root, "command");
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        NativeSavedHookProbe.Write(hook);

        // Include CR, LF, NUL and non-UTF-8 bytes. More than a pipe buffer also exercises concurrent feeding and draining.
        byte[] payload = Enumerable.Range(0, 128 * 1024).Select(i => (byte)(i % 256)).ToArray();
        string input = Path.Combine(probe.Root, "input");
        File.WriteAllBytes(input, payload);
        string expected = $"address=<{PipeAddress}>\n" + Convert.ToHexString(payload);
        ProcessResult direct = InvokeGit("inspect-control");
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, direct.Description);
        Assert.Equal(expected, direct.StandardError.ReplaceLineEndings("\n"));

        if (interpreter != "native")
        {
            string native = Path.Combine(probe.Root, "inspect input ' bytes" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
            File.Move(hook, native);
            Executable(hook, "#!/bin/" + interpreter + " -e\n"
                + "case \"$-\" in *e*) ;; *) exit 49 ;; esac\nset -f\n"
                + "case \"$0\" in */pre-push.before-vericairn) ;; *) exit 50 ;; esac\n"
                + $"exec {Quote(native)} \"$@\"\n");
        }
        string child = typeof(GitPushGuardHookTests).FullName + "." + nameof(SavedHookPipeChild);
        // A stand-in judge accepts the fixture's bytes and then uses the same verified chain as the CLI.
        Executable(launcher, "#!/bin/sh\n"
            + $"{PipeChildShim}=\"${{8}}\" {PipeChildInput}=\"${{10}}\" "
            + (OperatingSystem.IsWindows()
                ? $"{PipeChildShell}=\"${{12}}\" {PipeChildRemote}=\"${{16}}\" {PipeChildAddress}=\"${{17}}\" "
                : $"{PipeChildRemote}=\"${{12}}\" {PipeChildAddress}=\"${{13}}\" ")
            + $"exec {Quote(ProgramPath.Resolve("dotnet"))} {Quote(typeof(GitPushGuardHookTests).Assembly.Location)} "
            + $"--filter-method {child}\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        ProcessResult chained = InvokeGit("inspect-pipe");
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, chained.StandardError);
        Assert.Equal(expected, File.ReadAllText(Path.Combine(probe.Root, "output")));

        ProcessResult InvokeGit(string mode)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = probe.Repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            RepositoryProgramProbe.Allowlist(start);
            start.Environment[PipeChildRoot] = probe.Root;
            start.Environment[PipeMarker] = "pipe fixture";
            if (OperatingSystem.IsWindows()) start.Environment["MSYS"] = "noglob";
            foreach (string argument in new[] { "hook", "run", "--to-stdin=" + input, "pre-push", "--", mode, PipeAddress })
                start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
        }

        static string Quote(string path) => "'" + path.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    [Fact]
    public void SavedHookPipeChild()
    {
        if (Environment.GetEnvironmentVariable(PipeChildRoot) is not { } root) return;
        string repository = Path.Combine(root, "repository");
        GitPushGuardHooks.WindowsSavedHookLaunch? windows = Environment.GetEnvironmentVariable(PipeChildShell) is { } shell
            ? new(shell, null) : null;
        string shim = Environment.GetEnvironmentVariable(PipeChildShim)!;
        string input = Environment.GetEnvironmentVariable(PipeChildInput)!;
        ProcessResult result = GitPushGuardHooks.RunSavedHook(repository, shim, input, root,
            "repository", Environment.GetEnvironmentVariable(PipeChildRemote)!, Environment.GetEnvironmentVariable(PipeChildAddress)!,
            windowsLaunch: windows,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, $"Kept hook returned {result.Outcome}/{result.ExitCode}: {result.StandardError}");
        File.WriteAllText(Path.Combine(root, "output"), result.StandardOutput.ReplaceLineEndings("\n"));
    }
}
