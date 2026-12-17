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
    private const string ObserveArguments = "VERICAIRN_TEST_OBSERVE_ARGUMENTS";
    private const string ArgumentObservation = ".fixture-hook-arguments";
    private const string LauncherArgumentObservation = ".fixture-launcher-arguments";
    private const string ObserveShellArguments = "printf '%s\\000' \"$@\" > .fixture-hook-arguments\n";

    public static TheoryData<string, string, string> WindowsArgumentCases()
    {
        TheoryData<string, string, string> cases = new();
        foreach (string interpreter in new[] { "native", "bash", "sh" })
        foreach (string glob in new[] { "glob", "noglob", "default" })
        foreach (string marker in new[] { "quotes-and-globs", "bracket-glob", "long-quoted", "long-unquoted" })
            cases.Add(interpreter, glob, marker);
        return cases;
    }

    [Theory]
    [MemberData(nameof(WindowsArgumentCases))]
    public void WindowsKeptArgumentsMatchDirectGitAtEachBoundary(string interpreter, string glob, string marker)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This fixture exercises Git for Windows and MSYS argument boundaries.");
        const string address = "https://example.invalid/a.git";
        string[] arguments = marker switch
        {
            "quotes-and-globs" => ["""'two "double" quotes' and backslashes \\""", "fixture-match?[ab]*"],
            "bracket-glob" => ["fixture-match[ab]", address],
            "long-quoted" => ["long with spaces " + new string('q', 9000) + " tail", address],
            "long-unquoted" => [new string('r', 10000) + "tail", address],
            _ => throw new ArgumentException("Unrecognized argument marker."),
        };
        bool native = interpreter == "native";
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string observer = Path.Combine(probe.Repository, ArgumentObservation);
        string captured = Path.Combine(probe.Repository, LauncherArgumentObservation);
        File.WriteAllText(Path.Combine(probe.Repository, "fixture-match1a"), "");
        File.WriteAllText(Path.Combine(probe.Repository, "fixture-matcha"), "");
        NativeSavedHookProbe.ConfigureHooksPath(probe, clone.Hooks);
        void WriteScript(string shell) => Executable(hook, "#!/bin/" + shell + "\n" + ObserveShellArguments);

        if (native) NativeSavedHookProbe.Write(hook + ".exe");
        else WriteScript(interpreter);
        ProcessResult direct = InvokeWindowsArgumentHook(probe, glob, arguments);
        byte[][]? directBytes = ReadArguments(observer);

        // The control uses the installed shim's shebang and the same Git route.
        if (native) File.Move(hook + ".exe", Path.Combine(probe.Root, "observer.exe"));
        WriteScript("sh");
        ProcessResult entry = InvokeWindowsArgumentHook(probe, glob, arguments);
        byte[][]? entryBytes = ReadArguments(observer);

        File.Delete(hook);
        if (native) File.Move(Path.Combine(probe.Root, "observer.exe"), hook + ".exe");
        else WriteScript(interpreter);
        InstallPipeProbe(probe, clone);
        ProcessResult chained = InvokeWindowsArgumentHook(probe, glob, arguments);
        byte[][]? launcherBytes = ReadArguments(captured);
        byte[][]? keptBytes = ReadArguments(observer);

        byte[][] expected = arguments.Select(Encoding.UTF8.GetBytes).ToArray();
        string fixture = DescribeArguments("Git arguments", expected);
        string directReport = DescribeArguments("direct " + interpreter, directBytes, expected, direct);
        string entryReport = DescribeArguments("Git to shim shell", entryBytes, expected, entry);
        string launcherReport = DescribeArguments("shim shell to launcher", launcherBytes, entryBytes, chained);
        string diagnostics = Path.Combine(probe.Root, "pipe-diagnostics");
        string keptExit = File.Exists(diagnostics) ? File.ReadAllText(diagnostics) : "No kept-hook exit observation.";
        string keptReport = DescribeArguments("launcher to kept " + interpreter, keptBytes, launcherBytes) + " " + keptExit;
        string parityReport = DescribeArguments("kept to direct " + interpreter, keptBytes, directBytes);
        string report = string.Join("\n", fixture, directReport, entryReport, launcherReport, keptReport, parityReport);
        TestContext.Current.TestOutputHelper?.WriteLine(report);

        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && directBytes is { Length: 2 }, directReport);
        Assert.True(entry is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && entryBytes is { Length: 2 }, entryReport);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, report);
        Assert.True(SameArguments(launcherBytes, entryBytes), launcherReport);
        Assert.True(SameArguments(keptBytes, launcherBytes), keptReport);
        byte[]? documentedFirstArgument = (interpreter, glob, marker) switch
        {
            ("native", "glob" or "default", "long-quoted") => expected[0][..8186],
            ("native", "glob" or "default", "bracket-glob") => "fixture-matcha"u8.ToArray(),
            ("native", "noglob", "quotes-and-globs") =>
                Encoding.UTF8.GetBytes("""'two \double\ quotes' and backslashes \\\\"""),
            _ => null,
        };
        if (documentedFirstArgument is null)
        {
            Assert.True(SameArguments(keptBytes, directBytes), report);
        }
        else
        {
            Assert.True(SameArguments(directBytes, expected), directReport);
            byte[][] documented = [documentedFirstArgument, expected[1]];
            string documentedReport = DescribeArguments("Git to shim shell against documented bytes", entryBytes, documented);
            Assert.True(SameArguments(entryBytes, documented) && !SameArguments(keptBytes, directBytes),
                report + "\n" + documentedReport);
        }
    }

    [Theory]
    [InlineData("glob")]
    [InlineData("default")]
    public void WindowsMultipleBracketMatchesAtShellEntryDoNotRunTheKeptHook(string glob)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This fixture exercises Git for Windows and MSYS argument boundaries.");
        string[] arguments = ["fixture-match[abc]", "https://example.invalid/a.git"];
        string[] matches = ["fixture-matcha", "fixture-matchb", "fixture-matchc"];
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string observer = Path.Combine(probe.Repository, ArgumentObservation);
        string captured = Path.Combine(probe.Repository, LauncherArgumentObservation);
        foreach (string match in matches) File.WriteAllText(Path.Combine(probe.Repository, match), "");
        NativeSavedHookProbe.ConfigureHooksPath(probe, clone.Hooks);

        NativeSavedHookProbe.Write(hook + ".exe");
        ProcessResult direct = InvokeWindowsArgumentHook(probe, glob, arguments);
        byte[][]? directBytes = ReadArguments(observer);

        File.Move(hook + ".exe", Path.Combine(probe.Root, "observer.exe"));
        Executable(hook, "#!/bin/sh\n" + ObserveShellArguments);
        ProcessResult entry = InvokeWindowsArgumentHook(probe, glob, arguments);
        byte[][]? entryBytes = ReadArguments(observer);

        File.Delete(hook);
        File.Move(Path.Combine(probe.Root, "observer.exe"), hook + ".exe");
        InstallPipeProbe(probe, clone);
        ProcessResult chained = InvokeWindowsArgumentHook(probe, glob, arguments);
        byte[][]? launcherBytes = ReadArguments(captured);
        byte[][]? keptBytes = ReadArguments(observer);
        byte[][] expected = arguments.Select(Encoding.UTF8.GetBytes).ToArray();
        byte[][] expanded = matches.Append(arguments[1]).Select(Encoding.UTF8.GetBytes).ToArray();
        string directReport = DescribeArguments("direct native", directBytes, expected, direct);
        string entryReport = DescribeArguments("Git to shim shell", entryBytes, expanded, entry);
        string launcherReport = DescribeArguments("shim shell to launcher", launcherBytes, entryBytes, chained);
        string keptReport = DescribeArguments("launcher to kept native", keptBytes, launcherBytes);
        string report = string.Join("\n", directReport, entryReport, launcherReport, keptReport);
        TestContext.Current.TestOutputHelper?.WriteLine(report);

        Assert.True(direct is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && SameArguments(directBytes, expected), directReport);
        Assert.True(entry is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } && SameArguments(entryBytes, expanded), entryReport);
        Assert.True(chained is { Outcome: ProcessOutcome.Exited, ExitCode: 1 } && launcherBytes is null && keptBytes is null, report);
    }

    private static ProcessResult InvokeWindowsArgumentHook(RepositoryProgramProbe probe, string glob, string[] arguments)
    {
        ProcessStartInfo start = PipeProbeStart(probe, "git", opaqueMarker: false);
        if (glob == "default") start.Environment.Remove("MSYS");
        else start.Environment["MSYS"] = glob;
        start.Environment[ObserveArguments] = "fixture";
        foreach (string argument in new[] { "hook", "run", "pre-push", "--", arguments[0], arguments[1] })
            start.ArgumentList.Add(argument);
        return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
    }

    private static byte[][]? ReadArguments(string observation)
    {
        if (!File.Exists(observation)) return null;
        byte[] bytes = File.ReadAllBytes(observation);
        File.Delete(observation);
        var arguments = new List<byte[]>();
        int start = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0) continue;
            arguments.Add(bytes[start..i]);
            start = i + 1;
        }
        return start == bytes.Length ? arguments.ToArray() : null;
    }

    private static bool SameArguments(byte[][]? observed, byte[][]? reference) =>
        observed is not null && reference is not null && observed.Length == reference.Length
        && observed.Zip(reference).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));

    private static string DescribeArguments(string name, byte[][]? observed, byte[][]? reference = null,
        ProcessResult? result = null)
    {
        string status = result is null ? "" : $" {PipeProbeFailure(result)}";
        if (observed is null) return $"{name}{status} no byte observation.";
        string lengths = string.Join(", ", observed.Select(argument => argument.Length));
        string comparisons = reference is null ? "" : $" byte matches=[{string.Join(", ", observed.Zip(reference)
            .Select(pair => pair.First.AsSpan().SequenceEqual(pair.Second)))}]";
        return $"{name}{status} argument byte lengths=[{lengths}]{comparisons}.";
    }
}
