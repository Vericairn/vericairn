// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Adapters.Git;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Theory]
    [InlineData("apphost", false)]
    [InlineData("dotnet", false)]
    [InlineData("dotnet", true)]
    [InlineData("single-file", false)]
    public void InstalledGuardUsesTheAbsoluteCliLauncher(string host, bool aliasedTemporaryRoot)
    {
        Assert.SkipWhen(aliasedTemporaryRoot && !OperatingSystem.IsMacOS(), "This fixture exercises the macOS temporary directory alias.");
        string[] command;
        if (host == "dotnet")
        {
            command = [ProgramPath.Resolve("dotnet"), typeof(CliApp).Assembly.Location];
        }
        else if (host == "single-file")
        {
            string? executable = Environment.GetEnvironmentVariable("VERICAIRN_TEST_GUARD_PUBLISHED");
            if (executable is null) Assert.Skip("Set VERICAIRN_TEST_GUARD_PUBLISHED to the verified single-file CLI.");
            Assert.True(Path.IsPathFullyQualified(executable) && File.Exists(executable));
            command = [executable];
        }
        else
        {
            command = [CliHarness.BuiltExecutable];
        }

        string estate = CliHarness.TempDirectory("guard-launcher");
        using var probe = GuardProbe();
        string? temporaryAlias = null;
        try
        {
            if (aliasedTemporaryRoot)
            {
                string temporary = Directory.CreateDirectory(Path.Combine(probe.Root, "temporary")).FullName;
                temporaryAlias = Path.Combine(probe.Root, "temporary alias");
                Directory.CreateSymbolicLink(temporaryAlias, temporary);
            }

            string resource = Adopt(estate, probe.Repository);
            ProcessResult install = Run(command[0], [.. command.Skip(1), "--estate", estate, "sources", "clone",
                probe.Repository, "--resource", resource]);
            Assert.True(install.ExitCode == 0, $"The {host} enrollment exited {install.Outcome}/{install.ExitCode}.");

            GitPushGuardShim.Binding? binding = GitPushGuardShim.ReadBinding(File.ReadAllBytes(Hook(probe.Repository)));
            Assert.NotNull(binding);
            Assert.Equal(command, binding.Command);
            ProcessResult refused = Run("git", ["hook", "run", "pre-push", "--", "origin", "https://example.invalid/wrong.git"]);
            Assert.NotEqual(0, refused.ExitCode);
            Assert.True(refused.StandardError.Contains("guard.remote", StringComparison.Ordinal),
                $"The {host} guard did not report guard.remote ({refused.Outcome}/{refused.ExitCode}).");

            ProcessResult Run(string program, string[] args)
            {
                var info = new ProcessStartInfo(program)
                {
                    WorkingDirectory = probe.Repository, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                RepositoryProgramProbe.Allowlist(info);
                info.Environment[VericairnHome.EnvironmentVariable] =
                    Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable)!;
                CliChildCustody.Isolate(info, startupHook: false);
                if (temporaryAlias is not null) info.Environment["TMPDIR"] = temporaryAlias;
                info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(probe.Root, "bundle");
                foreach (string arg in args) info.ArgumentList.Add(arg);
                return BoundedProcess.Run(info, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            if (temporaryAlias is not null && new DirectoryInfo(temporaryAlias).LinkTarget is not null)
                Directory.Delete(temporaryAlias);
            CliHarness.Delete(estate);
        }
    }
}
