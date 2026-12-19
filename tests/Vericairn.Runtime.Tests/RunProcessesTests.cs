// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RunProcessesTests
{
    private const string BeforeLinuxStart = "1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18";

    [Fact]
    public async Task LinuxKeepsALiveHarnessWhoseStartWasRecordedByAnotherProcess()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux .NET readers derive different UTC starts for the same procfs process.");

        DateTimeOffset launched = DateTimeOffset.UtcNow;
        using Process harness = Process.Start(Child("silent"))!;
        try
        {
            long readerUtcTicks = harness.StartTime.ToUniversalTime().Ticks;
            RunObservedState? recorded = null;
            // Boot time is sampled once in each .NET process. If one sample happens to match at 100-nanosecond
            // precision, read from another process so the assertion below exercises an actual disagreement.
            for (int attempt = 0; attempt < 8 && recorded is null; attempt++)
            {
                ProcessStartInfo start = Child("record-run-start");
                start.ArgumentList.Add(harness.Id.ToString(CultureInfo.InvariantCulture));
                using Process recorder = Process.Start(start)!;
                try
                {
                    CancellationToken cancellation = TestContext.Current.CancellationToken;
                    Task<string> output = recorder.StandardOutput.ReadToEndAsync(cancellation);
                    await recorder.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
                    Assert.Equal(0, recorder.ExitCode);
                    ProcessHarness.RecordedRunStart sample =
                        JsonSerializer.Deserialize<ProcessHarness.RecordedRunStart>(await output, ProtocolJson.Options)!;
                    Assert.Equal(recorder.Id, sample.State.Supervisor);
                    Assert.Equal(harness.Id, sample.State.ProcessId);
                    if (sample.LegacyUtcTicks != readerUtcTicks) recorded = sample.State;
                }
                finally
                {
                    await EndChild(recorder);
                }
            }

            Assert.NotNull(recorded);
            Assert.False(harness.HasExited);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.NotNull(recorded.ProcessLinuxPidInode);
            Assert.Equal(recorded.ProcessLinuxPidInode.HasValue ? ProcessJudgment.Alive : ProcessJudgment.Unresolved,
                RunProcesses.Harness(recorded, launched).Judgment);
            Assert.Equal(FakeHarness.ProcessStart(harness.Id), recorded.ProcessStartedBootTicks);
            Assert.NotNull(recorded.LinuxBootId);
        }
        finally
        {
            await EndChild(harness);
        }
    }

    [Theory]
    [InlineData("run harness (nested) )", "S", false)]
    [InlineData("run) S 123 (harness", "Z", true)]
    [InlineData("run harness", "X", true)]
    public void LinuxStatReadsField22AfterTheLastClosingParenthesis(string name, string status, bool exited)
    {
        string stat = $"42 ({name}) {status} {BeforeLinuxStart} 9876543210 23 24\n";

        Assert.Equal(new LinuxProcessStat(9876543210L, exited), RunProcesses.ParseLinuxStat(stat));
    }

    [Theory]
    [InlineData("42 (run harness) R 1 2")]
    [InlineData("42 (run harness R " + BeforeLinuxStart + " 100")]
    [InlineData("42 (run harness) R " + BeforeLinuxStart + " not-a-number")]
    [InlineData("42 (run harness) R " + BeforeLinuxStart + " -1")]
    public void ShortOrMalformedLinuxStatDoesNotEstablishAStart(string stat)
    {
        Assert.Null(RunProcesses.ParseLinuxStat(stat));
    }

    [Fact]
    public void MissingLinuxStatMeansTheProcessIsGone()
    {
        string scratch = Directory.CreateTempSubdirectory("vericairn-process-stat-").FullName;
        try
        {
            Assert.Equal(new LinuxProcessStat(null, true), RunProcesses.ReadLinuxStat(Path.Combine(scratch, "stat")));
        }
        finally
        {
            Directory.Delete(scratch);
        }
    }

    [Fact]
    public void RecordedIdentityDistinguishesALiveProcessFromAReusedPid()
    {
        DateTimeOffset launched = DateTimeOffset.UtcNow;
        var state = new RunObservedState { ProcessId = Environment.ProcessId, Supervisor = Environment.ProcessId };
        RunProcesses.ReadStarts(state);

        ProcessJudgment expected = OperatingSystem.IsLinux() && state.ProcessLinuxPidInode is null
            ? ProcessJudgment.Unresolved : ProcessJudgment.Alive;
        Assert.Equal(new ProcessObservation(expected), RunProcesses.Harness(state, launched));

        if (OperatingSystem.IsLinux())
        {
            Assert.Null(state.ProcessStartedUtcTicks);
            long start = Assert.IsType<long>(state.ProcessStartedBootTicks);
            Guid boot = Assert.IsType<Guid>(state.LinuxBootId);
            state.ProcessLinuxPidInode = null;
            state.ProcessStartedBootTicks = start + 1;
            Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true), RunProcesses.Harness(state, launched));
            state.ProcessStartedBootTicks = start;
            var earlierBoot = new Guid("3fbbddfa-7c7a-4dfa-8a84-bc2bdc542fb0");
            state.LinuxBootId = earlierBoot == boot ? new Guid("3775ef79-b010-4fe7-8a20-85cea1b5f707") : earlierBoot;
            Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved), RunProcesses.Harness(state, launched));
        }
        else
        {
            Assert.Null(state.ProcessStartedBootTicks);
            long start = Assert.IsType<long>(state.ProcessStartedUtcTicks);
            state.ProcessStartedUtcTicks = start + 1;
            Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true), RunProcesses.Harness(state, launched));
        }
    }

    [Fact]
    public void LegacyUtcStateKeepsItsLiveProcessWhenTheRecordedStartCouldMatch()
    {
        DateTimeOffset launched = DateTimeOffset.UtcNow;
        using Process process = Process.GetCurrentProcess();
        long utc = process.StartTime.ToUniversalTime().Ticks;
        RunObservedState state = LegacyState(process.Id, utc);
        Assert.Equal(OperatingSystem.IsLinux() ? ProcessJudgment.Unresolved : ProcessJudgment.Alive,
            RunProcesses.Harness(state, launched).Judgment);

        // Different estimates near the retained launch leave the old Linux identity unresolved.
        state.ProcessStartedUtcTicks = utc - 1;
        Assert.Equal(OperatingSystem.IsLinux() ? new(ProcessJudgment.Unresolved) : new ProcessObservation(ProcessJudgment.Gone, Reused: true),
            RunProcesses.Harness(state, launched));
    }

    [Fact]
    public async Task AnExitedProcessRequiresRecordedPidProvenanceOnLinux()
    {
        DateTimeOffset launched = DateTimeOffset.UtcNow;
        using Process process = Process.Start(Child("silent"))!;
        var current = new RunObservedState { ProcessId = process.Id, Supervisor = Environment.ProcessId };
        RunObservedState legacy;
        try
        {
            RunProcesses.ReadStarts(current);
            legacy = LegacyState(process.Id, process.StartTime.ToUniversalTime().Ticks);
        }
        finally
        {
            await EndChild(process);
        }

        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone), RunProcesses.Harness(current, launched));
        Assert.Equal(OperatingSystem.IsLinux() ? ProcessJudgment.Unresolved : ProcessJudgment.Gone,
            RunProcesses.Harness(legacy, launched).Judgment);
    }

    [Fact]
    public void AStateWithoutAStartUsesTheFiveSecondLaunchWindowOnMacOSAndWindows()
    {
        using Process process = Process.GetCurrentProcess();
        DateTimeOffset processStart = process.StartTime.ToUniversalTime();
        var state = new RunObservedState { ProcessId = process.Id };

        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved), RunProcesses.Harness(state, processStart.AddSeconds(-4)));
        Assert.Equal(OperatingSystem.IsLinux() ? new ProcessObservation(ProcessJudgment.Unresolved) : new(ProcessJudgment.Gone, Reused: true),
            RunProcesses.Harness(state, processStart.AddSeconds(-6)));
    }

    private static RunObservedState LegacyState(int pid, long utc) =>
        JsonSerializer.Deserialize<RunObservedState>(
            FormattableString.Invariant($$"""{"processId":{{pid}},"processStartedUtcTicks":{{utc}}}"""), ProtocolJson.Options)!;

    private static ProcessStartInfo Child(string scenario)
    {
        ProcessStartInfo start = ProcessHarness.Command(scenario);
        start.Environment.Clear();
        foreach (string name in new[] { "HOME", "TMPDIR", "TEMP", "TMP", "SystemRoot", "DOTNET_ROOT", "DOTNET_EnableDiagnostics" })
        {
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        }

        start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
        return start;
    }

    private static async Task EndChild(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            // It exited before the kill was sent.
        }

        await process.WaitForExitAsync().WaitAsync(TestTiming.HangTimeout);
    }
}
