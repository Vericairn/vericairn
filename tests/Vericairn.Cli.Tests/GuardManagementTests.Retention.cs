// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Theory]
    [InlineData("sh", "glob", null)]
    [InlineData("sh", "glob", "")]
    [InlineData("sh", "noglob", null)]
    [InlineData("sh", "noglob", "")]
    [InlineData("bash", "glob", null)]
    [InlineData("bash", "glob", "")]
    [InlineData("bash", "noglob", null)]
    [InlineData("bash", "noglob", "")]
    [InlineData("sh", "glob", "/vericairn-fixture")]
    public void AWindowsSavedScriptPassesNativeArgumentsJustAsDirectGitDoes(string interpreter, string glob, string? conversion)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises native argument conversion in Git for Windows.");
            return;
        }
        const string remote = "https://example.invalid/owner/widget.git";
        const string remoteName = "quoted ' remote & name with spaces*";
        const string argument = "/vericairn-fixture/a space/$literal";
        string estate = CliHarness.TempDirectory("guard-native-child");
        using var probe = GuardProbe();
        try
        {
            probe.Git("remote", "add", "origin", remote);
            string resource = Adopt(estate, probe.Repository);
            string hook = Hook(probe.Repository);
            string script = Path.Combine(probe.Root, "native argument ' probe.ps1");
            File.WriteAllText(script, """
                [Console]::WriteLine('native-argument-matches=' + ($args[0] -ceq '/vericairn-fixture/a space/$literal').ToString())
                """);
            const string body = """
                [ "${GIT_CONFIG_PARAMETERS+x}" != x ] || exit 41
                [ "$VERICAIRN_NATIVE_TEST_MARKER" = 'fixture marker' ] || exit 47
                [ "$MSYS" = "$VERICAIRN_NATIVE_TEST_MSYS" ] || exit 52
                case "${MSYS2_ARG_CONV_EXCL-unset}" in
                    unset) conversion_state=absent ;;
                    '') conversion_state=empty ;;
                    /vericairn-fixture) conversion_state=fixture ;;
                    *) exit 53 ;;
                esac
                printf 'name=<%s>\nremote=<%s> address=<%s>\nconversion-state=<%s>\n' "$0" "$1" "$2" "$conversion_state"
                "$VERICAIRN_NATIVE_TEST_PROGRAM" -NoLogo -NoProfile -NonInteractive -File "$VERICAIRN_NATIVE_TEST_SCRIPT" "$VERICAIRN_NATIVE_TEST_ARGUMENT"
                """;
            File.WriteAllText(hook, "#!/bin/" + interpreter + "\n" + body + "\n");
            ProcessResult direct = Invoke();
            Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, NativeSavedHookProbe.DescribeHookResult(direct));
            string[] original = direct.StandardError.ReplaceLineEndings("\n").Split('\n', 2);
            Assert.StartsWith("name=<", original[0], StringComparison.Ordinal);
            Assert.Equal("pre-push", Path.GetFileName(original[0][6..^1]));
            // Git's native-to-MSYS start can interpret its own argv quoting differently
            // in noglob mode. The chained script must see what Git delivered directly.
            Assert.Contains($"address=<{remote}>\nconversion-state=<{conversion switch { null => "absent", "" => "empty", _ => "fixture" }}>\n",
                original[1], StringComparison.Ordinal);
            Assert.Contains($"native-argument-matches={!string.IsNullOrEmpty(conversion)}", original[1], StringComparison.Ordinal);

            File.WriteAllText(hook, "#!/bin/" + interpreter + "\n" + body + "\n");
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource, "--keep-existing");
            ProcessResult saved = Invoke();
            Assert.True(saved is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, NativeSavedHookProbe.DescribeHookResult(saved));
            string[] chained = saved.StandardError.ReplaceLineEndings("\n").Split('\n', 2);
            Assert.StartsWith("name=<", chained[0], StringComparison.Ordinal);
            Assert.Equal("pre-push.before-vericairn", Path.GetFileName(chained[0][6..^1]));
            string report = $"Direct hook: {NativeSavedHookProbe.DescribeHookResult(direct)}. Kept hook: "
                + $"{NativeSavedHookProbe.DescribeHookResult(saved)}. Observation lengths: {original[1].Length}, {chained[1].Length}."
                + $" Exact fixture observations: {original[1] == chained[1]}.";
            TestContext.Current.TestOutputHelper?.WriteLine(report);
            Assert.True(original[1] == chained[1], report);

            ProcessResult Invoke()
            {
                var start = new ProcessStartInfo("git")
                {
                    UseShellExecute = false, WorkingDirectory = probe.Repository,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                RepositoryProgramProbe.Allowlist(start);
                start.Environment[VericairnHome.EnvironmentVariable] = VericairnHome.Path();
                start.Environment["MSYS"] = glob;
                start.Environment["VERICAIRN_NATIVE_TEST_MSYS"] = glob;
                if (conversion is null) start.Environment.Remove("MSYS2_ARG_CONV_EXCL");
                else start.Environment["MSYS2_ARG_CONV_EXCL"] = conversion;
                start.Environment["VERICAIRN_NATIVE_TEST_MARKER"] = "fixture marker";
                start.Environment["VERICAIRN_NATIVE_TEST_PROGRAM"] = Path.Combine(Environment.SystemDirectory,
                    "WindowsPowerShell", "v1.0", "powershell.exe").Replace('\\', '/');
                start.Environment["VERICAIRN_NATIVE_TEST_SCRIPT"] = script.Replace('\\', '/');
                start.Environment["VERICAIRN_NATIVE_TEST_ARGUMENT"] = argument;
                foreach (string value in new[] { "hook", "run", "pre-push", "--", remoteName, remote }) start.ArgumentList.Add(value);
                return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            }
        }
        finally { CliHarness.Delete(estate); }
    }
}
