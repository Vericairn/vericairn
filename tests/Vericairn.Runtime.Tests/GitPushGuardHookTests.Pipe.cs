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
    private const string PipeAddress = "https://example.invalid/a space/$literal.git";
    private const string PipeMarker = "VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT";
    private const string LauncherOnly = "VERICAIRN_TEST_LAUNCHER_ONLY";
    private const string Conversion = "MSYS2_ARG_CONV_EXCL";

    [Theory]
    [InlineData("native")]
    [InlineData("bash")]
    [InlineData("sh")]
    public void SavedHooksReceiveTheExactRefBytesThroughANonSeekablePipe(string interpreter)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string nativeHook = OperatingSystem.IsWindows() ? hook + ".exe" : hook;
        NativeSavedHookProbe.Write(nativeHook);
        NativeSavedHookProbe.ConfigureHooksPath(probe, clone.Hooks);

        // Include CR, LF, NUL and non-UTF-8 bytes. More than a pipe buffer also exercises concurrent feeding and draining.
        byte[] payload = Enumerable.Range(0, 128 * 1024).Select(i => (byte)(i % 256)).ToArray();
        string input = Path.Combine(probe.Root, "input");
        File.WriteAllBytes(input, payload);
        string expected = $"address=<{PipeAddress}>\n" + Convert.ToHexString(payload);
        ProcessResult direct = RunGitPipeProbe(probe, "inspect-control", PipeAddress, input);
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));
        AssertPipeObservation(expected, direct.StandardError.ReplaceLineEndings("\n"));

        if (interpreter != "native")
        {
            string native = Path.Combine(probe.Root, "inspect input ' bytes" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
            File.Move(nativeHook, native);
            Executable(hook, "#!/bin/" + interpreter + " -e\n"
                + "case \"$-\" in *e*) ;; *) exit 49 ;; esac\nset -f\n"
                + "case \"$0\" in */pre-push.before-vericairn) ;; *) exit 50 ;; esac\n"
                + $"exec {QuotePipePath(native)} \"$@\"\n");
        }
        InstallPipeProbe(probe, clone);
        ProcessResult chained = RunGitPipeProbe(probe, "inspect-pipe", PipeAddress, input);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        AssertPipeObservation(expected, File.ReadAllText(Path.Combine(probe.Root, "output")));
    }

    private static void AssertPipeObservation(string expected, string actual)
    {
        Assert.True(actual == expected,
            $"Expected exact fixture argument and ref bytes, got {actual.Length} characters (expected {expected.Length}).");
    }

    [Fact]
    public void SavedHookPipeChild()
    {
        if (Environment.GetEnvironmentVariable(PipeChildRoot) is not { } root) return;
        Environment.SetEnvironmentVariable(LauncherOnly, "launcher fixture");
        string repository = Path.Combine(root, "repository");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using GitPushGuardInput kept = GitPushGuardInput.Read(Console.OpenStandardInput(), cancellation);
        ProcessResult result = GitPushGuardHooks.RunSavedHook(repository, kept, root, "repository",
            cancellationToken: cancellation);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(result));
        File.WriteAllText(Path.Combine(root, "output"), result.StandardOutput.ReplaceLineEndings("\n"));
    }

    private static void InstallPipeProbe(RepositoryProgramProbe probe, GitPushGuardHooks.Location clone)
    {
        // The stand-in judge accepts the fixture input and exercises the CLI's verified chaining path.
        string launcher = Path.Combine(probe.Root, "command");
        string child = typeof(GitPushGuardHookTests).FullName + "." + nameof(SavedHookPipeChild);
        Executable(launcher, "#!/bin/sh\n"
            + $"exec {QuotePipePath(ProgramPath.Resolve("dotnet"))} {QuotePipePath(typeof(GitPushGuardHookTests).Assembly.Location)} "
            + $"--filter-method {child}\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);
    }

    private static ProcessResult RunGitPipeProbe(RepositoryProgramProbe probe, string mode, string address,
        string input, bool emptyConversion = false, bool seedObservation = false, bool opaqueMarker = false)
    {
        ProcessStartInfo start = PipeProbeStart(probe, "git", opaqueMarker);
        if (emptyConversion) start.Environment[Conversion] = "";
        if (seedObservation)
        {
            start.Environment["_"] = "observer fixture";
            start.Environment["SHLVL"] = "17";
            start.Environment[ExtraExport] = "extra export fixture";
        }
        start.ArgumentList.Add("hook");
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("--to-stdin=" + input);
        foreach (string argument in new[] { "pre-push", "--", mode, address })
            start.ArgumentList.Add(argument);
        return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
    }

    private static ProcessStartInfo PipeProbeStart(RepositoryProgramProbe probe, string program, bool opaqueMarker)
    {
        var start = new ProcessStartInfo(opaqueMarker ? "/bin/sh" : program)
        {
            WorkingDirectory = probe.Repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment[PipeChildRoot] = probe.Root;
        start.Environment[PipeMarker] = "pipe fixture";
        if (OperatingSystem.IsWindows()) start.Environment["MSYS"] = "noglob";
        if (opaqueMarker)
        {
            foreach (string argument in new[] { "-c", SetOpaqueMarker, "marker fixture", program })
                start.ArgumentList.Add(argument);
        }
        return start;
    }

    private static string PipeProbeFailure(ProcessResult result)
    {
        string markers = string.Join(", ", new[]
        {
            PipeMarker, Conversion, LauncherOnly, OpaqueMarker, FirstCommandObserved,
            "fixture-argv-count", "fixture-stdin-not-pipe", "fixture-binary-mode-failed", "fixture-stdin-read-failed",
        }.Where(name => result.StandardError.Contains(name, StringComparison.Ordinal)
            || result.StandardOutput.Contains(name, StringComparison.Ordinal)));
        return $"{NativeSavedHookProbe.DescribeHookResult(result)}. Reported markers: {markers}.";
    }

    private static string QuotePipePath(string path) => "'" + path.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
