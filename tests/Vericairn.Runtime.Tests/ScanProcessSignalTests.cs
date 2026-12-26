// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vericairn.Adapters.Git;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-250: a process that gets a termination signal or a hang-up during a scan leaves nothing of it. The process is this test's own
/// executable, which runs the shipped scanner over a small repository. A stand-in for gitleaks stops at its read of the commits' texts, so
/// each signal arrives while the scan's folder holds them.
/// </summary>
public sealed class ScanProcessSignalTests : IDisposable
{
    private const string ProcessFixture = "--vericairn-scan-process";
    private const int Hangup = 1;
    private const int Terminate = 15;

    private readonly string root = Path.Combine(Path.GetTempPath(), "vericairn-scan-process-" + Guid.NewGuid().ToString("N"));

    private string Work => Path.Combine(root, "work");

    private string Temporary => Path.Combine(root, "temporary");

    private string Reading => Path.Combine(root, "state", "reading");

    private string Release => Path.Combine(root, "state", "release");

    [Theory]
    [InlineData(Terminate)]
    [InlineData(Hangup)]
    public async Task AProcessThatASignalEndsLeavesNothingOfItsScan(int signal)
    {
        (Process process, int reader) = await StartScan("ends");
        using (process)
        {
            Assert.Equal(0, kill(process.Id, signal));
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

            // The signal still ends the process, as the system reports it.
            Assert.Equal(128 + signal, process.ExitCode);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Temporary));
            Assert.Empty(await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken));
            Assert.NotEqual(0, kill(reader, 0));
        }
    }

    // The daemon's host answers the signal itself and ends its work in order. A scan that is running then goes on.
    [Theory]
    [InlineData(Terminate)]
    [InlineData(Hangup)]
    public async Task AProcessThatAnswersTheSignalItselfFinishesItsScan(int signal)
    {
        (Process process, _) = await StartScan("answers");
        using (process)
        {
            Assert.Equal(0, kill(process.Id, signal));
            Assert.Equal("answered", await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            Assert.True(File.Exists(TextsOfTheScan()));
            await File.WriteAllTextAsync(Release, string.Empty, TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

            Assert.Equal("passed", (await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken)).Trim());
            Assert.Equal(0, process.ExitCode);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Temporary));
        }
    }

    // Review 1353: the runtime's handler runs although the signal was ignored, and cannot tell. The scan stops and the push is refused.
    [Fact]
    public async Task AProcessStartedWithTheTerminationSignalIgnoredGoesOnAndItsScanEndsIncomplete()
    {
        (Process process, _) = await StartScan("ignores");
        using (process)
        {
            Assert.Equal(0, kill(process.Id, Terminate));
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

            Assert.Equal("incomplete", (await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken)).Trim());
            Assert.Equal(0, process.ExitCode);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Temporary));
        }
    }

    // Starts the scan in a process of its own and waits until the stand-in reads the texts. Answers that process and the stand-in's id.
    private async Task<(Process Process, int Reader)> StartScan(string mode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has neither signal.");
        TestPrerequisites.RequireGit();
        foreach (string folder in new[] { Work, Temporary, Path.GetDirectoryName(Reading)!, Path.Combine(root, "bin") }) Directory.CreateDirectory(folder);
        string gitleaks = Path.Combine(root, "bin", "gitleaks");
        await File.WriteAllTextAsync(gitleaks, $$"""
            #!/bin/sh
            if [ "$1" = version ]; then echo 8.30.1; exit 0; fi
            for argument; do
              case "$argument" in
                --report-path=*) report=${argument#--report-path=};;
                --log-opts=refs/vericairn/history-text*) texts=1;;
              esac
            done
            if [ -n "$texts" ]; then
              echo $$ > '{{Reading}}.new'
              mv '{{Reading}}.new' '{{Reading}}'
              while [ ! -e '{{Release}}' ]; do sleep 0.05; done
            fi
            printf 0 > "$report"
            """, TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(gitleaks, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Git("init", "--quiet", "--initial-branch=main");
        Git("commit", "--quiet", "--allow-empty", "-m", "Initial content");
        string basis = Git("rev-parse", "HEAD");
        Git("commit", "--quiet", "--allow-empty", "-m", "A message that nobody else may keep");

        string program = Environment.ProcessPath!;
        var info = new ProcessStartInfo(mode == "ignores" ? "/bin/sh" : program) { UseShellExecute = false, RedirectStandardOutput = true };
        // The shell becomes the program, which then starts with the signal ignored.
        if (mode == "ignores") foreach (string argument in new[] { "-c", "trap '' TERM; exec \"$0\" \"$@\"", program }) info.ArgumentList.Add(argument);
        if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add(typeof(ScanProcessSignalTests).Assembly.Location);
        foreach (string argument in new[] { ProcessFixture, mode, Work, basis, Git("rev-parse", "HEAD") }) info.ArgumentList.Add(argument);
        info.Environment["TMPDIR"] = Temporary + "/";
        // The runtime's own debugging files stay when a signal ends a process.
        info.Environment["DOTNET_EnableDiagnostics"] = "0";
        info.Environment["PATH"] = Path.GetDirectoryName(gitleaks) + ":" + Environment.GetEnvironmentVariable("PATH");
        using var changed = new FileSignal(Path.GetDirectoryName(Reading)!);
        Process process = Process.Start(info)!;
        await changed.UntilAsync(() => File.Exists(Reading), "gitleaks to read the texts", TestContext.Current.CancellationToken);
        Assert.True(File.Exists(TextsOfTheScan()));
        return (process, int.Parse(await File.ReadAllTextAsync(Reading, TestContext.Current.CancellationToken), CultureInfo.InvariantCulture));
    }

    // The ref of the disposable commit that holds the messages and authors, in the one folder of the running scan.
    private string TextsOfTheScan() => Path.Combine(Assert.Single(Directory.EnumerateDirectories(Temporary, "vericairn-scan-*")),
        "texts", "refs", "vericairn", "history-text");

    [ModuleInitializer]
    internal static void RunScanProcess()
    {
        if (Environment.GetCommandLineArgs() is not [_, ProcessFixture, string mode, string clone, string basis, string head]) return;
        var scanner = new GitleaksScanner();
        // As the daemon's host does, once the command has built its scanner.
        PosixSignalRegistration[] own = mode != "answers" ? [] : [.. new[] { PosixSignal.SIGTERM, PosixSignal.SIGHUP }.Select(signal =>
            PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                Console.WriteLine("answered");
            }))];
        SecretScan scan = scanner.Scan(clone, new PushPlan("work/change", "main", head, basis, null, basis));
        // A signal that stops the scan ends the process a moment later. Until then it goes on here, and must not end by itself first.
        if (mode == "ends") Thread.Sleep(Timeout.Infinite);
        Console.WriteLine(scan.Verdict);
        foreach (PosixSignalRegistration registration in own) registration.Dispose();
        Environment.Exit(0);
    }

    private string Git(params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = Work, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "no-configuration");
        foreach (string argument in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "maintenance.auto=false", .. arguments])
            info.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, "The fixture's git command did not succeed: " + arguments[0]);
        return result.StandardOutput.Trim();
    }

    public void Dispose()
    {
        if (!Directory.Exists(root)) return;
        // Ends a stand-in that a failed row left waiting.
        if (Directory.Exists(Path.GetDirectoryName(Release))) File.WriteAllText(Release, string.Empty);
        WorkspaceCleanup.Delete(root);
    }

#pragma warning disable SYSLIB1054 // Runtime marshalling keeps the project free of unsafe code.
    [DllImport("libc", SetLastError = true)] private static extern int kill(int pid, int signal);
#pragma warning restore SYSLIB1054
}
