// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string ExecutableFixtureRoot = "VERICAIRN_TEST_EXECUTABLE_FIXTURE_ROOT";
    private const string ExecutableFixtureKind = "VERICAIRN_TEST_EXECUTABLE_FIXTURE_KIND";
    private const string HostedNoExecRoot = "VERICAIRN_TEST_NOEXEC_EXECUTABLE_ROOT";
    private const UnixFileMode OwnerSearch = UnixFileMode.UserRead | UnixFileMode.UserExecute;

    [Theory]
    [InlineData("native", true)]
    [InlineData("bash", true)]
    [InlineData("sh", true)]
    [InlineData("native", false)]
    [InlineData("bash", false)]
    [InlineData("sh", false)]
    public void UnixSavedHooksUseExecutableTemporaryRoot(string interpreter, bool hooksWritable)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises the private Unix snapshot.");
            return;
        }
        CheckUnixSnapshot(interpreter, Path.GetTempPath(), hooksWritable, noExec: false);
    }

    [Fact]
    public void UnixSavedHookRunsThroughTheShimWithOwnerReadAndSearchOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This fixture changes Unix hooks directory permissions.");
            return;
        }
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string input = Path.Combine(probe.Root, "fixture-input");
        File.WriteAllText(input, "fixture refs\n");
        Executable(hook, "#!/bin/sh\n/bin/cat\n");
        InstallPipeProbe(probe, clone);
        UnixFileMode original = File.GetUnixFileMode(clone.Hooks);
        File.SetUnixFileMode(clone.Hooks, OwnerSearch);
        try
        {
            Assert.SkipWhen(CanWriteFixtureDirectory(probe, clone.Hooks), "The test account can write to an owner read/search directory.");
            ProcessResult result = RunGitPipeProbe(probe, "origin", PipeAddress, input);
            Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, PipeProbeFailure(result));
            Assert.Equal("fixture refs\n", File.ReadAllText(Path.Combine(probe.Root, "output")));
        }
        finally { File.SetUnixFileMode(clone.Hooks, original); }
    }

    [Theory]
    [InlineData("native")]
    [InlineData("bash")]
    [InlineData("sh")]
    public void LinuxKeptHooksRunWithANoExecTemporaryRoot(string interpreter)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("This fixture mounts a Linux noexec filesystem.");
            return;
        }
        if (Environment.GetEnvironmentVariable(HostedNoExecRoot) is { } executableRoot)
        {
            using RegularFileHandle.OpenedDirectory temporary = RegularFileHandle.OpenUnredirectedRoot(Path.GetTempPath());
            Assert.Equal("is mounted noexec", temporary.UnixExecutableStagingProblem());
            CheckUnixSnapshot(interpreter, executableRoot, hooksWritable: true, noExec: true);
            CheckUnixSnapshot(interpreter, executableRoot, hooksWritable: false, noExec: true);
            return;
        }
        const string unshare = "/usr/bin/unshare";
        const string setpriv = "/usr/bin/setpriv";
        Assert.SkipUnless(File.Exists(unshare) && File.Exists(setpriv) && File.Exists("/usr/bin/mount"),
            "The Linux mount namespace or privilege tools are unavailable.");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        string mountPoint = Directory.CreateDirectory(Path.Combine(probe.Root, "noexec")).FullName;
        var start = new ProcessStartInfo(unshare)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = probe.Root,
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment[ExecutableFixtureRoot] = probe.Root;
        start.Environment[ExecutableFixtureKind] = interpreter;
        start.Environment["LC_ALL"] = "C";
        const string mountAndRun = """
            printf '%s\n' fixture-namespace-started
            /usr/bin/mount -t tmpfs -o noexec,nosuid,nodev tmpfs "$1" || exit 77
            printf '#!/bin/sh\nexit 0\n' > "$1/execute-control" || exit 79
            /bin/chmod 700 "$1/execute-control" || exit 79
            "$1/execute-control" >/dev/null 2>&1
            [ "$?" -eq 126 ] || exit 79
            printf '%s\n' fixture-noexec-confirmed
            root_owner=$(/usr/bin/stat -c '%u' /) || exit 79
            [ "$root_owner" = 0 ] || exit 78
            export TMPDIR="$1"
            shift
            exec "$@"
            """;
        string child = typeof(GitPushGuardHookTests).FullName + "." + nameof(LinuxNoExecChild);
        // UID 0 in the namespace must still obey the fixture's owner read/search mode.
        foreach (string argument in new[] { "--user", "--map-root-user", "--mount", "--fork", "--", "/bin/sh", "-c",
            mountAndRun, "noexec fixture", mountPoint, setpriv, "--bounding-set=-dac_override,-dac_read_search", "--", ProgramPath.Resolve("dotnet"),
            typeof(GitPushGuardHookTests).Assembly.Location, "--filter-method", child })
            start.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(start, TimeSpan.FromSeconds(45),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.SkipWhen(result is { Outcome: ProcessOutcome.Exited, ExitCode: 1 }
            && !result.StandardOutput.Contains("fixture-namespace-started", StringComparison.Ordinal)
            && (result.StandardError.Contains("Operation not permitted", StringComparison.Ordinal)
                || result.StandardError.Contains("Permission denied", StringComparison.Ordinal)),
            "The runner refused an unprivileged user/mount namespace (unshare exit 1).");
        Assert.SkipWhen(result is { Outcome: ProcessOutcome.Exited, ExitCode: 77 },
            "The unprivileged mount namespace could not mount the noexec tmpfs.");
        Assert.SkipWhen(result is { Outcome: ProcessOutcome.Exited, ExitCode: 78 }
            && result.StandardOutput.Contains("fixture-noexec-confirmed", StringComparison.Ordinal),
            "The user namespace maps the host root owner outside its trusted UID range.");
        Assert.Contains("fixture-noexec-confirmed", result.StandardOutput, StringComparison.Ordinal);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 },
            $"The noexec test child reported {result.Outcome}/{result.ExitCode}.");
        Assert.True(File.Exists(Path.Combine(probe.Root, "fixture-noexec-matrix-confirmed")));
    }

    [Fact]
    public void LinuxNoExecChild()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable(ExecutableFixtureRoot) is not { } root
            || Environment.GetEnvironmentVariable(ExecutableFixtureKind) is not { } interpreter) return;
        CheckUnixSnapshot(interpreter, root, hooksWritable: true, noExec: true);
        CheckUnixSnapshot(interpreter, root, hooksWritable: false, noExec: true);
        File.WriteAllText(Path.Combine(root, "fixture-noexec-matrix-confirmed"), "fixture");
    }

    [UnsupportedOSPlatform("windows")]
    private static void CheckUnixSnapshot(string interpreter, string executableRoot, bool hooksWritable, bool noExec)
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

        UnixFileMode original = File.GetUnixFileMode(clone.Hooks);
        if (!hooksWritable) File.SetUnixFileMode(clone.Hooks, OwnerSearch);
        try
        {
            if (!hooksWritable)
            {
                bool enforced = !CanWriteFixtureDirectory(probe, clone.Hooks);
                if (noExec) Assert.True(enforced, "The test account did not obey owner read/search mode.");
                else Assert.SkipUnless(enforced, "The test account can write to an owner read/search directory.");
            }

            GitPushGuardHooks.Finding report = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false);
            string? snapshot = null;
            ProcessResult Run() => RunSavedFixture(probe, probe.Repository, Path.GetRelativePath(probe.Repository, hook),
                input, "inspect", PipeAddress, environment: (PipeMarker, "saved-hook fixture"), afterVerification: () =>
                {
                    string parent = noExec ? clone.Hooks : WorkspacePaths.Canonical(Path.GetTempPath());
                    snapshot = Assert.Single(CheckoutSnapshots(clone, parent));
                    Assert.Equal(OwnerSearch | UnixFileMode.UserWrite, File.GetUnixFileMode(snapshot));
                    Assert.Equal(OwnerSearch, File.GetUnixFileMode(Path.Combine(snapshot, GitPushGuardShim.Previous)));
                    Assert.Equal(FixtureOwner(probe, probe.Root), FixtureOwner(probe, snapshot));
                });
            if (noExec && !hooksWritable)
            {
                ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => Run());
                Assert.Contains("temporary root is mounted noexec", refusal.Message, StringComparison.Ordinal);
                Assert.Contains("hooks directory is unwritable", refusal.Message, StringComparison.Ordinal);
                Assert.Equal("missing", report.State);
                Assert.Equal(refusal.Message, report.Detail);
            }
            else
            {
                Assert.Equal("present", report.State);
                ProcessResult result = Run();
                Assert.Equal(23, result.ExitCode);
                Assert.EndsWith(refs, result.StandardOutput, StringComparison.Ordinal);
                Assert.NotNull(snapshot);
                Assert.False(Directory.Exists(snapshot));
            }
        }
        finally { File.SetUnixFileMode(clone.Hooks, original); }
    }

    private static IEnumerable<string> CheckoutSnapshots(GitPushGuardHooks.Location clone, string parent)
    {
        string id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(clone.Identity)));
        return Directory.EnumerateDirectories(parent, $"vericairn-saved-hook-{id}-*");
    }

    private static bool CanWriteFixtureDirectory(RepositoryProgramProbe probe, string path)
    {
        ProcessResult result = RunUnixFixture(probe, "/bin/sh", "-c", "test -w \"$1\"", "fixture", path);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 or 1 });
        return result.ExitCode == 0;
    }

    private static string FixtureOwner(RepositoryProgramProbe probe, string path)
    {
        string[] arguments = OperatingSystem.IsMacOS() ? ["-f", "%u", path] : ["-c", "%u", path];
        ProcessResult result = RunUnixFixture(probe, "/usr/bin/stat", arguments);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, "The snapshot owner could not be observed.");
        return result.StandardOutput.Trim();
    }

    private static ProcessResult RunUnixFixture(RepositoryProgramProbe probe, string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = probe.Root,
        };
        RepositoryProgramProbe.Allowlist(start);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
    }
}
