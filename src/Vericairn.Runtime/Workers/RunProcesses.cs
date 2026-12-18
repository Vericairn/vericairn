// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Events;

namespace Vericairn.Runtime.Workers;

/// <summary>
/// Observes whether the process boundary the worker recorded has gone. A process that could be the recorded one or cannot
/// be inspected leaves its boundary unconfirmed.
/// </summary>
internal static class RunProcesses
{
    // Without a recorded identity, compare approximate UTC times. The launch is retained at whole-second precision
    // and on Linux Process.StartTime uses an estimate of the wall-clock time at boot.
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(5);

    internal static void ReadStarts(RunObservedState state)
    {
        if (OperatingSystem.IsLinux())
        {
            state.LinuxBootId = SleepCountingClock.CurrentBootId;
            state.SupervisorStartedBootTicks = ReadLinuxStart(state.Supervisor);
            state.ProcessStartedBootTicks = ReadLinuxStart(state.ProcessId.GetValueOrDefault());
        }
        else
        {
            state.SupervisorStartedUtcTicks = ReadUtcStart(state.Supervisor);
            state.ProcessStartedUtcTicks = ReadUtcStart(state.ProcessId.GetValueOrDefault());
        }
    }

    private static long? ReadLinuxStart(int processId) =>
        processId > 0 && ReadLinuxStat(StatPath(processId)) is { Exited: false } stat ? stat.StartTicks : null;

    private static string StatPath(int processId) => FormattableString.Invariant($"/proc/{processId}/stat");

    private static long? ReadUtcStart(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return UtcStart(process);
        }
        catch (Exception error) when (error is ArgumentException || Uninspectable(error))
        {
            return null;
        }
    }

    private static long UtcStart(Process process) => process.StartTime.ToUniversalTime().Ticks;

    internal static (long StartTicks, bool Exited)? ReadLinuxStat(string path)
    {
        try
        {
            return ParseLinuxStat(File.ReadAllText(path));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return (0, true);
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

        // The command name can contain spaces and parentheses. After its last ')', field 3 is the state and field 22 is starttime.
        ReadOnlySpan<char> tail = stat[(close + 1)..].Trim();
        const int start = 22 - 3;
        Span<Range> fields = stackalloc Range[start + 2];
        if (tail.Split(fields, ' ', StringSplitOptions.RemoveEmptyEntries) <= start
            || tail[fields[0]].Length != 1 || !char.IsAsciiLetter(tail[fields[0]][0])
            || !long.TryParse(tail[fields[start]], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
            return null;

        return (ticks, tail[fields[0]][0] is 'Z' or 'X' or 'x');
    }

    // An operation can report an exit. The process identity comes from this machine's state file, which a
    // same-user unconfined agent can alter. A recorded boundary exit lets us distinguish a later, unrelated Unix
    // group which reused the leader's identifier. Without that observation the original group must be absent now.
    internal static bool ObservedGone(RunDirectory directory, AgentRuns.Run run)
    {
        try
        {
            if (directory.Read() is not { ProcessId: > 0 } state || state.Run != run.Id
                || !Timestamp(state.LaunchedAt, out DateTimeOffset launched)
                || run.Revisions.Any(record => EstateModel.BodyString(record, "dispatchedAt") is string at && at != state.LaunchedAt))
                return false;

            int pid = state.ProcessId.Value;
            bool boundaryExited = Timestamp(state.ExitedAt, out DateTimeOffset exited) && exited >= launched;
            if (!HarnessGone(state, launched, out bool reused)) return false;
            if (!OperatingSystem.IsWindows())
            {
                // The old group can outlive its leader. A prior boot or recorded boundary exit distinguishes the old
                // group from a later one with the same number.
                return LinuxBootChanged(state.LinuxBootId) || ContainedProcess.UnixGroupGone(pid) || reused && boundaryExited;
            }

            // A Windows job closes with its supervising worker's last handle, terminating the remaining members.
            // If the worker is still present, its root's exit alone does not establish that the job is empty.
            return boundaryExited || SupervisorGone(state, launched);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static bool Timestamp(string? value, out DateTimeOffset time) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);

    internal static bool SupervisorGone(RunObservedState state, DateTimeOffset launchedAt) =>
        Gone(state.Supervisor, state.SupervisorStartedUtcTicks, state.SupervisorStartedBootTicks, state.LinuxBootId, launchedAt, out _);

    internal static bool HarnessGone(RunObservedState state, DateTimeOffset launchedAt, out bool reused) =>
        Gone(state.ProcessId.GetValueOrDefault(), state.ProcessStartedUtcTicks, state.ProcessStartedBootTicks, state.LinuxBootId, launchedAt, out reused);

    internal static bool Gone(int processId, DateTimeOffset launchedAt) => Gone(processId, null, null, null, launchedAt, out _);

    private static bool Gone(int processId, long? startedUtcTicks, long? startedBootTicks, Guid? bootId,
        DateTimeOffset launchedAt, out bool reused)
    {
        reused = false;
        if (processId <= 0 || startedUtcTicks is <= 0 || startedBootTicks is < 0) return false;
        if (OperatingSystem.IsLinux())
        {
            if (LinuxBootChanged(bootId)) return true;
            if (ReadLinuxStat(StatPath(processId)) is not { } actual) return false;
            // A missing PID can establish absence only while the reader still has a process table.
            if (actual.Exited) return actual.StartTicks != 0 || File.Exists("/proc/self/stat");
            if (startedBootTicks is long recorded)
            {
                reused = bootId is Guid known && known != Guid.Empty && SleepCountingClock.CurrentBootId == known
                    && actual.StartTicks != recorded;
                return reused;
            }

            // Old Linux UTC starts used an independent boot-time estimate in each reader. A mismatch for a
            // present PID cannot establish reuse. Keep that identity unconfirmed until the process ends.
            if (startedUtcTicks.HasValue) return false;
        }

        return GoneFromUtc(processId, startedUtcTicks, launchedAt, out reused);
    }

    private static bool LinuxBootChanged(Guid? bootId) =>
        OperatingSystem.IsLinux() && bootId is Guid recorded && recorded != Guid.Empty
        && SleepCountingClock.CurrentBootId is Guid current && current != recorded;

    private static bool GoneFromUtc(int processId, long? startedUtcTicks, DateTimeOffset launchedAt, out bool reused)
    {
        reused = false;
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited) return true;
            long actual = UtcStart(process);
            reused = startedUtcTicks is long recorded ? actual != recorded
                : actual - launchedAt.UtcTicks > StartTolerance.Ticks;
            return reused;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception error) when (Uninspectable(error))
        {
            return false;
        }
    }

    private static bool Uninspectable(Exception error) =>
        error is InvalidOperationException or Win32Exception or NotSupportedException or UnauthorizedAccessException;

    /// <summary>
    /// True when the harness's whole containment boundary is gone: on Linux and macOS no member of its process group remains,
    /// including a reparented descendant; on Windows its Job Object closed with the worker's last handle, terminating every
    /// member, so the harness's own absence is the boundary's.
    /// </summary>
    internal static bool BoundaryGone(RunObservedState state, DateTimeOffset launchedAt) =>
        state.ProcessId is int harness && HarnessGone(state, launchedAt, out _) &&
        (OperatingSystem.IsWindows() || LinuxBootChanged(state.LinuxBootId) || ContainedProcess.UnixGroupGone(harness));

    internal static bool BoundaryGone(int processId, DateTimeOffset launchedAt) =>
        Gone(processId, launchedAt) && (OperatingSystem.IsWindows() || ContainedProcess.UnixGroupGone(processId));
}
