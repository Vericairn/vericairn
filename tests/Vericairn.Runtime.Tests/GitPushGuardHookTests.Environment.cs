// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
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
        if (interpreter == "native")
        {
            NativeSavedHookProbe.Write(windows ? hook + ".exe" : hook);
        }
        else
        {
            string native = Path.Combine(probe.Root, "inspect environment" + (windows ? ".exe" : ""));
            NativeSavedHookProbe.Write(native);
            Executable(hook, "#!/bin/" + interpreter + " -e\n" + """
                [ "$VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT" = 'pipe fixture' ] || { printf '%s\n' VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT >&2; exit 51; }
                [ "${VERICAIRN_TEST_LAUNCHER_ONLY+x}" != x ] || { printf '%s\n' VERICAIRN_TEST_LAUNCHER_ONLY >&2; exit 51; }
                case "$2" in
                    empty) [ "${MSYS2_ARG_CONV_EXCL+x}" = x ] && [ -z "$MSYS2_ARG_CONV_EXCL" ] ;;
                    absent) [ "${MSYS2_ARG_CONV_EXCL+x}" != x ] ;;
                esac || { printf '%s\n' MSYS2_ARG_CONV_EXCL >&2; exit 51; }
                """ + $"\nexec {QuotePipePath(native)} inspect-environment-script \"$2\"\n");
        }

        string setting = emptyConversion ? "empty" : "absent";
        string input = Path.Combine(probe.Root, "input");
        File.WriteAllText(input, "");
        ProcessResult direct = RunGitPipeProbe(probe, "inspect-environment", setting, input, emptyConversion);
        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(direct));

        InstallPipeProbe(probe, clone);
        ProcessResult chained = RunGitPipeProbe(probe, "inspect-environment", setting, input, emptyConversion);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(chained));
        string[] directNames = Names(direct.StandardError);
        string[] chainedNames = Names(File.ReadAllText(Path.Combine(probe.Root, "output")));
        Assert.Contains(PipeMarker, directNames);
        Assert.Contains(PipeMarker, chainedNames);

        StringComparer comparison = windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] startup = windows ? ["PWD", "SHLVL", "TERM", "MSYSTEM", "SYSTEMROOT", "WINDIR"]
            : OperatingSystem.IsMacOS() || BashIsSystemShell() ? ["PWD", "SHLVL"] : ["PWD"];
        string[] differences = directNames.Except(chainedNames, comparison).Concat(chainedNames.Except(directNames, comparison))
            .Except(startup, comparison).Order(comparison).ToArray();
        Assert.True(differences.Length == 0, "Changed environment variables: " + string.Join(", ", differences));

        static bool BashIsSystemShell()
        {
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardError = true };
            RepositoryProgramProbe.Allowlist(start);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("[ -n \"${BASH_VERSION-}\" ]");
            return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken).ExitCode == 0;
        }

        static string[] Names(string output) => output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
