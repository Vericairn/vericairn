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
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsKeepsAndRestoresASuffixedNativeHook(bool automatic)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises Git for Windows' executable suffix fallback.");
            return;
        }

        const string remote = "https://example.invalid/owner/widget.git";
        const string nativeOutput = "remote=<origin> address=<" + remote + ">";
        string estate = CliHarness.TempDirectory("guard-suffixed-hook");
        using var probe = GuardProbe();
        try
        {
            probe.Git("remote", "add", "origin", remote);
            string resource = Adopt(estate, probe.Repository);
            string hook = Hook(probe.Repository);
            string executable = hook + ".exe";
            string saved = hook + ".before-vericairn";
            NativeSavedHookProbe.Write(executable);
            NativeSavedHookProbe.ConfigureHooksPath(probe, Path.GetDirectoryName(hook)!);
            byte[] original = File.ReadAllBytes(executable);
            AssertNativeRan(Invoke(remote));

            string[] install = automatic
                ? ["--estate", estate, "sources", "clone", probe.Repository, "--resource", resource]
                : ["--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource];
            CliHarness.Outcome refusal = CliHarness.Run(install);
            Assert.Equal(2, refusal.Code);
            Assert.Contains("pre-push.exe", refusal.Err, StringComparison.Ordinal);
            Assert.Contains("--keep-existing", refusal.Err, StringComparison.Ordinal);
            Assert.False(File.Exists(hook));
            Assert.False(File.Exists(saved));
            Assert.Equal(original, File.ReadAllBytes(executable));

            CliHarness.Ok([.. install, "--keep-existing"]);
            Assert.Equal("present", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
            Assert.False(File.Exists(executable));
            Assert.Equal(original, File.ReadAllBytes(saved));
            ProcessResult refused = Invoke("https://example.invalid/owner/other.git");
            Assert.True(refused is { Outcome: ProcessOutcome.Exited, ExitCode: not 0 },
                NativeSavedHookProbe.DescribeHookResult(refused));
            Assert.Contains("guard.remote", refused.StandardError, StringComparison.Ordinal);
            Assert.DoesNotContain("remote=<origin>", refused.StandardError, StringComparison.Ordinal);
            AssertNativeRan(Invoke(remote));

            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", probe.Repository);
            Assert.False(File.Exists(hook));
            Assert.False(File.Exists(saved));
            Assert.Equal(original, File.ReadAllBytes(executable));
            AssertNativeRan(Invoke(remote));

            ProcessResult Invoke(string address)
            {
                var start = new ProcessStartInfo("git")
                {
                    WorkingDirectory = probe.Repository, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                RepositoryProgramProbe.Allowlist(start);
                start.Environment[VericairnHome.EnvironmentVariable] = VericairnHome.Path();
                foreach (string argument in new[] { "hook", "run", "pre-push", "--", "origin", address })
                    start.ArgumentList.Add(argument);
                return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            }

            static void AssertNativeRan(ProcessResult result)
            {
                Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, NativeSavedHookProbe.DescribeHookResult(result));
                Assert.True(result.StandardError.Contains(nativeOutput, StringComparison.Ordinal), "The native argument marker was absent.");
            }
        }
        finally { CliHarness.Delete(estate); }
    }
}
