// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitPushGuardHookTests
{
    private const string AncestryFixtureRoot = "VERICAIRN_TEST_ANCESTRY_FIXTURE_ROOT";
    private const string AncestryFixtureResult = "VERICAIRN_TEST_ANCESTRY_FIXTURE_RESULT";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnixSnapshotChecksAncestryBeforeUsingAnOwnedStagingDirectory(bool bothUnsafe)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This fixture uses Unix ownership and permissions.");
            return;
        }
        using var parent = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string shared = Directory.CreateDirectory(Path.Combine(parent.Root, "shared")).FullName;
        File.SetUnixFileMode(shared, owner | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        string temporary = Directory.CreateDirectory(Path.Combine(shared, "own-temp"), owner).FullName;
        string resultPath = Path.Combine(parent.Root, "ancestry-result");
        var start = new ProcessStartInfo(ProgramPath.Resolve("dotnet"))
        {
            WorkingDirectory = parent.Root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment["TMPDIR"] = temporary;
        start.Environment[AncestryFixtureRoot] = bothUnsafe ? shared : parent.Root;
        start.Environment[AncestryFixtureResult] = resultPath;
        string child = typeof(GitPushGuardHookTests).FullName + "." + nameof(UnixSnapshotAncestryChild);
        foreach (string argument in new[] { typeof(GitPushGuardHookTests).Assembly.Location, "--filter-method", child })
            start.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 },
            $"The ancestry test child reported {result.Outcome}/{result.ExitCode}.\n{result.StandardOutput}");
        Assert.Equal(bothUnsafe ? "refused" : "fallback", File.ReadAllText(resultPath));
    }

    [Fact]
    public void UnixSnapshotAncestryChild()
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable(AncestryFixtureRoot) is not { } root
            || Environment.GetEnvironmentVariable(AncestryFixtureResult) is not { } resultPath) return;
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks, root);
        GitPushGuardHooks.Location clone = GitPushGuardHooks.Locate(probe.Repository);
        string hook = Path.Combine(clone.Hooks, GitPushGuardShim.Hook);
        string launcher = GuardLauncher(probe);
        Executable(hook, "#!/bin/sh\nexit 23\n");
        GitPushGuardHooks.Install(clone, probe.Root, "repository", [launcher], keepExisting: true);

        string path = Path.GetRelativePath(probe.Repository, hook);
        string input = Path.Combine(probe.Repository, "README.md");
        GitPushGuardHooks.Finding report = GitPushGuardHooks.Probe(clone.Root, probe.Root, "repository", [launcher], repair: false);
        string? used = null;
        ProcessResult Run() => RunSavedFixture(probe, probe.Repository, path, input, "origin", PipeAddress,
            afterVerification: () => used = Assert.Single(CheckoutSnapshots(clone, clone.Hooks)));
        if ((File.GetUnixFileMode(root) & UnixFileMode.GroupWrite) != 0)
        {
            ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => Run());
            Assert.Contains("temporary root has unsafe snapshot ancestry", refusal.Message, StringComparison.Ordinal);
            Assert.Contains("hooks directory has unsafe snapshot ancestry", refusal.Message, StringComparison.Ordinal);
            Assert.Equal("missing", report.State);
            Assert.Equal(refusal.Message, report.Detail);
            File.WriteAllText(resultPath, "refused");
        }
        else
        {
            Assert.Equal("present", report.State);
            Assert.Equal(23, Run().ExitCode);
            Assert.NotNull(used);
            Assert.False(Directory.Exists(used));
            File.WriteAllText(resultPath, "fallback");
        }
    }
}
