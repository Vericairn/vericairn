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
        exec /usr/bin/env -u SHLVL "$@"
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
        Assert.True(baseline is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(baseline));
        File.Delete(nativePath);

        Executable(hook, FirstPipeline(command));
        ProcessResult entry = Invoke();
        Assert.True(entry is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(entry));
        Assert.Contains(FirstCommandObserved, EnvironmentNames(entry.StandardError));
        Assert.Contains(ExtraExport, ExportNames(baseline.StandardError));
        AssertEnvironmentNames(baseline.StandardError, entry.StandardError, allowStartup: true);

        File.Delete(hook);
        if (native) File.Move(observer, nativePath);
        else Executable(hook, "#!/bin/" + interpreter + " -e\n" + command + "\n");

        InstallPipeProbe(probe, clone);
        ProcessResult chained = Invoke();
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        string output = File.ReadAllText(Path.Combine(probe.Root, "output"));
        AssertEnvironmentNames(entry.StandardError, output, allowStartup: !native);
        if (windows)
        {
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
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void WindowsMsysFirstCommandHandlesCaseDistinctNames(bool differentValues, bool native)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This test exercises MSYS and native Windows environment boundaries.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string seed = Path.Combine(probe.Root, "seed-msys.sh");
        // MSYS can export distinct names which the native ProcessStartInfo dictionary cannot represent.
        File.WriteAllText(seed, """
            export VERICAIRN_TEST_CASE_MARKER='upper fixture'
            export vericairn_test_case_marker="$3"
            exec "$1" inspect-env "$2" < /dev/null
            """);
        const string observe = """
            [ "${VERICAIRN_TEST_CASE_MARKER-}" = 'upper fixture' ] || exit 51
            case "$2" in
                equal) [ "${vericairn_test_case_marker-}" = 'upper fixture' ] || exit 52 ;;
                different) [ "${vericairn_test_case_marker-}" = 'lower fixture' ] || exit 53 ;;
                *) exit 54 ;;
            esac
            printf '%s\n' fixture-case-markers-match
            """;
        Executable(hook, FirstPipeline(observe));
        ProcessResult direct = Invoke();
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));
        Assert.Contains("fixture-case-markers-match", direct.StandardOutput, StringComparison.Ordinal);

        if (native)
        {
            File.Delete(hook);
            NativeSavedHookProbe.Write(hook + ".exe");
        }
        else Executable(hook, "#!/bin/sh\n" + observe + "\n");
        InstallPipeProbe(probe, clone);
        ProcessResult chained = Invoke();
        string observations = Path.Combine(probe.Root, "output");
        if (differentValues)
        {
            Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: not 0 }, PipeProbeFailure(chained));
            Assert.True((chained.StandardError + chained.StandardOutput).Contains(
                "Windows cannot replay case-distinct environment entries with different values.", StringComparison.Ordinal),
                "The guard did not report the reason it refused the fixture.");
            Assert.False(File.Exists(observations));
        }
        else
        {
            Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
            Assert.Equal("fixture-case-markers-match\n", File.ReadAllText(observations));
        }

        ProcessResult Invoke()
        {
            ProcessStartInfo start = PipeProbeStart(probe, SavedHookShell(probe)!, opaqueMarker: false);
            foreach (string argument in new[] { seed.Replace('\\', '/'), hook.Replace('\\', '/'),
                differentValues ? "different" : "equal", differentValues ? "lower fixture" : "upper fixture" })
                start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
        }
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

            File.Move(observer, hook, overwrite: true);
            InstallPipeProbe(probe, clone);
            ProcessResult chained = Invoke();
            Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
            AssertEnvironmentNames(direct.StandardOutput, File.ReadAllText(Path.Combine(probe.Root, "output")));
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

    private static void AssertEnvironmentNames(string reference, string chained, bool allowStartup = false)
    {
        StringComparer comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] referenceNames = ExportNames(reference);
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

    private static string[] ExportNames(string output) => EnvironmentNames(output)
        .Where(name => name != FirstCommandObserved && name != "opaque-marker-present"
            && !IsShellCommandObservation(name) && !IsShellPromptObservation(name)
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
            || IsShellCommandObservation(name) || IsShellPromptObservation(name)
            || name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            || name.Length == 3 && name[0] == '=' && char.IsAsciiLetter(name[1]) && name[2] == ':';
    }
}
