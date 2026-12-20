// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class LinuxRunProcessesTests
{
    private static readonly Guid Boot = new("0b1925ce-9ead-431b-ba80-f6e6a2b8d74e");
    private static readonly Guid OtherBoot = new("4f70e1bb-2648-4ad4-ab6a-4fc822851315");
    private static readonly LinuxProcessView View = new("pid:[100]", 0);
    private static readonly DateTimeOffset Launched = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(100)]
    [InlineData(6100)]
    public void ARealtimeStepCannotEstablishLegacySupervisorReuse(long startTick)
    {
        // A forward realtime step while the original is live and a backward step after reuse
        // both leave valid boot-relative starts. The legacy supervisor retained neither.
        var actual = new LinuxProcessReading(Boot, View, new(startTick, false));

        ProcessObservation supervisor = RunProcesses.JudgeLinux(null, Boot, View, actual);

        Assert.Equal(ProcessJudgment.Unresolved, supervisor.Judgment);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyPidNumbersCannotProveExitOrAbsenceInTheReadersView(bool missing)
    {
        var actual = new LinuxProcessReading(Boot, View, new(missing ? null : 100, true), MissingConfirmed: missing);

        ProcessObservation original = RunProcesses.JudgeLinux(null, null, null, actual);

        Assert.Equal(ProcessJudgment.Unresolved, original.Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(original, groupGone: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinuxSingleViewAndNamespaceViewsAreNeverComparable(bool readingSingleView)
    {
        var single = new LinuxProcessView(null, 0, SinglePidView: true);
        LinuxProcessView recorded = readingSingleView ? View : single;
        LinuxProcessView reader = readingSingleView ? single : View;
        var absent = new LinuxProcessReading(Boot, reader, new(null, true), MissingConfirmed: true);

        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, recorded, absent).Judgment);
    }

    [Fact]
    public void LinuxSingleViewRequiresReadableStatEvenWithDescriptorEvidence()
    {
        var view = new LinuxProcessView(null, 0, SinglePidView: true);
        var actual = new LinuxProcessReading(Boot, view, Stat: null, PidInode: 81, ExitConfirmed: true);

        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, view, actual, inode: 80).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, view, actual, inode: 81).Judgment);
    }

    [Fact]
    public void LinuxSingleViewProvesReuseWithComparableKernelStarts()
    {
        var view = new LinuxProcessView(null, 0, SinglePidView: true);
        var replacement = new LinuxProcessReading(Boot, view, new(101, false));

        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true),
            RunProcesses.JudgeLinux(100, Boot, view, replacement));
    }

    [Fact]
    public void AValidRetainedExitAndProvenReuseResolveTheOldBoundary()
    {
        var replacement = new ProcessObservation(ProcessJudgment.Gone, Reused: true);
        var exitedLeader = new ProcessObservation(ProcessJudgment.Gone);

        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(replacement, groupGone: false, boundaryExited: true));
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(replacement, groupGone: false));
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(exitedLeader, groupGone: false, boundaryExited: true));
    }

    [Fact]
    public void EqualKernelTicksWithoutADiscriminatorCannotProveLiveIdentity()
    {
        var actual = new LinuxProcessReading(Boot, View, new(100, false));

        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, View, actual).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, OtherBoot, View, actual).Judgment);
    }

    [Fact]
    public void PidInodesResolveASameTickCollisionInTheSameBootAndPidView()
    {
        var actual = new LinuxProcessReading(Boot, View, new(100, false), PidInode: 81);
        Assert.Equal(new ProcessObservation(ProcessJudgment.Alive),
            RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 81));
        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true),
            RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 80));
        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved),
            RunProcesses.JudgeLinux(101, Boot, View, actual, inode: 81));
        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved),
            RunProcesses.JudgeLinux(100, OtherBoot, View, actual, inode: 80));
        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved),
            RunProcesses.JudgeLinux(100, Boot, new("pid:[101]", 0), actual, inode: 80));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(null)]
    public void VerifiedInodeReuseProvesTheOriginalGroupGoneAcrossTimeViews(long? readerOffset)
    {
        var actual = new LinuxProcessReading(Boot, new(View.PidNamespace, readerOffset), new(100, false), PidInode: 81);

        ProcessObservation replacement = RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 80);

        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true), replacement);
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(replacement, groupGone: false));
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(replacement, groupGone: false, boundaryExited: true));
        Assert.Equal(ProcessJudgment.Alive, RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 81).Judgment);
    }

    [Fact]
    public void VerifiedDescriptorProvesReuseWhenStatIsUnreadable()
    {
        var actual = new LinuxProcessReading(Boot, View, Stat: null, PidInode: 81);

        ProcessObservation replacement = RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 80);

        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true), replacement);
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(replacement, groupGone: false));
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 81).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, View, actual).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, OtherBoot, View, actual, inode: 80).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, new("pid:[101]", 0), actual, inode: 80).Judgment);
    }

    [Fact]
    public void ADescriptorIsIndependentOfAnUnreadableStatButPairingRequiresARepeat()
    {
        const int pid = 42;
        var inodes = new Queue<ulong?>([81, 81, 82, 83, null, 84, 84]);
        ulong? ReadInode(int _) => inodes.Dequeue();

        Assert.Equal((null, 81UL), RunProcesses.ReadLinuxProcess(pid, _ => null, ReadInode));
        Assert.Equal((null, 82UL), RunProcesses.ReadLinuxProcess(pid, _ => new(100, false), ReadInode));
        Assert.Equal((null, 83UL), RunProcesses.ReadLinuxProcess(pid, _ => new(100, false), ReadInode));
        Assert.Equal((new LinuxProcessStat(100, false), 84UL), RunProcesses.ReadLinuxProcess(pid, _ => new(100, false), ReadInode));
        Assert.Empty(inodes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(81UL)]
    public void AnExitedLeaderWithoutWholeProcessEvidenceIsUnresolved(ulong? retainedInode)
    {
        var actual = new LinuxProcessReading(Boot, View, new(100, true), PidInode: 81);

        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved),
            RunProcesses.JudgeLinux(100, Boot, View, actual, retainedInode));
        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone),
            RunProcesses.JudgeLinux(100, Boot, View, actual with { ExitConfirmed = true }, retainedInode));
    }

    [Fact]
    public void OwnedChildStartSurvivesAnUnavailableCorroboratingDescriptor()
    {
        const int childPid = 42;
        var inodes = new Queue<ulong?>([80, null]);

        var captured = RunProcesses.CaptureOwnedLinuxStart(childPid,
            pid =>
            {
                Assert.Equal(childPid, pid);
                Assert.Single(inodes);
                return new(100, true);
            },
            pid =>
            {
                Assert.Equal(childPid, pid);
                return inodes.Dequeue();
            });

        Assert.Empty(inodes);
        Assert.Equal((100L, (ulong?)null), captured);
    }

    [Fact]
    public void StatlessOwnedChildCaptureStillProvesLaterReplacement()
    {
        var (start, inode) = RunProcesses.CaptureOwnedLinuxStart(42, _ => null, _ => 80);
        var replacement = new LinuxProcessReading(Boot, View, new(101, false), PidInode: 81);

        Assert.Null(start);
        Assert.Equal(80UL, inode);
        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true),
            RunProcesses.JudgeLinux(start, Boot, View, replacement, inode));
    }

    [Theory]
    [InlineData(null, 0L, true)]
    [InlineData(99L, 1L, true)]
    [InlineData(99L, null, true)]
    [InlineData(99L, 0L, false)]
    public void RestoredLiveStatWithMatchingInodeUsesOnlyComparableTicks(long? retainedTick,
        long? readerOffset, bool alive)
    {
        const int pid = 42;
        var (start, inode) = RunProcesses.CaptureOwnedLinuxStart(pid,
            _ => retainedTick.HasValue ? new(retainedTick, false) : null, _ => 80);
        Assert.Equal(retainedTick, start);
        Assert.Equal(80UL, inode);

        var (stat, currentInode) = RunProcesses.ReadLinuxProcess(pid, _ => new(100, false), _ => 80);
        var actual = new LinuxProcessReading(Boot, new(View.PidNamespace, readerOffset), stat, PidInode: currentInode);
        ProcessJudgment expected = alive ? ProcessJudgment.Alive : ProcessJudgment.Unresolved;
        Assert.Equal(new ProcessObservation(expected), RunProcesses.JudgeLinux(start, Boot, View, actual, inode));

        var reads = new Queue<ulong?>([80, null]);
        var (unpairedStat, unpairedInode) = RunProcesses.ReadLinuxProcess(pid, _ => new(100, false), _ => reads.Dequeue());
        var unpaired = actual with { Stat = unpairedStat, PidInode = unpairedInode };
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(start, Boot, View, unpaired, inode).Judgment);
        var sameTick = actual with { Stat = new(retainedTick ?? 100, false) };
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(start, OtherBoot, View, sameTick, inode).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(start, Boot,
            new("pid:[101]", 0), actual, inode).Judgment);
    }

    [Fact]
    public void AReadyMatchingDescriptorProvesExitWithoutStat()
    {
        var actual = new LinuxProcessReading(Boot, new(View.PidNamespace, null), Stat: null,
            PidInode: 80, ExitConfirmed: true);

        ProcessObservation exited = RunProcesses.JudgeLinux(100, Boot, View, actual, inode: 80);

        Assert.Equal(new ProcessObservation(ProcessJudgment.Gone), exited);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.LinuxBoundary(exited, groupGone: false));
        Assert.Equal(ProcessJudgment.Gone, RunProcesses.LinuxBoundary(exited, groupGone: true));
        Assert.Equal(ProcessJudgment.Unresolved,
            RunProcesses.JudgeLinux(100, Boot, View, actual with { ExitConfirmed = false }, inode: 80).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved,
            RunProcesses.JudgeLinux(100, Boot, View, actual with { PidInode = null }, inode: 80).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, Boot, View, actual).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.JudgeLinux(100, OtherBoot, View, actual, inode: 80).Judgment);
        Assert.Equal(ProcessJudgment.Unresolved,
            RunProcesses.JudgeLinux(100, Boot, new("pid:[101]", 0), actual, inode: 80).Judgment);
    }

    [Fact]
    public void AComparableReplacementProvesTheOriginalGroupIsGoneWithoutAnExit()
    {
        ProcessObservation replacement = RunProcesses.JudgeLinux(100, Boot, View, new(Boot, View, new(200, false)));
        ProcessObservation exited = RunProcesses.JudgeLinux(100, Boot, View, new(Boot, View, new(100, true), ExitConfirmed: true));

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
        var actual = new LinuxProcessReading(Boot, new(pidNamespace, offset), new(200, false));

        Assert.Equal(new ProcessObservation(ProcessJudgment.Unresolved),
            RunProcesses.JudgeLinux(100, Boot, View, actual));
    }

    [Fact]
    public void AConflictingBootIdCannotOverrideTheLiveProcessOrGroup()
    {
        ProcessObservation live = RunProcesses.JudgeLinux(100, OtherBoot, View, new(Boot, View, new(100, false)));
        ProcessObservation exited = RunProcesses.JudgeLinux(100, OtherBoot, View, new(Boot, View, new(100, true), ExitConfirmed: true));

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
        Assert.Equal(ticks, RunProcesses.CapturedLinuxStart(parsed));
        Assert.Null(RunProcesses.CapturedLinuxStart(new(null, true)));
    }

    [Fact]
    public void LinuxLegacyStartCannotProveReuseAfterTheLaunchWindow()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This case reads the actual Linux procfs against a legacy UTC-only snapshot.");
        using Process process = Process.GetCurrentProcess();
        DateTimeOffset actualStart = process.StartTime.ToUniversalTime();
        var state = new RunObservedState { ProcessId = process.Id, ProcessStartedUtcTicks = actualStart.UtcTicks };
        RunProcesses.ReadStarts(state);
        Assert.NotNull(state.LinuxView?.PidNamespace);
        state.ProcessStartedBootTicks = null;
        state.ProcessLinuxPidInode = null;

        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Harness(state, actualStart).Judgment);
        DateTimeOffset oldLaunch = actualStart.AddMinutes(-1);
        state.ProcessStartedUtcTicks = oldLaunch.UtcTicks;
        Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Harness(state, oldLaunch).Judgment);
    }

    [Fact]
    public void LinuxPidInodesStayStableAcrossOpensAndDistinguishProcesses()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Pidfds and pidfs are Linux kernel interfaces.");
        using Process child = Process.Start(Child("/usr/bin/sleep", "30"))!;
        try
        {
            ulong? supervisorInode = LinuxProcessDescriptor.ReadInode(Environment.ProcessId);
            ulong? childInode = LinuxProcessDescriptor.ReadInode(child.Id);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                Assert.SkipUnless(supervisorInode.HasValue && childInode.HasValue, "This kernel or libc does not expose pidfs inodes.");

            Assert.NotNull(supervisorInode);
            Assert.NotNull(childInode);
            Assert.NotEqual(supervisorInode, childInode);
            Assert.Equal(supervisorInode, LinuxProcessDescriptor.ReadInode(Environment.ProcessId));
            Assert.Equal(childInode, LinuxProcessDescriptor.ReadInode(child.Id));

            var state = new RunObservedState { Supervisor = Environment.ProcessId, ProcessId = child.Id };
            RunProcesses.ReadStarts(state);
            Assert.Equal(childInode, state.ProcessLinuxPidInode);
            Assert.Equal(ProcessJudgment.Alive, RunProcesses.Harness(state, Launched).Judgment);
            state.ProcessLinuxPidInode = supervisorInode;
            Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true),
                RunProcesses.Harness(state, Launched));
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            Assert.True(child.WaitForExit(TestTiming.HangTimeoutMilliseconds));
        }
    }

    [Fact]
    public async Task LinuxZombieSupervisorLeaderCanHaveALiveSibling()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux leader stat and process-descriptor readiness.");
        string scratch = Directory.CreateTempSubdirectory("vc-zombie-").FullName;
        try
        {
            string program = await CompileZombieLeader(scratch);
            string release = Path.Combine(scratch, "release");
            ContainedProcess supervisor = ContainedProcess.Start(Child(program, release));
            try
            {
                CancellationToken cancellation = TestContext.Current.CancellationToken;
                Assert.Equal("ready", await supervisor.StandardOutput.ReadLineAsync(cancellation).AsTask()
                    .WaitAsync(TestTiming.HangTimeout, cancellation));
                string stat = FormattableString.Invariant($"/proc/{supervisor.Id}/stat");
                Assert.True(SpinWait.SpinUntil(() => RunProcesses.ReadLinuxStat(stat) is { StartTicks: not null, Exited: true },
                    TestTiming.HangTimeout));
                Assert.False(supervisor.WaitForExit(TimeSpan.Zero));
                var state = new RunObservedState { Supervisor = supervisor.Id };
                RunProcesses.ReadStarts(state);
                Assert.NotNull(state.SupervisorStartedBootTicks);
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                    Assert.NotNull(state.SupervisorLinuxPidInode);

                Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Supervisor(state, Launched).Judgment);
                // Check the path without a retained inode as well.
                state.SupervisorLinuxPidInode = null;
                Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.Supervisor(state, Launched).Judgment);

                File.WriteAllText(release, "");
                Assert.True(supervisor.WaitForExit(TestTiming.HangTimeout));
                Assert.Equal(0, supervisor.ExitCode);
                Assert.SkipUnless(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                    || LinuxProcessDescriptor.HasExited(supervisor.Id), "This Linux host cannot confirm exit with a process descriptor.");
                Assert.Equal(ProcessJudgment.Gone, RunProcesses.Supervisor(state, Launched).Judgment);
            }
            finally
            {
                try
                {
                    if (!supervisor.WaitForExit(TimeSpan.Zero)) supervisor.Signal(force: true);
                }
                finally { supervisor.Close(); }
            }
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Fact]
    public async Task LinuxActiveBoundaryWaitsForASiblingOfAZombieDescendant()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux process groups, leader stat and process-descriptor readiness.");
        string scratch = Directory.CreateTempSubdirectory("vc-zombie-group-").FullName;
        try
        {
            string program = await CompileZombieLeader(scratch);
            string release = Path.Combine(scratch, "release");
            ProcessStartInfo start = Child("/bin/sh", "-c");
            foreach (string arg in new[] { "\"$1\" \"$2\" >/dev/null & echo $!", "group-root", program, release })
                start.ArgumentList.Add(arg);

            ContainedProcess root = ContainedProcess.Start(start);
            try
            {
                CancellationToken cancellation = TestContext.Current.CancellationToken;
                string? report = await root.StandardOutput.ReadLineAsync(cancellation).AsTask()
                    .WaitAsync(TestTiming.HangTimeout, cancellation);
                int descendant = int.Parse(Assert.IsType<string>(report), System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(root.WaitForExit(TestTiming.HangTimeout));
                Assert.Equal(0, root.ExitCode);
                Assert.SkipUnless(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                    || LinuxProcessDescriptor.HasExited(root.Id), "This Linux host cannot confirm exit with a process descriptor.");
                Assert.True(LinuxProcessDescriptor.HasExited(root.Id));
                string stat = FormattableString.Invariant($"/proc/{descendant}/stat");
                Assert.True(SpinWait.SpinUntil(() => RunProcesses.ReadLinuxStat(stat) is { StartTicks: not null, Exited: true },
                    TestTiming.HangTimeout));
                Assert.Equal(root.Id, getpgid(descendant));
                Assert.False(LinuxProcessDescriptor.HasExited(descendant));
                Assert.False(root.BoundaryExited());

                File.WriteAllText(release, "");
                Assert.True(SpinWait.SpinUntil(root.BoundaryExited, TestTiming.HangTimeout));
            }
            finally
            {
                try { root.Signal(force: true); }
                finally { root.Close(); }
            }
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    private static async Task<string> CompileZombieLeader(string scratch)
    {
        const string compiler = "/usr/bin/cc";
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || File.Exists(compiler),
            "Requires the native C compiler installed on hosted Linux.");
        string source = Path.Combine(scratch, "supervisor.c");
        string program = Path.Combine(scratch, "supervisor");
        await File.WriteAllTextAsync(source, """
            #include <pthread.h>
            #include <stdio.h>
            #include <unistd.h>

            static void *supervise(void *release) {
                puts("ready");
                fflush(stdout);
                while (access(release, F_OK) != 0)
                    usleep(10000);
                return NULL;
            }

            int main(int argc, char **argv) {
                pthread_t worker;
                alarm(60);
                if (argc != 2 || pthread_create(&worker, NULL, supervise, argv[1]) != 0)
                    return 1;
                pthread_exit(NULL);
            }
            """, TestContext.Current.CancellationToken);
        ProcessStartInfo compile = Child(compiler, "-pthread");
        compile.Environment["PATH"] = "/usr/bin:/bin";
        compile.Environment["TMPDIR"] = scratch;
        foreach (string argument in new[] { source, "-o", program }) compile.ArgumentList.Add(argument);
        using (Process build = Process.Start(compile)!)
        {
            if (!build.WaitForExit(TestTiming.HangTimeoutMilliseconds))
            {
                build.Kill(entireProcessTree: true);
                build.WaitForExit();
                Assert.Fail("Compiling the supervisor fixture timed out.");
            }
            Assert.Equal(0, build.ExitCode);
        }
        return program;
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
            RunProcesses.ReadStarts(state, child);
            Assert.NotNull(state.ProcessStartedBootTicks);
            Assert.Equal(stat!.Value.StartTicks, state.ProcessStartedBootTicks);

            ulong? actualInode = LinuxProcessDescriptor.ReadInode(child.Id);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.NotNull(actualInode);
            if (actualInode.HasValue)
            {
                var inodes = new Queue<ulong?>([actualInode, null]);
                var captured = RunProcesses.CaptureOwnedLinuxStart(child.Id,
                    pid => RunProcesses.ReadLinuxStat(FormattableString.Invariant($"/proc/{pid}/stat")),
                    _ => inodes.Dequeue());
                Assert.Empty(inodes);
                Assert.Equal((stat.Value.StartTicks, (ulong?)null), captured);
            }
        }
        finally
        {
            child.Close();
        }
    }

    [Fact]
    public void LinuxStatlessOwnedCaptureKeepsIdentityForReplacement()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux owned children and verified pidfs identities.");
        var state = new RunObservedState { Supervisor = Environment.ProcessId };
        ContainedProcess original = ContainedProcess.Start(Child("/usr/bin/true"));
        try
        {
            Assert.True(original.WaitForExit(TestTiming.HangTimeout));
            state.ProcessId = original.Id;
            RunProcesses.ReadStarts(state, original);
            ulong? inode = state.ProcessLinuxPidInode;
            Assert.SkipUnless(inode.HasValue || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
                "The kernel does not provide verified pidfs identity.");
            Assert.NotNull(inode);

            (state.ProcessStartedBootTicks, state.ProcessLinuxPidInode) =
                RunProcesses.CaptureOwnedLinuxStart(original.Id, _ => null, LinuxProcessDescriptor.ReadInode);
            Assert.Null(state.ProcessStartedBootTicks);
            Assert.Equal(inode, state.ProcessLinuxPidInode);
        }
        finally
        {
            original.Close();
        }

        ContainedProcess replacement = ContainedProcess.Start(Child("/usr/bin/sleep", "30"));
        try
        {
            Assert.False(ContainedProcess.UnixGroupGone(replacement.Id));
            // Model reuse of the retained number with an actual live replacement group and pidfs inode.
            state.ProcessId = replacement.Id;
            Assert.Equal(new ProcessObservation(ProcessJudgment.Gone, Reused: true, GroupGone: true),
                RunProcesses.Harness(state, Launched));
            Assert.Equal(ProcessJudgment.Gone, RunProcesses.Boundary(state, Launched));
        }
        finally
        {
            replacement.Signal(force: true);
            replacement.Close();
        }
    }

    [Fact]
    public void LinuxRestoredStatRecognizesAnOwnedLiveHarness()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux procfs and verified pidfs identities.");
        ContainedProcess child = ContainedProcess.Start(Child("/usr/bin/sleep", "30"));
        try
        {
            var state = new RunObservedState { Supervisor = Environment.ProcessId, ProcessId = child.Id };
            RunProcesses.ReadStarts(state, child);
            ulong? inode = state.ProcessLinuxPidInode;
            Assert.SkipUnless(inode.HasValue || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
                "The kernel does not provide verified pidfs identity.");
            Assert.NotNull(inode);
            Assert.NotNull(state.ProcessStartedBootTicks);
            (state.ProcessStartedBootTicks, state.ProcessLinuxPidInode) =
                RunProcesses.CaptureOwnedLinuxStart(child.Id, _ => null, LinuxProcessDescriptor.ReadInode);
            Assert.Null(state.ProcessStartedBootTicks);
            Assert.Equal(inode, state.ProcessLinuxPidInode);

            Assert.Equal(new ProcessObservation(ProcessJudgment.Alive), RunProcesses.Harness(state, Launched));
            Assert.Equal(ProcessJudgment.Alive, RunProcesses.Boundary(state, Launched));
        }
        finally
        {
            child.Signal(force: true);
            child.Close();
        }
    }

    [Fact]
    public void LinuxObservesAReadyMatchingDescriptorWithoutStatBeforeReaping()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux pidfs identity and thread-group readiness.");
        ContainedProcess supervisor = ContainedProcess.Start(Child("/usr/bin/true"));
        try
        {
            Assert.True(supervisor.WaitForExit(TestTiming.HangTimeout));
            var state = new RunObservedState { Supervisor = supervisor.Id };
            RunProcesses.ReadStarts(state);
            ulong? inode = state.SupervisorLinuxPidInode;
            Assert.SkipUnless(inode.HasValue || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
                "The kernel does not provide verified pidfs identity.");
            Assert.NotNull(inode);
            Assert.NotNull(state.SupervisorStartedBootTicks);
            Assert.True(LinuxProcessDescriptor.HasExited(supervisor.Id));

            ProcessObservation exited = RunProcesses.ObserveLinux(state, supervisor.Id,
                state.SupervisorStartedBootTicks, inode, readStat: _ => null);

            Assert.Equal(new ProcessObservation(ProcessJudgment.Gone), exited);
            Assert.Equal(ProcessJudgment.Unresolved, RunProcesses.ObserveLinux(state, supervisor.Id,
                state.SupervisorStartedBootTicks, inode: null, readStat: _ => null).Judgment);
        }
        finally
        {
            supervisor.Close();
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

    [DllImport("libc")]
    private static extern int getpgid(int pid);

    private static ProcessStartInfo Child(string file, string? argument = null)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = Environment.CurrentDirectory };
        start.Environment.Clear();
        start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
        if (argument is not null) start.ArgumentList.Add(argument);
        return start;
    }
}
