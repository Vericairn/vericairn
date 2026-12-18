// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class LinuxRunProcessesTests
{
    private static readonly Guid Boot = new("0b1925ce-9ead-431b-ba80-f6e6a2b8d74e");
    private static readonly Guid OtherBoot = new("4f70e1bb-2648-4ad4-ab6a-4fc822851315");
    private static readonly LinuxProcessView View = new("pid:[100]", 0);
    private static readonly DateTimeOffset Launched = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-60, 30, true)]
    [InlineData(30, null, true)]
    [InlineData(-60, 0, false)]
    [InlineData(-60, 1, false)]
    public void LegacyStartUsesOnlyOneSidedEvidence(int bootOffsetSeconds, int? startOffsetSeconds, bool gone)
    {
        var actual = new LinuxProcessReading(Boot, View, (100, false),
            EarliestStartUtcTicks: startOffsetSeconds is int seconds ? Launched.AddSeconds(seconds).UtcTicks : null,
            EarliestBootUtcTicks: Launched.AddSeconds(bootOffsetSeconds).UtcTicks);

        ProcessObservation result = RunProcesses.JudgeLinux(Launched.AddTicks(-1).UtcTicks, null, null, null, Launched, actual);

        Assert.Equal(gone ? ProcessJudgment.Gone : ProcessJudgment.Unresolved, result.Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(result, groupGone: false));
    }

    [Fact]
    public void AComparableReplacementProvesTheOriginalGroupIsGoneWithoutAnExit()
    {
        ProcessObservation replacement = RunProcesses.JudgeLinux(null, 100, Boot, View, Launched, new(Boot, View, (200, false)));
        ProcessObservation exited = RunProcesses.JudgeLinux(null, 100, Boot, View, Launched, new(Boot, View, (100, true)));

        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(replacement, groupGone: false));
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(exited, groupGone: false));
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(exited, groupGone: true));
    }

    [Theory]
    [InlineData("pid:[100]", 600_000_000_000L)]
    [InlineData("pid:[101]", 0L)]
    [InlineData(null, 0L)]
    public void AStartFromAnotherViewDoesNotProveReuse(string? pidNamespace, long offset)
    {
        var actual = new LinuxProcessReading(Boot, new(pidNamespace, offset), (200, false));

        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved),
            RunProcesses.JudgeLinux(null, 100, Boot, View, Launched, actual));
    }

    [Fact]
    public void AConflictingBootIdCannotOverrideTheLiveProcessOrGroup()
    {
        ProcessObservation live = RunProcesses.JudgeLinux(null, 100, OtherBoot, View, Launched, new(Boot, View, (100, false)));
        ProcessObservation exited = RunProcesses.JudgeLinux(null, 100, OtherBoot, View, Launched, new(Boot, View, (100, true)));

        Assert.Equal(ProcessJudgment.Unresolved, live.Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(live, groupGone: false));
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(exited, groupGone: false));
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(exited, groupGone: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void CaptureKeepsTheStartFromAnExitedStatLine(long ticks)
    {
        string stat = $"42 (run harness) Z 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 {ticks} 23";
        var parsed = RunProcesses.ParseLinuxStat(stat)!.Value;
        Assert.Equal(ticks, RunProcesses.CapturedLinuxStart((parsed.StartTicks, parsed.Exited)));
        Assert.Null(RunProcesses.CapturedLinuxStart((null, true)));
    }

    [Fact]
    public void LinuxLegacyStartDoesNotHoldAProcessThatStartedAfterTheLaunchWindow()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This case reads the actual Linux process start and boot clocks.");
        using Process process = Process.GetCurrentProcess();
        DateTimeOffset actualStart = process.StartTime.ToUniversalTime();
        var state = new RunObservedState { ProcessId = process.Id, ProcessStartedUtcTicks = actualStart.UtcTicks };

        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Harness(state, actualStart).Judgment);
        DateTimeOffset oldLaunch = actualStart.AddMinutes(-1);
        state.ProcessStartedUtcTicks = oldLaunch.UtcTicks;
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.Harness(state, oldLaunch).Judgment);
    }

    [Fact]
    public void LinuxRecordsAnExitedChildBeforeReaping()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux procfs retains the unreaped child's state and kernel start.");
        ContainedProcess child = ContainedProcess.Start(Child("/usr/bin/true"));
        try
        {
            Assert.True(child.WaitForExit(TestTiming.HangTimeout));
            var stat = RunProcesses.ReadLinuxStat($"/proc/{child.Id}/stat");
            Assert.True(stat is { Exited: true });
            var state = new RunObservedState { Supervisor = Environment.ProcessId, ProcessId = child.Id };
            RunProcesses.ReadStarts(state);
            Assert.NotNull(state.ProcessStartedBootTicks);
            Assert.Equal(stat!.Value.StartTicks, state.ProcessStartedBootTicks);
        }
        finally
        {
            child.Close();
        }
    }

    [Fact]
    public void LinuxWrongBootIdDoesNotReleaseALiveHarnessGroup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The process starts a real Linux containment group and reads its kernel identity.");
        DateTimeOffset launched = DateTimeOffset.UtcNow;
        ContainedProcess child = ContainedProcess.Start(Child("/usr/bin/sleep", "30"));
        try
        {
            Assert.False(ContainedProcess.UnixGroupGone(child.Id));
            var state = new RunObservedState { Supervisor = Environment.ProcessId, ProcessId = child.Id };
            RunProcesses.ReadStarts(state);
            Assert.NotNull(state.LinuxBootId);
            state.LinuxBootId = state.LinuxBootId == Boot ? OtherBoot : Boot;

            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Harness(state, launched).Judgment);
            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Boundary(state, launched));
        }
        finally
        {
            child.Signal(force: true);
            child.Close();
        }
    }

    private static ProcessStartInfo Child(string file, string? argument = null)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = Environment.CurrentDirectory };
        start.Environment.Clear();
        start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
        if (argument is not null) start.ArgumentList.Add(argument);
        return start;
    }
}
