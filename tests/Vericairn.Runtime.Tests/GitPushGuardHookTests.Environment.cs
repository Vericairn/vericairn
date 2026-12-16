// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string FirstCommandObserved = "first-command-observed";
    private const string ExtraExport = "VERICAIRN_TEST_EXTRA_EXPORT";
    private const string OpaqueMarker = "VERICAIRN_TEST_OPAQUE_MARKER";
    private const string SetOpaqueMarker = """
        VERICAIRN_TEST_OPAQUE_MARKER=$(printf '\377q')
        export VERICAIRN_TEST_OPAQUE_MARKER
        exec /usr/bin/env -u SHLVL 'fixture-invalid=invalid identifier fixture' "$@"
        """;
    // Git for Windows ships an MSYS Perl. Query names and the fixture
    // markers there so testing a shell's entry does not cross into Win32.
    private const string InspectMsysEntry = """
        exec /usr/bin/perl -e '
            sub fail { print STDERR "$_[0]\n"; exit 51 }
            fail("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT") unless
                ($ENV{"VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT"} // "") eq "pipe fixture";
            fail("VERICAIRN_TEST_LAUNCHER_ONLY") if exists $ENV{"VERICAIRN_TEST_LAUNCHER_ONLY"};
            fail("MSYS2_ARG_CONV_EXCL") if
                (exists $ENV{"MSYS2_ARG_CONV_EXCL"}) != ($ARGV[0] eq "empty") ||
                (($ENV{"MSYS2_ARG_CONV_EXCL"} // "") ne "");
            print ($ENV{"BASH_EXECUTION_STRING"} && $ENV{"BASH_EXECUTION_STRING"} eq "shell command fixture"
                ? "shell-command-marker\n" : "shell-command-startup\n");
            print ($ENV{"PS1"} && $ENV{"PS1"} eq "shell prompt fixture"
                ? "shell-prompt-marker\n" : "shell-prompt-startup\n");
            print (($ENV{"ORIGINAL_PATH"} // "") eq "/c/vericairn-fixture-a:/c/vericairn-fixture-b"
                ? "fixture-original-path-posix\n" : "fixture-original-path-other\n");
            print (($ENV{"SHELL"} // "") eq "/c/vericairn-fixture-shell.exe"
                ? "fixture-shell-posix\n" : "fixture-shell-other\n");
            print (($ENV{"COMSPEC"} // "") eq "command fixture" && !exists($ENV{"comspec"})
                ? "fixture-command-normalized\n" : "fixture-command-other\n");
            print (($ENV{"vericairn_test_exact_case"} // "") eq "exact case fixture"
                && !exists($ENV{"VERICAIRN_TEST_EXACT_CASE"}) ? "fixture-case-exact\n" : "fixture-case-other\n");
            print (($ENV{"fixture-invalid"} // "") eq "invalid identifier fixture"
                ? "fixture-invalid-present\n" : "fixture-invalid-absent\n");
            print "$_\n" for keys %ENV;
        ' -- "$2"
        """;

    [Theory]
    [InlineData("native", false)]
    [InlineData("native", true)]
    [InlineData("bash", false)]
    [InlineData("bash", true)]
    [InlineData("sh", false)]
    [InlineData("sh", true)]
    public void FirstCommandEnvironmentReachesKeptHook(string interpreter, bool emptyConversion)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        bool windows = OperatingSystem.IsWindows();
        bool native = interpreter == "native";
        string nativePath = windows ? hook + ".exe" : hook;
        string observer = Path.Combine(probe.Root, windows ? "observe entry.exe" : "observe entry");
        NativeSavedHookProbe.Write(observer);
        NativeSavedHookProbe.ConfigureHooksPath(probe, clone.Hooks);
        string command = windows ? InspectMsysEntry : $"exec {QuotePipePath(observer)} \"$@\"";
        string setting = emptyConversion ? "empty" : "absent";
        string input = Path.Combine(probe.Root, "input");
        File.WriteAllText(input, "");

        // First observe what Git gives an executable before shell startup. Then
        // observe the first command at the same pipeline boundary as the shim.
        File.Copy(observer, nativePath);
        ProcessResult baseline = Invoke();
        if (windows) ReportStartupMarkers("Git to native", baseline, baseline.StandardError);
        Assert.True(baseline is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(baseline));
        File.Delete(nativePath);

        Executable(hook, FirstPipeline(command));
        ProcessResult entry = Invoke();
        if (windows) ReportStartupMarkers("Git to shim shell", entry, entry.StandardError);
        Assert.True(entry is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(entry));
        Assert.Contains(FirstCommandObserved, EnvironmentNames(entry.StandardError));
        Assert.Contains(ExtraExport, ExportNames(baseline.StandardError));
        AssertEnvironmentNames(baseline.StandardError, entry.StandardError, allowStartup: true);

        File.Delete(hook);
        if (native) File.Move(observer, nativePath);
        else Executable(hook, "#!/bin/" + interpreter + " -e\n" + command + "\n");

        InstallPipeProbe(probe, clone);
        ProcessResult chained = Invoke();
        string path = Path.Combine(probe.Root, "output");
        string output = File.Exists(path) ? File.ReadAllText(path) : "";
        if (windows) ReportStartupMarkers("launcher to kept " + interpreter, chained, output);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        AssertEnvironmentNames(entry.StandardError, output, allowStartup: !native);
        if (windows)
        {
            AssertStartupMarkers(baseline.StandardError, "fixture-original-path-native", "fixture-shell-native",
                "fixture-command-original", "fixture-case-exact", "fixture-invalid-present");
            AssertStartupMarkers(entry.StandardError, "fixture-original-path-posix", "fixture-shell-posix",
                "fixture-command-normalized", "fixture-case-exact", "fixture-invalid-present");
            AssertStartupMarkers(output, "fixture-original-path-posix", "fixture-shell-posix",
                "fixture-command-normalized", "fixture-case-exact", "fixture-invalid-present");
            Assert.Contains("shell-command-marker", EnvironmentNames(baseline.StandardError));
            Assert.Contains("shell-prompt-marker", EnvironmentNames(baseline.StandardError));
            Assert.Contains("shell-prompt-startup", EnvironmentNames(entry.StandardError));
            Assert.Contains("shell-prompt-startup", EnvironmentNames(output));
            string entryCommand = Assert.Single(EnvironmentNames(entry.StandardError), IsShellCommandObservation);
            string keptCommand = Assert.Single(EnvironmentNames(output), IsShellCommandObservation);
            if (native) Assert.Equal(entryCommand, keptCommand);
        }
        if (native && !windows)
            Assert.Equal(ShellLevelMarker(entry.StandardError), ShellLevelMarker(output));

        ProcessResult Invoke() => RunGitPipeProbe(probe, "inspect-environment", setting, input, emptyConversion, seedObservation: true);
    }

    [Theory]
    [InlineData("native", "equal")]
    [InlineData("native", "different")]
    [InlineData("bash", "equal")]
    [InlineData("bash", "different")]
    [InlineData("sh", "equal")]
    [InlineData("sh", "different")]
    public void WindowsKeptHooksReceiveBothCapturedCaseDistinctNames(string interpreter, string setting)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This test exercises MSYS and native Windows environment boundaries.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string seed = Path.Combine(probe.Root, "seed-msys.sh");
        // Seed the pair inside MSYS. ProcessStartInfo's Windows dictionary merges the names.
        File.WriteAllText(seed, """
            export VERICAIRN_TEST_CASE_MARKER='upper fixture'
            export vericairn_test_case_marker="$3"
            exec "$1" inspect-env "$2" < /dev/null
            """);
        const string observe = """
            upper=0 lower=0
            [ "${VERICAIRN_TEST_CASE_MARKER-}" != 'upper fixture' ] || upper=1
            case "$2" in
                equal) [ "${vericairn_test_case_marker-}" != 'upper fixture' ] || lower=1 ;;
                different) [ "${vericairn_test_case_marker-}" != 'lower fixture' ] || lower=1 ;;
                *) exit 55 ;;
            esac
            printf 'fixture-case-upper-matches=%s\nfixture-case-lower-matches=%s\n' "$upper" "$lower"
            [ "$upper" -eq 1 ] && [ "$lower" -eq 1 ]
            """;
        string[] markers = ["fixture-case-upper-matches=1", "fixture-case-lower-matches=1"];
        Executable(hook, FirstPipeline(observe));
        ProcessResult entry = Invoke();
        string entryReport = CaseReport("MSYS first command", entry, entry.StandardOutput);
        TestContext.Current.TestOutputHelper?.WriteLine(entryReport);
        Assert.True(entry is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
            && markers.All(marker => entry.StandardOutput.Contains(marker, StringComparison.Ordinal)), entryReport);

        if (interpreter == "native")
        {
            File.Delete(hook);
            string native = hook + ".exe";
            NativeSavedHookProbe.Write(native);
            // Call the OS directly with the two entries in a Unicode block, before any guarded launch.
            ProcessStartInfo start = PipeProbeStart(probe, native, opaqueMarker: false);
            start.ArgumentList.Add("start-case-markers");
            start.ArgumentList.Add(setting);
            ProcessResult control = BoundedProcess.Run(start, TestTiming.HangTimeout,
                cancellationToken: TestContext.Current.CancellationToken);
            TestContext.Current.TestOutputHelper?.WriteLine(CaseReport("independent CreateProcessW", control, control.StandardOutput));
        }
        else Executable(hook, "#!/bin/" + interpreter + "\n" + observe + "\n");
        InstallPipeProbe(probe, clone);
        ProcessResult chained = Invoke();
        string output = Path.Combine(probe.Root, "output");
        string observations = File.Exists(output) ? File.ReadAllText(output) : "";
        string diagnostics = Path.Combine(probe.Root, "pipe-diagnostics");
        string keptExit = File.Exists(diagnostics) ? File.ReadAllText(diagnostics) : "No kept-hook exit observation.";
        string keptReport = CaseReport("kept " + interpreter, chained, observations) + " " + keptExit;
        TestContext.Current.TestOutputHelper?.WriteLine(keptReport);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
            && markers.All(marker => observations.Contains(marker, StringComparison.Ordinal)), keptReport);

        ProcessResult Invoke()
        {
            ProcessStartInfo start = PipeProbeStart(probe, SavedHookShell(probe)!, opaqueMarker: false);
            foreach (string argument in new[] { seed.Replace('\\', '/'), hook.Replace('\\', '/'),
                setting, setting == "different" ? "lower fixture" : "upper fixture" })
                start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
        }

        static string CaseReport(string boundary, ProcessResult result, string observation) =>
            $"{boundary} {PipeProbeFailure(result)} upper matched={observation.Contains("fixture-case-upper-matches=1", StringComparison.Ordinal)}"
            + $" lower matched={observation.Contains("fixture-case-lower-matches=1", StringComparison.Ordinal)}.";
    }

    [Fact]
    public void KeptUnixHookReceivesOpaqueEnvironmentBytes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows supplies a native Unicode environment block.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        NativeSavedHookProbe.Write(hook);
        string input = Path.Combine(probe.Root, "input");
        File.WriteAllText(input, "");

        ProcessResult direct = RunGitPipeProbe(probe, "inspect-opaque", "absent", input, opaqueMarker: true);
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));
        Assert.Contains("opaque-marker-present", EnvironmentNames(direct.StandardError));

        InstallPipeProbe(probe, clone);
        ProcessResult chained = RunGitPipeProbe(probe, "inspect-opaque", "absent", input, opaqueMarker: true);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        Assert.Contains("opaque-marker-present", EnvironmentNames(File.ReadAllText(Path.Combine(probe.Root, "output"))));
    }

    [Theory]
    [InlineData("bash", true)]
    [InlineData("dash", false)]
    public void UnixFirstCommandMatchesTheSelectedPosixShell(string interpreter, bool exportsShellLevel)
    {
        string program = "/bin/" + interpreter;
        Assert.SkipUnless(!OperatingSystem.IsWindows() && File.Exists(program), "The Unix shell is unavailable.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string observer = Path.Combine(probe.Root, "observe environment");
        NativeSavedHookProbe.Write(observer);
        string posixShell = Path.Combine(probe.Root, "sh");
        // Bash chooses POSIX startup when invoked with the name sh.
        File.CreateSymbolicLink(posixShell, program);
        try
        {
            Executable(hook, FirstPipeline($"exec {QuotePipePath(observer)} \"$@\""));

            ProcessResult direct = Invoke();
            Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));
            Assert.Contains("opaque-marker-present", EnvironmentNames(direct.StandardOutput));
            Assert.Equal(exportsShellLevel, EnvironmentNames(direct.StandardOutput).Contains("SHLVL"));
            Assert.Contains(exportsShellLevel ? "fixture-invalid-present" : "fixture-invalid-absent",
                EnvironmentNames(direct.StandardOutput));

            File.Move(observer, hook, overwrite: true);
            InstallPipeProbe(probe, clone);
            ProcessResult chained = Invoke();
            Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
            string output = File.ReadAllText(Path.Combine(probe.Root, "output"));
            AssertEnvironmentNames(direct.StandardOutput, output);
            Assert.Contains(exportsShellLevel ? "fixture-invalid-present" : "fixture-invalid-absent", EnvironmentNames(output));
        }
        finally { File.Delete(posixShell); }

        ProcessResult Invoke()
        {
            ProcessStartInfo start = PipeProbeStart(probe, posixShell, opaqueMarker: true);
            foreach (string argument in new[] { hook, "inspect-opaque", "absent" })
                start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
        }
    }

    private static string FirstPipeline(string command) => "#!/bin/sh\n{\n( " + command
        + $"\n) && printf '%s\\n' '{FirstCommandObserved}'\n}} | /bin/cat\n";

    private static void AssertStartupMarkers(string output, params string[] expected)
    {
        string[] observations = EnvironmentNames(output).Where(IsStartupObservation).ToArray();
        foreach (string marker in expected)
            Assert.True(observations.Contains(marker, StringComparer.Ordinal), $"Missing comparison {marker}.");
    }

    private static void ReportStartupMarkers(string boundary, ProcessResult result, string output)
    {
        // Error text is opaque on a failed observer. Report only its exit and known comparisons.
        string markers = string.Join(", ", output.Split('\n', StringSplitOptions.TrimEntries).Where(IsStartupObservation));
        TestContext.Current.TestOutputHelper?.WriteLine($"{boundary} {PipeProbeFailure(result)} Startup comparisons: {markers}.");
    }

    private static bool IsStartupObservation(string name) => name is
        "fixture-original-path-native" or "fixture-original-path-posix" or "fixture-original-path-other"
        or "fixture-shell-native" or "fixture-shell-posix" or "fixture-shell-other"
        or "fixture-command-original" or "fixture-command-normalized" or "fixture-command-other"
        or "fixture-invalid-present" or "fixture-invalid-absent" or "fixture-case-exact" or "fixture-case-other";

    private static void AssertEnvironmentNames(string reference, string chained, bool allowStartup = false)
    {
        StringComparer comparison = StringComparer.Ordinal;
        string[] referenceNames = ExportNames(reference);
        if (allowStartup && OperatingSystem.IsWindows())
            referenceNames = referenceNames.Select(name => NativeNamesNormalizedByMsys.Contains(name, StringComparer.OrdinalIgnoreCase)
                ? name.ToUpperInvariant() : name).ToArray();
        string[] chainedNames = ExportNames(chained);
        Assert.Contains(PipeMarker, referenceNames, comparison);
        Assert.DoesNotContain(LauncherOnly, chainedNames, comparison);

        string[] addedAtStartup = OperatingSystem.IsWindows()
            ? ["PWD", "SHLVL", "TERM", "MSYSTEM", "SYSTEMROOT", "WINDIR", "BASH_EXECUTION_STRING"]
            : ["PWD", "SHLVL"];
        string[] clearedAtStartup =
        [
            "BASH", "BASHOPTS", "BASH_VERSION", "BASH_VERSINFO", "BASH_SUBSHELL", "BASH_COMMAND", "BASH_EXECUTION_STRING",
            "COMP_WORDBREAKS", "HISTCMD", "IFS", "LINENO", "OLDPWD", "OPTERR", "OPTIND",
            "POSIXLY_CORRECT", "PPID", "PS1", "PS2", "RANDOM", "SHELLOPTS",
        ];
        string[] missing = referenceNames.Except(chainedNames, comparison)
            .Except(allowStartup ? clearedAtStartup : [], comparison).Order(comparison).ToArray();
        string[] added = chainedNames.Except(referenceNames, comparison)
            .Except(allowStartup ? addedAtStartup : [], comparison).Order(comparison).ToArray();
        Assert.True(missing.Length == 0 && added.Length == 0,
            $"Missing names: {string.Join(", ", missing)}. Added names: {string.Join(", ", added)}.");
    }

    private static readonly string[] NativeNamesNormalizedByMsys =
        ["COMMONPROGRAMFILES", "COMSPEC", "MSYSTEM", "PATH", "PROGRAMFILES", "SYSTEMDRIVE", "SYSTEMROOT", "TEMP", "TMP", "WINDIR"];

    private static string[] ExportNames(string output) => EnvironmentNames(output)
        .Where(name => name != FirstCommandObserved && name != "opaque-marker-present"
            && !IsShellCommandObservation(name) && !IsShellPromptObservation(name) && !IsStartupObservation(name)
            && !name.StartsWith("shell-level-", StringComparison.Ordinal)).ToArray();

    private static bool IsShellCommandObservation(string name) => name is "shell-command-marker" or "shell-command-startup";

    private static bool IsShellPromptObservation(string name) => name is "shell-prompt-marker" or "shell-prompt-startup";

    private static string? ShellLevelMarker(string output) => EnvironmentNames(output)
        .SingleOrDefault(name => name.StartsWith("shell-level-", StringComparison.Ordinal));

    private static string[] EnvironmentNames(string output)
    {
        string[] names = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(names.All(IsObservation), "The fixture observer emitted output other than environment names and marker checks.");
        return names;

        static bool IsObservation(string name) => name is "opaque-marker-present" or FirstCommandObserved
            or "shell-level-fixture" or "shell-level-next" or "shell-level-other"
            || IsShellCommandObservation(name) || IsShellPromptObservation(name) || IsStartupObservation(name)
            || name is "fixture-invalid"
            || name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            || name.Length == 3 && name[0] == '=' && char.IsAsciiLetter(name[1]) && name[2] == ':';
    }
}
