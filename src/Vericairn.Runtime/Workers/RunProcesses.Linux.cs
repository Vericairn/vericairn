// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using Vericairn.Runtime.Events;

namespace Vericairn.Runtime.Workers;

internal readonly record struct LinuxProcessView(string? PidNamespace, long? BootOffsetNanoseconds);
internal readonly record struct LinuxProcessStat(long? StartTicks, bool Exited, bool WholeGroupExited = false);
internal readonly record struct LinuxProcessReading(Guid? BootId, LinuxProcessView View,
    LinuxProcessStat? Stat, bool MissingConfirmed = false,
    ulong? PidInode = null, bool ExitConfirmed = false);

internal static partial class RunProcesses
{
    private static void ReadLinuxStarts(RunObservedState state, int? ownedChildId)
    {
        LinuxProcessView view = ReadLinuxView();
        state.LinuxView = view;
        state.LinuxBootId = SleepCountingClock.CurrentBootId;
        (state.SupervisorStartedBootTicks, state.SupervisorLinuxPidInode) = Capture(state.Supervisor, ownsChild: false);
        (state.ProcessStartedBootTicks, state.ProcessLinuxPidInode) =
            Capture(state.ProcessId.GetValueOrDefault(), ownsChild: state.ProcessId == ownedChildId);

        (long?, ulong?) Capture(int pid, bool ownsChild)
        {
            if (pid <= 0 || view.PidNamespace is null) return (null, null);
            if (ownsChild) return CaptureOwnedLinuxStart(pid, ReadStat, LinuxProcessDescriptor.ReadInode);

            var (stat, inode) = ReadLinuxProcess(pid);
            return (CapturedLinuxStart(stat), inode);
        }
    }

    internal static long? CapturedLinuxStart(LinuxProcessStat? stat) => stat?.StartTicks;

    private static LinuxProcessStat? ReadStat(int pid) =>
        ReadLinuxStat(FormattableString.Invariant($"/proc/{pid}/stat"));

    internal static ProcessObservation ObserveLinux(RunObservedState state, int pid, long? ticks, ulong? inode,
        Func<int, LinuxProcessStat?>? readStat = null)
    {
        LinuxProcessView view = ReadLinuxView();
        if (!ComparablePidView(state.LinuxView, view)) return new(ProcessJudgment.Unresolved);

        var (stat, currentInode) = ReadLinuxProcess(pid, readStat ?? ReadStat,
            inode.HasValue ? LinuxProcessDescriptor.ReadInode : null);
        bool absent = stat is { StartTicks: null, Exited: true } && ContainedProcess.UnixProcessGone(pid);
        // Field 3 describes the leader. A process descriptor confirms exit only after all threads end.
        bool exitConfirmed = stat is { StartTicks: not null, Exited: true } leader
            && LinuxProcessDescriptor.HasExited(pid, procfsGroupExited: leader.WholeGroupExited);
        if (stat?.StartTicks is null && !absent && inode is > 0)
        {
            // With no usable stat, only a ready descriptor bearing the retained identity can prove exit.
            var (exitInode, ready) = LinuxProcessDescriptor.ReadEvidence(pid, readInode: true, checkExit: true);
            if (exitInode.HasValue)
            {
                currentInode = exitInode;
                exitConfirmed = ready;
            }
        }
        return JudgeLinux(ticks, state.LinuxBootId, state.LinuxView,
            new(SleepCountingClock.CurrentBootId, view, stat, absent, currentInode, exitConfirmed), inode);
    }

    internal static (long? StartTicks, ulong? PidInode) CaptureOwnedLinuxStart(int pid,
        Func<int, LinuxProcessStat?> readStat, Func<int, ulong?> readInode)
    {
        // The launch owner pins the child's PID until reaping. Either reading can supply
        // independent evidence when the other is unavailable.
        ulong? before = readInode(pid);
        long? start = CapturedLinuxStart(readStat(pid));
        ulong? inode = before.HasValue && (!start.HasValue || before == readInode(pid)) ? before : null;
        return (start, inode);
    }

    private static (LinuxProcessStat? Stat, ulong? PidInode) ReadLinuxProcess(int pid) =>
        ReadLinuxProcess(pid, ReadStat, LinuxProcessDescriptor.ReadInode);

    internal static (LinuxProcessStat? Stat, ulong? PidInode) ReadLinuxProcess(int pid,
        Func<int, LinuxProcessStat?> readStat, Func<int, ulong?>? readInode)
    {
        ulong? before = readInode?.Invoke(pid);
        var stat = readStat(pid);
        if (before is null || stat is not { StartTicks: not null }) return (stat, before);

        // A PID can be reassigned between the pidfd and procfs reads. A repeat open must still
        // identify the same process before we attach the inode to the stat observation.
        // If it cannot, the descriptor still supplies identity without the stat.
        ulong? after = readInode?.Invoke(pid);
        return before == after ? (stat, before) : (null, after ?? before);
    }

    internal static ProcessObservation JudgeLinux(long? ticks, Guid? boot, LinuxProcessView? view,
        LinuxProcessReading actual, ulong? inode = null)
    {
        if (!ComparablePidView(view, actual.View)) return new(ProcessJudgment.Unresolved);
        bool haveBootIds = boot is Guid recordedBoot && recordedBoot != Guid.Empty
            && actual.BootId is Guid currentBoot && currentBoot != Guid.Empty;
        bool comparableInodes = haveBootIds && boot == actual.BootId && inode is > 0 && actual.PidInode is > 0;
        // A verified pidfs inode identifies the PID object independently of the reader's time view.
        if (comparableInodes && inode != actual.PidInode)
            return new(ProcessJudgment.Gone, Reused: true, GroupGone: true);

        if (actual.Stat?.StartTicks is not long start)
            return new((actual.Stat.HasValue && actual.MissingConfirmed) || (comparableInodes && actual.ExitConfirmed)
                ? ProcessJudgment.Gone : ProcessJudgment.Unresolved);

        var stat = actual.Stat.Value;
        ProcessJudgment exit = stat.Exited && actual.ExitConfirmed ? ProcessJudgment.Gone : ProcessJudgment.Unresolved;
        // Field 22 comparisons require a shared time view. A UTC-only snapshot has no historical
        // realtime offset to verify a projection, and equal kernel ticks alone cannot prove identity.
        bool differentTicks = haveBootIds && ticks.HasValue && view?.BootOffsetNanoseconds is long time
            && time == actual.View.BootOffsetNanoseconds && start != ticks;
        if (comparableInodes)
        {
            if (differentTicks) return new(ProcessJudgment.Unresolved);
            return new(stat.Exited ? exit : ProcessJudgment.Alive);
        }

        // A conflicting boot ID alone cannot override a present process with the same tick.
        if (differentTicks) return new(ProcessJudgment.Gone, Reused: true, GroupGone: true);

        return new(exit);
    }

    private static bool ComparablePidView(LinuxProcessView? recorded, LinuxProcessView actual) =>
        actual.PidNamespace is string pid && recorded?.PidNamespace == pid;

    internal static string? ReadLinuxPidNamespace(string procfs = "/proc")
    {
        try
        {
            // Procfs indexes PIDs in the namespace of its mount. An ancestor mount shows multiple
            // NStgid coordinates, even if the first and last happen to be numerically equal.
            string self = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            string? ids = File.ReadLines(Path.Combine(procfs, "self", "status")).FirstOrDefault(line => line.StartsWith("NStgid:", StringComparison.Ordinal));
            return ids is not null && ids.AsSpan("NStgid:".Length).Trim().SequenceEqual(self)
                ? new FileInfo(Path.Combine(procfs, "self", "ns", "pid")).LinkTarget : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static LinuxProcessView ReadLinuxView()
    {
        string? pid = ReadLinuxPidNamespace();
        if (pid is null) return default;
        try
        {
            // timens_offsets is for children. It describes this reader only while the active namespace and
            // the namespace selected for future children match. Offsets are frozen once a process joins.
            string? time = new FileInfo("/proc/self/ns/time").LinkTarget;
            string? children = new FileInfo("/proc/self/ns/time_for_children").LinkTarget;
            if (time is null && children is null)
            {
                // A kernel built without time namespaces has a single zero-offset time view.
                bool supportsTimeViews = Directory.EnumerateFileSystemEntries("/proc/self/ns")
                    .Any(path => Path.GetFileName(path) is "time" or "time_for_children");
                return new(pid, supportsTimeViews ? null : 0);
            }
            if (time is null || time != children) return new(pid, null);

            string? offset = File.ReadLines("/proc/self/timens_offsets").FirstOrDefault(line => line.StartsWith("boottime", StringComparison.Ordinal));
            return new(pid, offset is null ? null : ReadBootOffset(offset));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(pid, null);
        }
    }

    private static long? ReadBootOffset(string line)
    {
        string[] fields = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (fields is not ["boottime", var seconds, var nanos]
            || !long.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long sec)
            || !long.TryParse(nanos, NumberStyles.None, CultureInfo.InvariantCulture, out long ns) || ns >= 1_000_000_000)
            return null;
        Int128 offset = (Int128)sec * 1_000_000_000 + ns;
        return offset >= long.MinValue && offset <= long.MaxValue ? (long)offset : null;
    }

    internal static LinuxProcessStat? ReadLinuxStat(string path)
    {
        try
        {
            return ParseLinuxStat(File.ReadAllText(path));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(null, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static LinuxProcessStat? ParseLinuxStat(ReadOnlySpan<char> stat)
    {
        int open = stat.IndexOf('(');
        int close = stat.LastIndexOf(')');
        if (open < 2 || close <= open || close + 1 == stat.Length || stat[close + 1] != ' '
            || !int.TryParse(stat[..open].TrimEnd(), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
            return null;

        // After the last ')' of the command name, field 3 is the state and field 22 is starttime.
        ReadOnlySpan<char> tail = stat[(close + 1)..].Trim();
        const int start = 22 - 3;
        Span<Range> fields = stackalloc Range[start + 2];
        if (tail.Split(fields, ' ', StringSplitOptions.RemoveEmptyEntries) <= start
            || tail[fields[0]].Length != 1 || !char.IsAsciiLetter(tail[fields[0]][0])
            || !long.TryParse(tail[fields[start]], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
            return null;

        bool exited = tail[fields[0]][0] is 'Z' or 'X' or 'x';
        // The kernel samples field 3 before reading field 20 under the same task's signal-handler lock.
        // A sibling taking over as leader still counts alongside the old task until that lock protects
        // the old task's removal. Its stale stat then has no count, rather than a count of one.
        const int threadCount = 20 - 3;
        return new(ticks, exited, exited && tail[fields[threadCount]].SequenceEqual("1"));
    }
}
