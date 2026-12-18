// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Runtime.InteropServices;
using Vericairn.Runtime.Events;

namespace Vericairn.Runtime.Workers;

internal readonly record struct LinuxProcessView(string? PidNamespace, long? BootOffsetNanoseconds);
internal readonly record struct LinuxProcessReading(Guid? BootId, LinuxProcessView View,
    (long? StartTicks, bool Exited)? Stat, bool MissingConfirmed = false,
    long? EarliestStartUtcTicks = null, long? EarliestBootUtcTicks = null);

internal static partial class RunProcesses
{
    private static void ReadLinuxStarts(RunObservedState state)
    {
        LinuxProcessView view = ReadLinuxView();
        state.LinuxView = view;
        state.LinuxBootId = SleepCountingClock.CurrentBootId;
        if (view.PidNamespace is null) return;

        state.SupervisorStartedBootTicks = ReadLinuxStart(state.Supervisor);
        state.ProcessStartedBootTicks = ReadLinuxStart(state.ProcessId.GetValueOrDefault());
    }

    private static long? ReadLinuxStart(int pid) => pid > 0 ? CapturedLinuxStart(ReadLinuxStat(StatPath(pid))) : null;

    internal static long? CapturedLinuxStart((long? StartTicks, bool Exited)? stat) => stat?.StartTicks;

    private static string StatPath(int pid) => FormattableString.Invariant($"/proc/{pid}/stat");

    private static ProcessObservation ObserveLinux(RunObservedState state, int pid, long? utc, long? ticks, DateTimeOffset launched)
    {
        LinuxProcessView view = ReadLinuxView();
        if (!ComparablePidView(state.LinuxView, view)) return new(ProcessJudgment.Unresolved);

        var stat = ReadLinuxStat(StatPath(pid));
        bool absent = stat is { StartTicks: null, Exited: true } && ContainedProcess.UnixProcessGone(pid);
        var reading = new LinuxProcessReading(SleepCountingClock.CurrentBootId, view, stat, absent);
        if (ticks is null && stat is { StartTicks: long start, Exited: false })
        {
            if (utc.HasValue)
            {
                (long? process, long? boot) = LinuxWallBounds(start, view.BootOffsetNanoseconds);
                reading = reading with { EarliestStartUtcTicks = process, EarliestBootUtcTicks = boot };
            }
            else if (state.LinuxView is null || state.LinuxView.Value.BootOffsetNanoseconds is long time && time == view.BootOffsetNanoseconds)
            {
                // Compatibility for snapshots with no start at all. The existing launch window uses approximate UTC.
                reading = reading with { EarliestStartUtcTicks = ReadUtcStart(pid) };
            }
        }

        return JudgeLinux(utc, ticks, state.LinuxBootId, state.LinuxView, launched, reading);
    }

    internal static ProcessObservation JudgeLinux(long? utc, long? ticks, Guid? boot, LinuxProcessView? view,
        DateTimeOffset launched, LinuxProcessReading actual)
    {
        if (!ComparablePidView(view, actual.View)) return new(ProcessJudgment.Unresolved);
        if (actual.Stat is not { } stat) return new(ProcessJudgment.Unresolved);
        if (stat.StartTicks is not long start)
            return new(actual.MissingConfirmed ? ProcessJudgment.Gone : ProcessJudgment.Unresolved);

        // Matching field 22 readings require the same boot-time offset and both boot IDs. A differing
        // tick in the same process view establishes a replacement even if the retained boot ID is wrong.
        // With matching ticks, a conflicting boot ID leaves live identity unresolved.
        if (ticks is long recorded && view?.BootOffsetNanoseconds is long time && time == actual.View.BootOffsetNanoseconds
            && boot is Guid recordedBoot && recordedBoot != Guid.Empty
            && actual.BootId is Guid currentBoot && currentBoot != Guid.Empty)
        {
            if (start != recorded)
                return new(ProcessJudgment.Gone, Reused: true, GroupGone: true);
            if (!stat.Exited)
                return new(recordedBoot == currentBoot ? ProcessJudgment.Alive : ProcessJudgment.Unresolved);
        }

        if (stat.Exited) return new(ProcessJudgment.Gone);
        if (ticks.HasValue) return new(ProcessJudgment.Unresolved);

        if (utc is long legacy)
        {
            // The worker samples launch after spawning the harness and records it at second precision.
            // Only a lower wall-time bound beyond that second and the retained UTC sample can rule it out.
            long latestLaunch = Math.Max(launched.UtcTicks + TimeSpan.TicksPerSecond, legacy);
            // UTC-only snapshots carry neither the launch clock history nor the original PID view.
            // Even with a later boot projection, require the independent group check for containment.
            if (actual.EarliestBootUtcTicks > latestLaunch) return new(ProcessJudgment.Gone);
            if (actual.EarliestStartUtcTicks > latestLaunch) return new(ProcessJudgment.Gone, Reused: true);
            return new(ProcessJudgment.Unresolved);
        }

        return actual.EarliestStartUtcTicks - launched.UtcTicks > StartTolerance.Ticks
            ? new(ProcessJudgment.Gone, Reused: true) : new(ProcessJudgment.Unresolved);
    }

    private static bool ComparablePidView(LinuxProcessView? recorded, LinuxProcessView actual) =>
        actual.PidNamespace is string pid && (recorded is null || recorded.Value.PidNamespace == pid);

    private static LinuxProcessView ReadLinuxView()
    {
        string? pid = null;
        try
        {
            // Procfs indexes PIDs in the namespace of its mount. An ancestor mount shows multiple
            // NStgid coordinates, even if the first and last happen to be numerically equal.
            string self = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            string? ids = File.ReadLines("/proc/self/status").FirstOrDefault(line => line.StartsWith("NStgid:", StringComparison.Ordinal));
            if (ids is null || !ids.AsSpan("NStgid:".Length).Trim().SequenceEqual(self)) return default;
            pid = new FileInfo("/proc/self/ns/pid").LinkTarget;
            if (pid is null) return default;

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

    private static (long? Start, long? Boot) LinuxWallBounds(long start, long? timeView)
    {
        if (timeView is not long offset) return (null, null);

        try
        {
            // The kernel floors btime to seconds after subtracting the reader's boot-time offset.
            // Adding the floored field 22 duration cancels that offset. For the host boot bound,
            // add the offset back. These are lower projections on a continuous wall clock.
            string? bootLine = File.ReadLines("/proc/stat").FirstOrDefault(line => line.StartsWith("btime ", StringComparison.Ordinal));
            const int ticksPerSecond = 2; // _SC_CLK_TCK on Linux
            long frequency = sysconf(ticksPerSecond);
            if (bootLine is null || !long.TryParse(bootLine.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out long btime)
                || frequency <= 0) return (null, null);

            Int128 boot = DateTime.UnixEpoch.Ticks + (Int128)btime * TimeSpan.TicksPerSecond;
            Int128 process = boot + (Int128)start * TimeSpan.TicksPerSecond / frequency;
            // Integer division rounds toward zero. For a negative nonintegral offset, round down instead.
            boot += offset / 100 - (offset % 100 < 0 ? 1 : 0);
            long now = DateTime.UtcNow.Ticks;
            return (ValidWallBound(process, now), ValidWallBound(boot, now));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    private static long? ValidWallBound(Int128 bound, long now) => bound > 0 && bound <= now ? (long)bound : null;

    internal static (long? StartTicks, bool Exited)? ReadLinuxStat(string path)
    {
        try
        {
            return ParseLinuxStat(File.ReadAllText(path)) is { } stat ? (stat.StartTicks, stat.Exited) : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static (long StartTicks, bool Exited)? ParseLinuxStat(ReadOnlySpan<char> stat)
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

        return (ticks, tail[fields[0]][0] is 'Z' or 'X' or 'x');
    }

    [DllImport("libc")]
    private static extern nint sysconf(int name);
}
