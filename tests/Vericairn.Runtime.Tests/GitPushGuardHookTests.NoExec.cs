// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.Versioning;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string ExecutableFixtureRoot = "VERICAIRN_TEST_EXECUTABLE_FIXTURE_ROOT";

    [Theory]
    [InlineData("native")]
    [InlineData("bash")]
    [InlineData("sh")]
    public void UnixSavedHooksUseTheHooksFilesystem(string interpreter)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises the private Unix snapshot.");
            return;
        }
        CheckUnixSnapshot(interpreter, Path.GetTempPath());
    }

    [Fact]
    public void LinuxKeptHooksRunWithANoExecTemporaryRoot()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This test needs a Linux mount namespace.");
        const string unshare = "/usr/bin/unshare";
        Assert.SkipUnless(File.Exists(unshare) && File.Exists("/usr/bin/mount"), "The Linux mount namespace tools are unavailable.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string mountPoint = Directory.CreateDirectory(Path.Combine(probe.Root, "noexec")).FullName;
        var start = new ProcessStartInfo(unshare)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = probe.Root,
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment[ExecutableFixtureRoot] = probe.Root;
        start.Environment["LC_ALL"] = "C";
        const string mountAndRun = """
            printf '%s\n' fixture-namespace-started
            /usr/bin/mount -t tmpfs -o noexec,nosuid,nodev tmpfs "$1" || exit 77
            printf '#!/bin/sh\nexit 0\n' > "$1/execute-control" || exit 79
            /bin/chmod 700 "$1/execute-control" || exit 79
            "$1/execute-control" >/dev/null 2>&1
            [ "$?" -eq 126 ] || exit 79
            printf '%s\n' fixture-noexec-confirmed
            export TMPDIR="$1"
            shift
            exec "$@"
            """;
        string child = typeof(GitPushGuardHookTests).FullName + "." + nameof(LinuxNoExecChild);
        foreach (string argument in new[] { "--user", "--map-root-user", "--mount", "--fork", "--", "/bin/sh", "-c",
            mountAndRun, "noexec fixture", mountPoint, ProgramPath.Resolve("dotnet"),
            typeof(GitPushGuardHookTests).Assembly.Location, "--filter-method", child })
            start.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.SkipWhen(result is { Outcome: ProcessOutcome.Exited, ExitCode: 1 }
            && !result.StandardOutput.Contains("fixture-namespace-started", StringComparison.Ordinal)
            && (result.StandardError.Contains("Operation not permitted", StringComparison.Ordinal)
                || result.StandardError.Contains("Permission denied", StringComparison.Ordinal)),
            "The runner refused an unprivileged user/mount namespace (unshare exit 1).");
        Assert.SkipWhen(result is { Outcome: ProcessOutcome.Exited, ExitCode: 77 },
            "The unprivileged mount namespace could not mount the noexec tmpfs.");
        Assert.Contains("fixture-noexec-confirmed", result.StandardOutput, StringComparison.Ordinal);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 },
            $"The noexec test child reported {result.Outcome}/{result.ExitCode}.");
    }

    [Fact]
    public void LinuxNoExecChild()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable(ExecutableFixtureRoot) is not { } root) return;
        foreach (string interpreter in new[] { "native", "bash", "sh" })
            CheckUnixSnapshot(interpreter, root);
    }

    [UnsupportedOSPlatform("windows")]
    private static void CheckUnixSnapshot(string interpreter, string executableRoot)
    {
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks, executableRoot);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string launcher = GuardLauncher(probe);
        string input = Path.Combine(probe.Root, "ref-input");
        const string refs = "old ref new ref\n";
        File.WriteAllText(input, refs);
        if (interpreter == "native") NativeSavedHookProbe.Write(hook);
        else Executable(hook, "#!/bin/" + interpreter + "\ncat\nexit 23\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        string? snapshot = null;
        ProcessResult result = RunSavedFixture(probe, probe.Repository, Path.GetRelativePath(probe.Repository, hook),
            input, "inspect", PipeAddress, environment: (PipeMarker, "saved-hook fixture"), afterVerification: () =>
            {
                snapshot = Assert.Single(Directory.EnumerateDirectories(clone.Hooks, "vericairn-saved-hook-*"));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(snapshot));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(Path.Combine(snapshot, GitPushGuardShim.Previous)));
            });
        Assert.Equal(23, result.ExitCode);
        Assert.EndsWith(refs, result.StandardOutput, StringComparison.Ordinal);
        Assert.NotNull(snapshot);
        Assert.False(Directory.Exists(snapshot));
    }
}
