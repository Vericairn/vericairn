// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string FirstCommandObserved = "first-command-observed";
    private const string ExtraExport = "VERICAIRN_TEST_EXTRA_EXPORT";
    private const string OpaqueMarker = "VERICAIRN_TEST_OPAQUE_MARKER";
    private const string ObserveCapture = "VERICAIRN_TEST_OBSERVE_CAPTURE";
    private const string CaptureObservation = "capture-observation";
    private const string WindowsPathControls = ".fixture-startup-paths";
    private const string StartupSeed = "shell-owned fixture";
    private static readonly string[] BashStartupEntries =
    [
        "BASH", "BASHOPTS", "BASH_VERSION", "BASH_VERSINFO", "BASH_SUBSHELL", "BASH_COMMAND", "BASH_EXECUTION_STRING",
        "COMP_WORDBREAKS", "HISTCMD", "IFS", "LINENO", "OLDPWD", "OPTERR", "OPTIND",
        "POSIXLY_CORRECT", "PPID", "PS1", "PS2", "RANDOM", "SHELLOPTS",
    ];
    private static readonly string[] MsysStartupEntries = ["PWD", "SHLVL", "TERM", "MSYSTEM", "SYSTEMROOT", "WINDIR"];
    private static readonly string[] MsysPathMarkers = ["PATH", "ORIGINAL_PATH", "SHELL", "LD_LIBRARY_PATH"];
    private static readonly string[] WindowsFixturePaths = ["HOME", "TMPDIR", "TMP", "TEMP"];
    private static readonly string[] WindowsPathComparisons = ["native", "msys", "other"];
    private static readonly string[] NativeNamesNormalizedByMsys =
        ["COMMONPROGRAMFILES", "COMSPEC", "MSYSTEM", "PATH", "PROGRAMFILES", "SYSTEMDRIVE", "SYSTEMROOT", "TEMP", "TMP", "WINDIR"];
    private const string FirstInterpreterUnderscore = """
        case "${_-}" in
            'observer fixture') printf '%s\n' fixture-underscore-seed ;;
            /usr/bin/env) printf '%s\n' fixture-underscore-env ;;
            '') printf '%s\n' fixture-underscore-empty ;;
            *) printf '%s\n' fixture-underscore-other ;;
        esac
        """;
    private const string SetOpaqueMarker = """
        VERICAIRN_TEST_OPAQUE_MARKER=$(printf '\377q')
        export VERICAIRN_TEST_OPAQUE_MARKER
        exec /usr/bin/env -u SHLVL 'fixture-invalid=invalid identifier fixture' \
            'IFS=shell-owned fixture' 'OPTIND=57' 'PPID=90000000' "$@"
        """;
    private static readonly string[] DashStartupEntries = ["IFS", "OPTIND", "PPID"];
    // Git for Windows ships an MSYS Perl. Query names and the fixture
    // markers there so testing a shell's entry does not cross into Win32.
    private static readonly string InspectMsysEntry = """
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
            print !exists($ENV{"_"}) ? "fixture-underscore-absent\n"
                : $ENV{"_"} eq "observer fixture" ? "fixture-underscore-seed\n"
                : $ENV{"_"} eq "/usr/bin/env" ? "fixture-underscore-env\n"
                : $ENV{"_"} eq "" ? "fixture-underscore-empty\n" : "fixture-underscore-other\n";
            for my $name (qw(__BASH_ENTRIES__)) {
                my $value = $ENV{$name};
                my $expected = $name eq "BASHOPTS" || $name eq "SHELLOPTS" ? ""
                    : $name eq "PS1" ? "shell prompt fixture"
                    : $name eq "BASH_EXECUTION_STRING" ? "shell command fixture" : "__STARTUP_SEED__";
                my $comparison = !defined($value) ? "absent" : $value eq $expected ? "seed" : "initialized";
                print "fixture-shell-entry-$name-$comparison\n";
            }
            for my $name (qw(__MSYS_PATHS__)) {
                my $value = $ENV{$name} // "";
                my $marker = $name eq "SHELL" ? "vericairn-fixture-shell.exe" : "vericairn-fixture-a";
                my $matched = $value =~ m{(?:^|:)/[a-z]/[^:]*\Q$marker\E(?:$|:)}i;
                print "fixture-msys-path-$name-", $matched ? "posix\n" : "other\n";
            }
            open my $controls, "<:raw", ".fixture-startup-paths" or fail("fixture-startup-paths");
            for my $name (qw(__WINDOWS_PATHS__)) {
                my $record = <$controls>;
                fail("fixture-startup-paths") unless defined $record;
                chomp $record;
                my ($control, $native, $msys) = split /\t/, $record;
                fail("fixture-startup-paths") unless $control eq $name && defined $msys;
                my $value = $ENV{$name} // "";
                my $comparison = $value eq $native ? "native" : $value eq $msys ? "msys" : "other";
                print "fixture-path-$name-$comparison-", length($value), "\n";
            }
            print (($ENV{"!X:"} // "") eq "X:\\fixture-drive"
                ? "fixture-drive-entry-matches\n" : "fixture-drive-entry-other\n");
            print "$_\n" for keys %ENV;
        ' -- "$2"
        """
        .Replace("__BASH_ENTRIES__", string.Join(' ', BashStartupEntries), StringComparison.Ordinal)
        .Replace("__STARTUP_SEED__", StartupSeed, StringComparison.Ordinal)
        .Replace("__MSYS_PATHS__", string.Join(' ', MsysPathMarkers), StringComparison.Ordinal)
        .Replace("__WINDOWS_PATHS__", string.Join(' ', WindowsFixturePaths), StringComparison.Ordinal);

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
        if (windows) WriteWindowsPathControls(probe, emptyConversion);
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
        else Executable(hook, "#!/bin/" + interpreter + " -e\n"
            + (windows ? FirstInterpreterUnderscore + "\n" : "") + command + "\n");

        ProcessResult direct = native ? baseline : Invoke();
        if (windows) ReportStartupMarkers("Git to direct " + interpreter, direct, direct.StandardError);
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));

        InstallPipeProbe(probe, clone);
        ProcessResult chained = Invoke();
        string path = Path.Combine(probe.Root, "output");
        string output = File.Exists(path) ? File.ReadAllText(path) : "";
        if (windows) ReportStartupMarkers("launcher to kept " + interpreter, chained, output);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        if (!windows) AssertEnvironmentNames(entry.StandardError, output, allowStartup: !native);
        if (windows)
        {
            string captured = File.ReadAllText(Path.Combine(probe.Root, CaptureObservation));
            ReportStartupMarkers("production shim capture", chained, captured);
            AssertEnvironmentNames(entry.StandardError, captured);
            AssertWindowsStartupEntries(probe.Repository, baseline.StandardError, entry.StandardError, captured,
                direct.StandardError, output, native);
            string capturedUnderscore = Assert.Single(EnvironmentNames(captured), IsUnderscoreObservation);
            Assert.True(capturedUnderscore is "fixture-underscore-seed" or "fixture-underscore-env",
                "The production capture did not contain an expected underscore marker.");
            Assert.Contains(capturedUnderscore, EnvironmentNames(entry.StandardError));
            if (native)
            {
                AssertEnvironmentNames(captured, output);
                Assert.Contains(capturedUnderscore, EnvironmentNames(output));
            }
            else
            {
                // The shell's first expansion sees its imported _, while its own exec of
                // Perl can omit that entry. Compare the Perl boundary against direct Git.
                string[] directUnderscore = EnvironmentNames(direct.StandardError).Where(IsUnderscoreObservation).ToArray();
                string[] keptUnderscore = EnvironmentNames(output).Where(IsUnderscoreObservation).ToArray();
                Assert.Equal(2, directUnderscore.Length);
                Assert.Equal(2, keptUnderscore.Length);
                Assert.Equal("fixture-underscore-seed", directUnderscore[0]);
                Assert.Equal(capturedUnderscore, keptUnderscore[0]);
                Assert.Equal(directUnderscore[1], keptUnderscore[1]);
                AssertEnvironmentNames(direct.StandardError, output, allowStartup: true);
                AssertEnvironmentNames(captured, output, allowStartup: true, omitInterpreterUnderscore: true);
            }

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
            string controlReport = CaseReport("independent CreateProcessW", control, control.StandardOutput);
            TestContext.Current.TestOutputHelper?.WriteLine(controlReport);
            Assert.True(control is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
                && markers.All(marker => control.StandardOutput.Contains(marker, StringComparison.Ordinal)), controlReport);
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

    [Theory]
    [InlineData("native")]
    [InlineData("bash")]
    [InlineData("sh")]
    public void KeptUnixHookReceivesOpaqueEnvironmentBytes(string interpreter)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows supplies a native Unicode environment block.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        if (interpreter == "native") NativeSavedHookProbe.Write(hook);
        else
        {
            string observer = Path.Combine(probe.Root, "observe opaque bytes");
            NativeSavedHookProbe.Write(observer);
            Executable(hook, "#!/bin/" + interpreter + "\n"
                + "[ \"${VERICAIRN_TEST_OPAQUE_MARKER-}\" = \"$(printf '\\377q')\" ] || exit 53\n"
                + $"exec {QuotePipePath(observer)} \"$@\"\n");
        }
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
            Assert.Contains("PWD", ExportNames(direct.StandardOutput));
            Assert.Equal(exportsShellLevel, EnvironmentNames(direct.StandardOutput).Contains("SHLVL"));
            Assert.Contains(exportsShellLevel ? "fixture-invalid-present" : "fixture-invalid-absent",
                EnvironmentNames(direct.StandardOutput));
            if (!exportsShellLevel)
            {
                foreach (string name in DashStartupEntries)
                    AssertStartupMarkers(direct.StandardOutput, $"fixture-unix-entry-{name}-initialized");
            }

            File.Move(observer, hook, overwrite: true);
            InstallPipeProbe(probe, clone);
            ProcessResult chained = Invoke();
            Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
            string output = File.ReadAllText(Path.Combine(probe.Root, "output"));
            AssertEnvironmentNames(direct.StandardOutput, output);
            Assert.Contains(exportsShellLevel ? "fixture-invalid-present" : "fixture-invalid-absent", EnvironmentNames(output));
            foreach (string name in DashStartupEntries)
            {
                string prefix = $"fixture-unix-entry-{name}-";
                Assert.Equal(
                    Assert.Single(EnvironmentNames(direct.StandardOutput), marker => marker.StartsWith(prefix, StringComparison.Ordinal)),
                    Assert.Single(EnvironmentNames(output), marker => marker.StartsWith(prefix, StringComparison.Ordinal)));
            }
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
        or "fixture-invalid-present" or "fixture-invalid-absent" or "fixture-case-exact" or "fixture-case-other"
        or "fixture-drive-entry-matches" or "fixture-drive-entry-other"
        || IsUnderscoreObservation(name)
        || BashStartupEntries.Any(entry => name == $"fixture-shell-entry-{entry}-absent"
            || name == $"fixture-shell-entry-{entry}-seed" || name == $"fixture-shell-entry-{entry}-initialized")
        || MsysPathMarkers.Any(entry => name == $"fixture-msys-path-{entry}-posix"
            || name == $"fixture-msys-path-{entry}-other")
        || WindowsFixturePaths.Any(entry => WindowsPathComparisons
            .Any(kind => IsPathObservation(name, $"fixture-path-{entry}-{kind}-")))
        || DashStartupEntries.Any(entry => name == $"fixture-unix-entry-{entry}-absent"
            || name == $"fixture-unix-entry-{entry}-seed" || name == $"fixture-unix-entry-{entry}-initialized");

    private static bool IsUnderscoreObservation(string name) => name is
        "fixture-underscore-seed" or "fixture-underscore-env" or "fixture-underscore-absent"
        or "fixture-underscore-empty" or "fixture-underscore-other";

    private static bool IsPathObservation(string name, string prefix) =>
        name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal)
        && name[prefix.Length..].All(char.IsAsciiDigit);

    private static void ObserveWindowsCapture(string root, GitPushGuardInput.WindowsInput input)
    {
        // Record the name set and inert fixture comparisons, leaving values in memory.
        string[] entries = input.EnvironmentBlock.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        string[] names = entries.Select(entry => entry[..entry.IndexOf('=', entry[0] == '=' ? 1 : 0)]).ToArray();
        string underscore = input.UnderscoreEntry switch
        {
            "_=observer fixture" => "fixture-underscore-seed",
            "_=/usr/bin/env" => "fixture-underscore-env",
            "_=" => "fixture-underscore-empty",
            null => "fixture-underscore-absent",
            _ => "fixture-underscore-other",
        };
        var paths = ReadWindowsPathControls(Path.Combine(root, "repository")).Select(control =>
        {
            string prefix = control.Name + "=";
            string value = entries.SingleOrDefault(entry => entry.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..] ?? "";
            string comparison = value == control.Native ? "native" : value == control.Msys ? "msys" : "other";
            return WindowsPathObservation(control.Name, comparison, value);
        });
        File.WriteAllLines(Path.Combine(root, CaptureObservation), names.Append(underscore).Concat(paths));
    }

    private static void AssertWindowsStartupEntries(string repository, string native, string shim, string captured, string direct,
        string kept, bool nativeHook)
    {
        string[] nativeNames = ExportNames(native);
        string[] shimNames = ExportNames(shim);
        string[] captureNames = ExportNames(captured);
        string[] directNames = ExportNames(direct);
        string[] keptNames = ExportNames(kept);
        foreach (string name in MsysStartupEntries)
        {
            Assert.Contains(name, shimNames);
            Assert.Contains(name, captureNames);
            Assert.Contains(name, keptNames);
            if (!nativeHook) Assert.Contains(name, directNames);
        }
        foreach (string name in NativeNamesNormalizedByMsys)
        {
            Assert.Contains(nativeNames, observed => observed.Equals(name, StringComparison.OrdinalIgnoreCase));
            foreach (string[] names in new[] { shimNames, captureNames, keptNames })
                Assert.Equal(name, Assert.Single(names, observed => observed.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }
        Assert.Contains("=X:", nativeNames);
        Assert.Contains("!X:", captureNames);
        Assert.Contains("!X:", keptNames);
        AssertStartupMarkers(shim, "fixture-drive-entry-matches");
        foreach (string name in MsysPathMarkers)
        {
            AssertStartupMarkers(shim, $"fixture-msys-path-{name}-posix");
            if (nativeHook) continue;
            AssertStartupMarkers(direct, $"fixture-msys-path-{name}-posix");
            AssertStartupMarkers(kept, $"fixture-msys-path-{name}-posix");
        }
        foreach (var path in ReadWindowsPathControls(repository))
        {
            AssertStartupMarkers(native, WindowsPathObservation(path.Name, "native", path.Native));
            string msys = WindowsPathObservation(path.Name, "msys", path.Msys);
            AssertStartupMarkers(shim, msys);
            AssertStartupMarkers(captured, msys);
            if (!nativeHook) AssertStartupMarkers(direct, msys);
            AssertStartupMarkers(kept, msys);
        }
        foreach (string name in BashStartupEntries)
        {
            if (name != "POSIXLY_CORRECT") Assert.Contains(name, nativeNames);
            string prefix = $"fixture-shell-entry-{name}-";
            Assert.Single(EnvironmentNames(shim), marker => marker.StartsWith(prefix, StringComparison.Ordinal));
            if (nativeHook) continue;
            string directMarker = Assert.Single(EnvironmentNames(direct), marker => marker.StartsWith(prefix, StringComparison.Ordinal));
            string keptMarker = Assert.Single(EnvironmentNames(kept), marker => marker.StartsWith(prefix, StringComparison.Ordinal));
            if (name != "BASH_EXECUTION_STRING") Assert.Equal(directMarker, keptMarker);
        }
    }

    private static string WindowsPathObservation(string name, string comparison, string value) =>
        $"fixture-path-{name}-{comparison}-{Encoding.UTF8.GetByteCount(value)}";

    private static IEnumerable<(string Name, string Native, string Msys)> ReadWindowsPathControls(string repository)
    {
        foreach (string line in File.ReadLines(Path.Combine(repository, WindowsPathControls)))
        {
            string[] fields = line.Split('\t');
            yield return (fields[0], fields[1], fields[2]);
        }
    }

    private static void WriteWindowsPathControls(RepositoryProgramProbe probe, bool emptyConversion)
    {
        // Git for Windows mounts /tmp as usertemp. The runtime's GetTempPathW
        // call prefers TMP over TEMP, so start cygpath with the same fixture
        // paths as Git before using its result to judge the shell's first entry.
        string converter = Path.Combine(Path.GetDirectoryName(SavedHookShell(probe))!, "cygpath.exe");
        var nativePaths = WindowsFixturePaths.Select(name => (Name: name,
            Path: Directory.CreateDirectory(Path.Combine(probe.Root, "vericairn-startup-" + name)).FullName)).ToArray();
        var controls = new List<string>();
        foreach ((string name, string native) in nativePaths)
        {
            string msys = ConvertFixturePath(name, "-u", native);
            Assert.True(msys.StartsWith('/') && !msys.Contains('\r') && !msys.Contains('\n') && !msys.Contains('\t'),
                $"The MSYS control did not produce a single POSIX path for {name}.");
            if (name == "TMP")
            {
                string roundTrip = ConvertFixturePath(name, "-w", msys);
                bool matchesFixture = string.Equals(Path.TrimEndingDirectorySeparator(roundTrip), native,
                    StringComparison.OrdinalIgnoreCase);
                bool usesUserTempMount = string.Equals(msys, "/tmp", StringComparison.Ordinal);
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"MSYS TMP control: POSIX bytes={Encoding.UTF8.GetByteCount(msys)}, "
                    + $"matches /tmp={usesUserTempMount}, maps to fixture={matchesFixture}.");
                Assert.True(matchesFixture, "The MSYS TMP control did not resolve to the seeded Win32 directory.");
            }
            controls.Add($"{name}\t{native}\t{msys}\n");
        }
        File.WriteAllText(Path.Combine(probe.Repository, WindowsPathControls), string.Concat(controls));

        string ConvertFixturePath(string name, string option, string path)
        {
            ProcessStartInfo start = PipeProbeStart(probe, converter, opaqueMarker: false);
            foreach (var fixture in nativePaths) start.Environment[fixture.Name] = fixture.Path;
            if (emptyConversion) start.Environment[Conversion] = "";
            foreach (string argument in new[] { option, "--", path }) start.ArgumentList.Add(argument);
            ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            TestContext.Current.TestOutputHelper?.WriteLine($"MSYS path control {name} {option}: {PipeProbeFailure(result)}");
            Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(result));
            return result.StandardOutput.TrimEnd('\r', '\n');
        }
    }

    private static void SeedWindowsStartupEntries(RepositoryProgramProbe probe, ProcessStartInfo start)
    {
        foreach (var path in ReadWindowsPathControls(probe.Repository)) start.Environment[path.Name] = path.Native;
        foreach (string name in BashStartupEntries.Where(name => name != "POSIXLY_CORRECT"))
            start.Environment[name] = StartupSeed;
        start.Environment["BASHOPTS"] = "";
        start.Environment["SHELLOPTS"] = "";
        start.Environment["BASH_EXECUTION_STRING"] = "shell command fixture";
        start.Environment["PS1"] = "shell prompt fixture";
        start.Environment["ORIGINAL_PATH"] = @"C:\vericairn-fixture-a;C:\vericairn-fixture-b";
        start.Environment["LD_LIBRARY_PATH"] = start.Environment["ORIGINAL_PATH"];
        start.Environment["SHELL"] = @"C:\vericairn-fixture-shell.exe";
        start.Environment["PATH"] += @";C:\vericairn-fixture-a";
        start.Environment["=X:"] = @"X:\fixture-drive";
        // Git supplies PATH and MSYSTEM when starting outside its shell. Preserve
        // those lookup semantics while exercising the casing of the other names.
        foreach (string name in NativeNamesNormalizedByMsys.Where(name => name is not ("PATH" or "MSYSTEM")))
        {
            string? value = name switch
            {
                "COMSPEC" => "command fixture",
                "COMMONPROGRAMFILES" or "PROGRAMFILES" => probe.Root,
                "SYSTEMDRIVE" => Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'),
                _ => start.Environment.TryGetValue(name, out string? inherited) ? inherited
                    : Path.GetDirectoryName(Environment.SystemDirectory),
            };
            start.Environment.Remove(name);
            if (value is not null) start.Environment[name.ToLowerInvariant()] = value;
        }
    }

    private static void AssertEnvironmentNames(string reference, string chained, bool allowStartup = false,
        bool omitInterpreterUnderscore = false)
    {
        StringComparer comparison = StringComparer.Ordinal;
        string[] referenceNames = ExportNames(reference);
        if (allowStartup && OperatingSystem.IsWindows())
            referenceNames = referenceNames.Select(name =>
                name.Length == 3 && name[0] == '=' && name[2] == ':' ? "!" + name[1..]
                : NativeNamesNormalizedByMsys.Contains(name, StringComparer.OrdinalIgnoreCase) ? name.ToUpperInvariant() : name)
                .ToArray();
        string[] chainedNames = ExportNames(chained);
        Assert.Contains(PipeMarker, referenceNames, comparison);
        Assert.DoesNotContain(LauncherOnly, chainedNames, comparison);

        string[] addedAtStartup = OperatingSystem.IsWindows()
            ? [.. MsysStartupEntries, "BASH_EXECUTION_STRING"]
            : ["PWD", "SHLVL"];
        string[] missing = referenceNames.Except(chainedNames, comparison)
            .Where(name => !omitInterpreterUnderscore || name != "_")
            .Except(allowStartup ? BashStartupEntries : [], comparison).Order(comparison).ToArray();
        string[] added = chainedNames.Except(referenceNames, comparison)
            .Except(allowStartup ? addedAtStartup : [], comparison).Order(comparison).ToArray();
        Assert.True(missing.Length == 0 && added.Length == 0,
            $"Missing names: {string.Join(", ", missing)}. Added names: {string.Join(", ", added)}.");
    }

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
            || name.Length == 3 && (name[0] is '=' or '!') && char.IsAsciiLetter(name[1]) && name[2] == ':';
    }
}
