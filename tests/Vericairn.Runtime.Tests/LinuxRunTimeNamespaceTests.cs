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

        bool hosted = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        Assert.SkipUnless(hosted || File.Exists("/usr/bin/unshare") && File.Exists("/usr/bin/timeout"),
            "This Linux host lacks the util-linux namespace launcher or coreutils timeout.");
        bool privileged = (await InTimeNamespace(Start("/usr/bin/true"), privileged: false)).Exit != 0;
        if (privileged)
        {
            Assert.SkipUnless(hosted, "This Linux host does not allow an unprivileged time namespace.");
            Assert.Equal(0, (await InTimeNamespace(Start("/usr/bin/true"), privileged: true)).Exit);
        }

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

            (int exit, string output) = await InTimeNamespace(probe, privileged);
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

            Assert.Equal(new ProcessObservation(ProcessJudgment.Alive), RunProcesses.Harness(original, launched));
            Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved), RunProcesses.Harness(sample.State, launched));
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
        finally
        {
            try
            {
                if (!harness.HasExited) harness.Kill();
            }
            catch (InvalidOperationException) when (harness.HasExited)
            {
                // The process exited before the signal.
            }
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            await harness.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
        }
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

    private static async Task<(int Exit, string Output)> InTimeNamespace(ProcessStartInfo command, bool privileged)
    {
        // The timeout, unshare's parent-death signal and the original runner identity bound the recorder's lifetime and access.
        ProcessStartInfo start = Start(privileged ? "/usr/bin/sudo" : "/usr/bin/timeout");
        if (privileged)
            foreach (string argument in new[] { "-n", "/usr/bin/timeout" }) start.ArgumentList.Add(argument);

        foreach (string argument in new[] { "--signal=KILL", "30s", "/usr/bin/unshare", "--time", "--fork", "--kill-child", "--boottime", "300" })
            start.ArgumentList.Add(argument);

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
