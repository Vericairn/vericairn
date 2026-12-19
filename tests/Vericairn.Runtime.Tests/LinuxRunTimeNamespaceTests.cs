// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class LinuxRunTimeNamespaceTests
{
    [Fact]
    public async Task AnOffsetReaderDoesNotMistakeTheSameLiveHarnessForPidReuse()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux procfs reports field 22 in the reading process's time namespace.");

        string[] options = ["--time", "--boottime", "300"];
        bool privileged = await RequireNamespace("time", options);

        using Process harness = Process.Start(Child("silent"))!;
        DateTimeOffset launched = DateTimeOffset.UtcNow;
        try
        {
            var original = new RunObservedState { ProcessId = harness.Id, Supervisor = Environment.ProcessId };
            RunProcesses.ReadStarts(original);
            string pid = harness.Id.ToString(CultureInfo.InvariantCulture);
            long originalRawTick = RawTick(File.ReadAllText($"/proc/{pid}/stat"));

            ProcessStartInfo recorder = Child("record-run-start");
            recorder.ArgumentList.Add(pid);
            ProcessStartInfo probe = Start("/bin/sh");
            foreach (string argument in new[]
            {
                "-c", """
                /usr/bin/readlink /proc/self/ns/pid && /bin/cat "/proc/$1/stat" || exit 1
                shift
                exec "$@"
                """, "record-start", pid, recorder.FileName,
            }.Concat(recorder.ArgumentList))
                probe.ArgumentList.Add(argument);

            (int exit, string output) = await InNamespace(probe, privileged, options);
            Assert.Equal(0, exit);
            using var lines = new StringReader(output);
            Assert.Equal(new FileInfo("/proc/self/ns/pid").LinkTarget, lines.ReadLine());
            Assert.NotEqual(originalRawTick, RawTick(lines.ReadLine()!));
            ProcessHarness.RecordedRunStart sample =
                JsonSerializer.Deserialize<ProcessHarness.RecordedRunStart>(lines.ReadToEnd(), ProtocolJson.Options)!;
            Assert.Equal(harness.Id, sample.State.ProcessId);
            Assert.NotNull(original.LinuxBootId);
            Assert.Equal(original.LinuxBootId, sample.State.LinuxBootId);
            Assert.NotNull(sample.State.ProcessStartedBootTicks);
            Assert.False(harness.HasExited);

            LinuxProcessView originalView = Assert.IsType<LinuxProcessView>(original.LinuxView);
            LinuxProcessView offsetView = Assert.IsType<LinuxProcessView>(sample.State.LinuxView);
            Assert.Equal(originalView.PidNamespace, offsetView.PidNamespace);
            Assert.NotNull(originalView.BootOffsetNanoseconds);
            Assert.NotNull(offsetView.BootOffsetNanoseconds);
            Assert.NotEqual(originalView.BootOffsetNanoseconds, offsetView.BootOffsetNanoseconds);

            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.NotNull(original.ProcessLinuxPidInode);
            Assert.Equal(original.ProcessLinuxPidInode.HasValue ? ProcessJudgment.Alive : ProcessJudgment.Unresolved,
                RunProcesses.Harness(original, launched).Judgment);
            Assert.Equal(original.ProcessLinuxPidInode, sample.State.ProcessLinuxPidInode);
            ProcessJudgment expected = sample.State.ProcessLinuxPidInode.HasValue
                ? ProcessJudgment.Alive : ProcessJudgment.Unresolved;
            Assert.Equal(new ProcessObservation(expected), RunProcesses.Harness(sample.State, launched));
            ulong? observedInode = sample.State.ProcessLinuxPidInode;
            sample.State.ProcessLinuxPidInode = null;
            Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved), RunProcesses.Harness(sample.State, launched));
            sample.State.ProcessLinuxPidInode = observedInode;
            Assert.Equal(ProcessJudgment.Gone, RunProcesses.Supervisor(sample.State, launched).Judgment);

            string home = Directory.CreateTempSubdirectory("vericairn-offset-run-").FullName;
            try
            {
                string run = Directory.CreateDirectory(Path.Combine(home, "estates", "fixture", "runs", "offset")).FullName;
                sample.State.LaunchedAt = RecordParser.FormatTimestamp(launched);
                File.WriteAllText(Path.Combine(run, "state.json"), JsonSerializer.Serialize(sample.State, ProtocolJson.Options));
                Assert.True(CustodyGuard.UnsettledAgentRuns(home));
            }
            finally
            {
                Directory.Delete(home, recursive: true);
            }
        }
        finally { await StopFixture(harness); }
    }

    [Fact]
    public async Task ALegacySnapshotCannotProveLocalAbsenceInAnotherPidNamespace()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires a Linux PID namespace with its own procfs and a live outer process group.");
        string[] options = ["--pid", "--mount-proc"];
        bool privileged = await RequireNamespace("PID", options);
        string parentView = Assert.IsType<string>(new FileInfo("/proc/self/ns/pid").LinkTarget);

        string home = Directory.CreateTempSubdirectory("vericairn-pid-run-").FullName;
        ProcessStartInfo hold = Start("/usr/bin/sleep");
        hold.WorkingDirectory = Environment.CurrentDirectory;
        hold.ArgumentList.Add("60");
        try
        {
            ContainedProcess harness = ContainedProcess.Start(hold);
            try
            {
                RunObservedState legacy;
                using (Process supervisor = Process.Start(hold)!)
                {
                    try
                    {
                        using Process process = Process.GetProcessById(harness.Id);
                        legacy = new RunObservedState
                        {
                            ProcessId = harness.Id,
                            ProcessStartedUtcTicks = process.StartTime.ToUniversalTime().Ticks,
                            Supervisor = supervisor.Id,
                            SupervisorStartedUtcTicks = supervisor.StartTime.ToUniversalTime().Ticks,
                            LaunchedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
                        };
                    }
                    finally { await StopFixture(supervisor); }
                }

                string run = Directory.CreateDirectory(Path.Combine(home, "estates", "fixture", "runs", "pid-view")).FullName;
                string path = Path.Combine(run, "state.json");
                File.WriteAllText(path, JsonSerializer.Serialize(legacy, ProtocolJson.Options));
                ProcessStartInfo reader = Child("observe-legacy-pid-view");
                reader.ArgumentList.Add(home);
                reader.ArgumentList.Add(path);

                (int code, string output) = await InNamespace(reader, privileged, options);
                Assert.Equal(0, code);
                Assert.False(harness.WaitForExit(TimeSpan.Zero));
                Assert.False(ContainedProcess.UnixGroupGone(harness.Id));
                var report = Assert.IsType<ProcessHarness.LegacyPidViewReport>(
                    JsonSerializer.Deserialize<ProcessHarness.LegacyPidViewReport>(output, ProtocolJson.Options));
                Assert.NotNull(report.PidNamespace);
                Assert.NotEqual(parentView, report.PidNamespace);
                Assert.True(report.SupervisorAbsent);
                Assert.True(report.HarnessAbsent);
                Assert.True(report.GroupAbsent);
                Assert.Equal(ProcessJudgment.Unresolved, report.Supervisor);
                Assert.Equal(ProcessJudgment.Unresolved, report.Boundary);
                Assert.True(report.CustodyHeld);
            }
            finally
            {
                try { harness.Signal(force: true); }
                finally { harness.Close(); }
            }
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    private static async Task StopFixture(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            // The process exited before the signal.
        }
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await process.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
    }

    private static long RawTick(string stat) =>
        long.Parse(stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[19],
            CultureInfo.InvariantCulture);

    private static ProcessStartInfo Child(string scenario) => Allowlisted(ProcessHarness.Command(scenario));

    private static ProcessStartInfo Start(string executable) => Allowlisted(new ProcessStartInfo(executable)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    });

    private static ProcessStartInfo Allowlisted(ProcessStartInfo start)
    {
        start.Environment.Clear();
        foreach (string name in new[] { "HOME", "TMPDIR", "DOTNET_ROOT", "DOTNET_EnableDiagnostics" })
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
        return start;
    }

    private static async Task<bool> RequireNamespace(string name, string[] options)
    {
        bool hosted = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        Assert.SkipUnless(hosted || File.Exists("/usr/bin/unshare") && File.Exists("/usr/bin/timeout"),
            "This Linux host lacks the util-linux namespace launcher or coreutils timeout.");
        bool privileged = (await InNamespace(Start("/usr/bin/true"), privileged: false, options)).Exit != 0;
        if (privileged)
        {
            Assert.SkipUnless(hosted, $"This Linux host does not allow an unprivileged {name} namespace.");
            Assert.Equal(0, (await InNamespace(Start("/usr/bin/true"), privileged: true, options)).Exit);
        }
        return privileged;
    }

    private static async Task<(int Exit, string Output)> InNamespace(ProcessStartInfo command, bool privileged, string[] options)
    {
        // The timeout, unshare's parent-death signal and the original runner identity bound the recorder's lifetime and access.
        ProcessStartInfo start = Start(privileged ? "/usr/bin/sudo" : "/usr/bin/timeout");
        if (privileged)
            foreach (string argument in new[] { "-n", "/usr/bin/timeout" }) start.ArgumentList.Add(argument);

        foreach (string argument in new[] { "--signal=KILL", "30s", "/usr/bin/unshare", "--fork", "--kill-child" })
            start.ArgumentList.Add(argument);
        foreach (string argument in options) start.ArgumentList.Add(argument);

        if (privileged)
        {
            foreach (string argument in new[]
            {
                "/usr/bin/setpriv", "--reuid", getuid().ToString(CultureInfo.InvariantCulture),
                "--regid", getgid().ToString(CultureInfo.InvariantCulture), "--clear-groups", "--no-new-privs",
            })
                start.ArgumentList.Add(argument);
        }
        else
        {
            start.ArgumentList.Add("--user");
            start.ArgumentList.Add("--map-current-user");
        }

        start.ArgumentList.Add("/usr/bin/env");
        start.ArgumentList.Add("-i");
        foreach ((string name, string? value) in command.Environment) start.ArgumentList.Add(name + "=" + value);
        start.ArgumentList.Add(command.FileName);
        foreach (string argument in command.ArgumentList) start.ArgumentList.Add(argument);

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TestTiming.HangTimeout);
        await stderr.WaitAsync(TestTiming.HangTimeout);
        return (process.ExitCode, await stdout.WaitAsync(TestTiming.HangTimeout));
    }

    [DllImport("libc")]
    private static extern uint getuid();

    [DllImport("libc")]
    private static extern uint getgid();
}
