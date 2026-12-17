// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using Vericairn.Adapters.Git;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using static Vericairn.TestSupport.NativeSavedHookProbe;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Theory]
    [InlineData("glob")]
    [InlineData("default")]
    public void WindowsMultipleBracketMatchesAtShellEntryDoNotRunTheKeptHook(string glob)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This fixture exercises Git for Windows and MSYS argument boundaries.");
        string[] arguments = ["fixture-match[abc]", "https://example.invalid/a.git"];
        string[] matches = ["fixture-matcha", "fixture-matchb", "fixture-matchc"];
        using var probe = GuardProbe();
        string hook = Hook(probe.Repository);
        string observer = Path.Combine(probe.Repository, ArgumentObservation);
        foreach (string match in matches) File.WriteAllText(Path.Combine(probe.Repository, match), "");
        ConfigureHooksPath(probe, Path.GetDirectoryName(hook)!);

        Write(hook + ".exe");
        ProcessResult direct = Invoke();
        AssertObservation("direct native", direct, arguments);

        string parked = Path.Combine(probe.Root, "observer.exe");
        File.Move(hook + ".exe", parked);
        WriteShellHook(hook, ObserveShellArguments);
        ProcessResult entry = Invoke();
        AssertObservation("Git to shim shell", entry, [.. matches, arguments[1]]);
        File.Delete(hook);
        File.Move(parked, hook + ".exe");

        // No estate is needed. The launcher must refuse the frame before opening
        // the estate, and therefore before it can chain to the kept hook.
        GitPushGuardHooks.Install(GitPushGuardHooks.Locate(probe.Repository), probe.Root,
            "repository", [CliHarness.BuiltExecutable], keepExisting: true);
        ProcessResult refused = Invoke();
        string diagnostic = System.Text.RegularExpressions.Regex.Replace(CliHarness.Unfold(refused.StandardError), @"\s+", " ");
        bool exactRefusal = diagnostic.Contains(
            "guard.unavailable: Git for Windows' shell supplied more than two pre-push arguments. "
            + "Rename the remote or set MSYS=noglob, then retry the push.", StringComparison.Ordinal);
        bool keptRan = File.Exists(observer);
        string report = $"Production guard {refused.Outcome}/{refused.ExitCode}. "
            + $"Argument-refusal diagnostic matched={exactRefusal}. Kept hook ran={keptRan}. "
            + $"Stdout length={refused.StandardOutput.Length}.";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(refused is { Outcome: ProcessOutcome.Exited, ExitCode: 1, StandardOutput.Length: 0 }
            && exactRefusal && !keptRan, report);

        ProcessResult Invoke()
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = probe.Repository, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            RepositoryProgramProbe.Allowlist(start);
            start.Environment[VericairnHome.EnvironmentVariable] = Path.Combine(probe.Root, "home");
            if (glob == "glob") start.Environment["MSYS"] = glob;
            start.Environment[ObserveArguments] = "fixture";
            foreach (string argument in new[] { "hook", "run", "pre-push", "--", arguments[0], arguments[1] })
                start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TestTiming.HangTimeout,
                cancellationToken: TestContext.Current.CancellationToken);
        }

        void AssertObservation(string boundary, ProcessResult result, string[] expected)
        {
            byte[][] expectedBytes = expected.Select(Encoding.UTF8.GetBytes).ToArray();
            byte[][]? actual = ReadArguments(observer);
            bool matched = SameArguments(actual, expectedBytes);
            string lengths = actual is null ? "missing" : string.Join(", ", actual.Select(argument => argument.Length));
            string report = $"{boundary} {result.Outcome}/{result.ExitCode}. Argument byte lengths=[{lengths}], matched={matched}.";
            TestContext.Current.TestOutputHelper?.WriteLine(report);
            Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && matched, report);
        }
    }
}
