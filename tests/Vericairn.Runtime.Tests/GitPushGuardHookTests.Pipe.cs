// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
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
        if (OperatingSystem.IsWindows())
        {
            // The managed Process launcher supplies its own stdin pipe, independent of the replay path.
            byte[] sample = payload[..256];
            ProcessResult control = RunIndependentWindowsPipeProbe(probe, nativeHook, sample);
            string observation = PipeProbeFailure(control);
            TestContext.Current.TestOutputHelper?.WriteLine($"Independent pipe: {observation}");
            Assert.True(control is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, observation);
            AssertPipeObservation($"address=<{PipeAddress}>\n" + Convert.ToHexString(sample),
                control.StandardOutput.ReplaceLineEndings("\n"), observation);
        }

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
        string report = Path.Combine(probe.Root, "pipe-diagnostics");
        string diagnostics = File.Exists(report) ? File.ReadAllText(report) : "The replay child reported no result.";
        TestContext.Current.TestOutputHelper?.WriteLine($"Chained pipe: {diagnostics}");
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, $"{PipeProbeFailure(chained)} {diagnostics}");
        AssertPipeObservation(expected, File.ReadAllText(Path.Combine(probe.Root, "output")), diagnostics);
    }

    [Fact]
    public void WindowsVerifiedLaunchRefusesARegularFileForReplayedInput()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This fixture checks the Windows native pipe launch.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string executable = Path.Combine(probe.Root, "probe.exe");
        NativeSavedHookProbe.Write(executable);
        File.WriteAllText(probe.Marker, "fixture input");
        using var input = File.OpenHandle(probe.Marker);
        ProcessStartInfo start = PipeProbeStart(probe, executable, opaqueMarker: false);
        start.ArgumentList.Add("print");
        start.ArgumentList.Add("fixture started");
        string environment = string.Join('\0', start.Environment.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Key + "=" + entry.Value)) + "\0\0";

        ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout,
            start: info => ContainedProcess.StartVerifiedWindows(info, input, environment),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result is { Outcome: ProcessOutcome.NotStarted, Started: false }, PipeProbeFailure(result));
    }

    private static ProcessResult RunIndependentWindowsPipeProbe(RepositoryProgramProbe probe, string executable, byte[] payload)
    {
        ProcessStartInfo start = PipeProbeStart(probe, executable, opaqueMarker: false);
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        start.CreateNoWindow = true;
        start.ArgumentList.Add("inspect-pipe");
        start.ArgumentList.Add(PipeAddress);
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The independent pipe fixture did not start.");
        Task<string> output = child.StandardOutput.ReadToEndAsync();
        Task<string> error = child.StandardError.ReadToEndAsync();
        try
        {
            // A pipe can close early if the probe fails. Read its exit code and diagnostics in that case too.
            try
            {
                child.StandardInput.BaseStream.Write(payload);
                child.StandardInput.Close();
            }
            catch (IOException) { }
            if (!child.WaitForExit(TestTiming.HangTimeoutMilliseconds))
                return new(ProcessOutcome.TimedOut, true, null, "", "");
            return new(ProcessOutcome.Exited, true, child.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit(TestTiming.HangTimeoutMilliseconds);
            }
        }
    }

    private static void AssertPipeObservation(string expected, string actual, string diagnostics = "")
    {
        Assert.True(actual == expected,
            $"Expected exact fixture argument and ref bytes, got {actual.Length} characters (expected {expected.Length}). {diagnostics}");
    }

    [Fact]
    public void SavedHookPipeChild()
    {
        if (Environment.GetEnvironmentVariable(PipeChildRoot) is not { } root) return;
        Environment.SetEnvironmentVariable(LauncherOnly, "launcher fixture");
        string repository = Path.Combine(root, "repository");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using GitPushGuardInput kept = GitPushGuardInput.Read(Console.OpenStandardInput(), cancellation);
        if (Environment.GetEnvironmentVariable(ObserveArguments) == "fixture"
            && kept.Native is GitPushGuardInput.WindowsInput arguments)
            File.WriteAllBytes(Path.Combine(repository, LauncherArgumentObservation),
                Encoding.UTF8.GetBytes(arguments.RemoteName + "\0" + kept.RemoteAddress + "\0"));
        ProcessResult result = GitPushGuardHooks.RunSavedHook(repository, kept, root, "repository",
            cancellationToken: cancellation);
        File.WriteAllText(Path.Combine(root, "pipe-diagnostics"), PipeProbeFailure(result));
        File.WriteAllText(Path.Combine(root, "output"), result.StandardOutput.ReplaceLineEndings("\n"));
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(result));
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
            if (OperatingSystem.IsWindows())
            {
                start.Environment["BASH_EXECUTION_STRING"] = "shell command fixture";
                start.Environment["PS1"] = "shell prompt fixture";
                start.Environment["ORIGINAL_PATH"] = @"C:\vericairn-fixture-a;C:\vericairn-fixture-b";
                start.Environment["SHELL"] = @"C:\vericairn-fixture-shell.exe";
                start.Environment.Remove("COMSPEC");
                start.Environment["comspec"] = "command fixture";
                start.Environment["fixture-invalid"] = "invalid identifier fixture";
                start.Environment["vericairn_test_exact_case"] = "exact case fixture";
            }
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
            "fixture-argv-count", "fixture-binary-mode-failed", "fixture-stdin-first-read-failed", "fixture-stdin-read-failed",
        }.Where(name => result.StandardError.Contains(name, StringComparison.Ordinal)
            || result.StandardOutput.Contains(name, StringComparison.Ordinal)));
        string observations = string.Join(", ", result.StandardError.Split('\n', StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(fields => fields.Length == 2 && fields[0] is "fixture-stdin-win32-type" or "fixture-stdin-crt-type"
                or "fixture-stdin-posix-fifo" or "fixture-stdin-seek" or "fixture-stdin-seek-errno"
                or "fixture-stdin-seek-current" or "fixture-stdin-seek-current-errno")
            .Where(fields => long.TryParse(fields[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            .Select(fields => fields[0] + "=" + fields[1]));
        return $"{NativeSavedHookProbe.DescribeHookResult(result)}. Reported markers: {markers}. Pipe observations: {observations}.";
    }

    private static string QuotePipePath(string path) => "'" + path.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
