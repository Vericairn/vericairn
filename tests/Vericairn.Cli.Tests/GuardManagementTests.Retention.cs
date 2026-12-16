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
    [InlineData(null)]
    [InlineData("/vericairn-fixture")]
    public void AWindowsSavedScriptPassesNativeArgumentsJustAsDirectGitDoes(string? conversion)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises native argument conversion in Git for Windows.");
            return;
        }
        const string remote = "https://example.invalid/owner/widget.git";
        const string remoteName = @"quoted ' remote & name with \\ inside";
        const string argument = "/vericairn-fixture/a space/$literal";
        string estate = CliHarness.TempDirectory("guard-native-child");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        try
        {
            probe.Git("remote", "add", "origin", remote);
            string resource = Adopt(estate, probe.Repository);
            string hook = Hook(probe.Repository);
            string script = Path.Combine(probe.Root, "native argument ' probe.ps1");
            File.WriteAllText(script, """
                [Console]::WriteLine('native-argument-matches=' + ($args[0] -ceq '/vericairn-fixture/a space/$literal').ToString())
                """);
            WriteShellHook(hook, """
                [ "${GIT_CONFIG_PARAMETERS+x}" != x ] || exit 41
                [ "$VERICAIRN_NATIVE_TEST_MARKER" = 'fixture marker' ] || exit 47
                printf 'name=<%s>\nremote=<%s> address=<%s>\nconversion-present=<%s>\n' "$0" "$1" "$2" "${MSYS2_ARG_CONV_EXCL+x}"
                "$VERICAIRN_NATIVE_TEST_PROGRAM" -NoLogo -NoProfile -NonInteractive -File "$VERICAIRN_NATIVE_TEST_SCRIPT" "$VERICAIRN_NATIVE_TEST_ARGUMENT"
                """);
            ProcessResult direct = Invoke();
            Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, direct.StandardError);
            string[] original = direct.StandardError.ReplaceLineEndings("\n").Split('\n', 2);
            Assert.StartsWith("name=<", original[0], StringComparison.Ordinal);
            Assert.Equal("pre-push", Path.GetFileName(original[0][6..^1]));
            Assert.Contains($"remote=<{remoteName}> address=<{remote}>\nconversion-present=<{(conversion is null ? "" : "x")}>\n",
                original[1], StringComparison.Ordinal);
            Assert.Contains($"native-argument-matches={conversion is not null}", original[1], StringComparison.Ordinal);

            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource, "--keep-existing");
            ProcessResult saved = Invoke();
            Assert.True(saved is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, saved.StandardError);
            string[] chained = saved.StandardError.ReplaceLineEndings("\n").Split('\n', 2);
            Assert.StartsWith("name=<", chained[0], StringComparison.Ordinal);
            Assert.Equal("pre-push.before-vericairn", Path.GetFileName(chained[0][6..^1]));
            Assert.Equal(original[1], chained[1]);

            ProcessResult Invoke()
            {
                var start = new ProcessStartInfo("git")
                {
                    UseShellExecute = false, WorkingDirectory = probe.Repository,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                RepositoryProgramProbe.Allowlist(start);
                start.Environment[VericairnHome.EnvironmentVariable] = VericairnHome.Path();
                start.Environment["MSYS"] = "glob";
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
