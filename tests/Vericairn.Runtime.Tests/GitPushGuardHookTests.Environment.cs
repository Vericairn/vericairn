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
    private const string OpaqueMarker = "VERICAIRN_TEST_OPAQUE_MARKER";
    private const string SetOpaqueMarker = """
        VERICAIRN_TEST_OPAQUE_MARKER=$(printf '\377q')
        export VERICAIRN_TEST_OPAQUE_MARKER
        exec /usr/bin/env -u SHLVL "$@"
        """;
    private const string InspectShellEntry = """
        [ "$VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT" = 'pipe fixture' ] || { printf '%s\n' VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT >&2; exit 51; }
        [ "${VERICAIRN_TEST_LAUNCHER_ONLY+x}" != x ] || { printf '%s\n' VERICAIRN_TEST_LAUNCHER_ONLY >&2; exit 51; }
        case "$2" in
            empty) [ "${MSYS2_ARG_CONV_EXCL+x}" = x ] && [ -z "$MSYS2_ARG_CONV_EXCL" ] ;;
            absent) [ "${MSYS2_ARG_CONV_EXCL+x}" != x ] ;;
        esac || { printf '%s\n' MSYS2_ARG_CONV_EXCL >&2; exit 51; }
        """;

    private const string InspectMsysFirstCommand = """
        exec /usr/bin/awk -v "conversion=$2" 'BEGIN {
            if (ENVIRON["VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT"] != "pipe fixture") exit 51
            if ("VERICAIRN_TEST_LAUNCHER_ONLY" in ENVIRON) exit 51
            present = ("MSYS2_ARG_CONV_EXCL" in ENVIRON)
            if (present != (conversion == "empty") || (present && ENVIRON["MSYS2_ARG_CONV_EXCL"] != "")) exit 51
            for (name in ENVIRON) print name
            if (ENVIRON["SHLVL"] == "17") print "shell-level-fixture"
            else if (ENVIRON["SHLVL"] == "18") print "shell-level-next"
            else print "shell-level-other"
        }'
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
        string executable = Path.Combine(probe.Root, "observe entry" + (windows && native ? ".exe" : ""));
        string reference;
        if (native)
        {
            NativeSavedHookProbe.Write(executable);
            // Use an MSYS first command on Windows. Starting a native observer here
            // would hide empty entries that the shim's MSYS capture preserves.
            reference = windows ? InspectMsysFirstCommand : $"exec {QuotePipePath(executable)} \"$@\"";
        }
        else
        {
            Executable(executable, "#!/bin/" + interpreter + " -e\n" + ObserveScriptEntry() + "\n");
            reference = $"exec {QuotePipePath(executable)} \"$@\"";
        }

        // The reference dispatches the observer on the input side of the first pipeline,
        // where the installed shim captures. A script observes its entry with builtins
        // before it starts any other interpreter or native helper.
        Executable(hook, FirstPipeline(reference));
        string setting = emptyConversion ? "empty" : "absent";
        string input = Path.Combine(probe.Root, "input");
        File.WriteAllText(input, "");
        ProcessResult direct = RunGitPipeProbe(probe, "inspect-environment", setting, input, emptyConversion, seedShellLevel: true);
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));

        File.Delete(hook);
        File.Move(executable, windows && native ? hook + ".exe" : hook);
        InstallPipeProbe(probe, clone);
        ProcessResult chained = RunGitPipeProbe(probe, "inspect-environment", setting, input, emptyConversion, seedShellLevel: true);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        AssertEnvironmentNames(direct.StandardError, File.ReadAllText(Path.Combine(probe.Root, "output")));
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

    private static string ObserveScriptEntry()
    {
        // POSIX sh has no names-only export listing. Inspect fixture inputs and shell-owned
        // names in that interpreter. Bash can list every export with a builtin.
        var fixture = new ProcessStartInfo();
        RepositoryProgramProbe.Allowlist(fixture);
        IEnumerable<string> names = fixture.Environment.Keys.Concat(new[]
        {
            PipeChildRoot, PipeMarker, LauncherOnly, Conversion, "PWD", "OLDPWD", "SHLVL", "TERM", "MSYSTEM", "MSYS",
            "SYSTEMROOT", "WINDIR", "LD_LIBRARY_PATH", "IFS", "OPTIND", "PPID", "GIT_PREFIX", "GIT_EXEC_PATH", "_",
        }).Distinct(StringComparer.Ordinal);
        string posix = string.Concat(names.Select(name => "    [ \"${" + name + "+x}\" != x ] || printf '%s\\n' " + name + "\n"));
        return "if [ -n \"${BASH_VERSION-}\" ]; then\n    compgen -e\nelse\n" + posix + "fi\n" + InspectShellEntry + "\n" + """
            case "${SHLVL-}" in
                17) printf '%s\n' shell-level-fixture ;;
                18) printf '%s\n' shell-level-next ;;
                *) printf '%s\n' shell-level-other ;;
            esac
            """;
    }

    private static void AssertEnvironmentNames(string reference, string chained)
    {
        StringComparer comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] referenceNames = EnvironmentNames(reference);
        string[] chainedNames = EnvironmentNames(chained);
        Assert.Contains(PipeMarker, referenceNames, comparison);
        Assert.Contains(FirstCommandObserved, referenceNames);
        referenceNames = referenceNames.Where(name => name != FirstCommandObserved).ToArray();
        string[] missing = referenceNames.Except(chainedNames, comparison).Order(comparison).ToArray();
        string[] added = chainedNames.Except(referenceNames, comparison).Order(comparison).ToArray();
        Assert.True(missing.Length == 0 && added.Length == 0,
            $"Missing names: {string.Join(", ", missing)}. Added names: {string.Join(", ", added)}.");
    }

    private static string[] EnvironmentNames(string output)
    {
        string[] names = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(names.All(IsObservation), "The fixture observer emitted output other than environment names and marker checks.");
        return names;

        static bool IsObservation(string name) => name is "opaque-marker-present" or FirstCommandObserved
            or "shell-level-fixture" or "shell-level-next" or "shell-level-other"
            || name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            || name.Length == 3 && name[0] == '=' && char.IsAsciiLetter(name[1]) && name[2] == ':';
    }
}
