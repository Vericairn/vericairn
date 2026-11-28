// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Vericairn.Records.Estate;

namespace Vericairn.Runtime.Workers;

/// <summary>
/// Observes whether the process boundary the worker recorded has gone. A process that could be the recorded one or cannot
/// be inspected leaves its boundary unconfirmed.
/// </summary>
internal static class RunProcesses
{
    // The launch is retained truncated to seconds, and Linux derives process start times from a boot time with
    // whole-second resolution. A process that started later than this after the launch cannot be the recorded one.
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(5);

    internal static long? StartedUtcTicks(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception
            or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The worker's state belongs to this machine. An operation's author can report an exit but cannot supply this
    // machine's process identity. A recorded boundary exit also lets us distinguish a later, unrelated Unix group
    // which reused the leader's identifier. Without that observation the original group must be absent now.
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
            if (!Gone(pid, state.ProcessStartedUtcTicks, launched, out bool reused)) return false;
            if (!OperatingSystem.IsWindows())
            {
                // The old group can outlive its leader. For a known reused PID, the worker's prior boundary exit
                // distinguishes a group with the same number from the one this run occupied.
                return ContainedProcess.UnixGroupGone(pid) || reused && boundaryExited;
            }

            // A Windows job closes with its supervising worker's last handle, terminating the remaining members.
            // If the worker is still present, its root's exit alone does not establish that the job is empty.
            return boundaryExited || Gone(state.Supervisor, state.SupervisorStartedUtcTicks, launched, out _);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static bool Timestamp(string? value, out DateTimeOffset time) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);

    /// <summary>
    /// True when no process with this id can be the recorded one: none exists, it has exited, or it started after the launch,
    /// so the id was reused. The supervising worker started before the launch and the harness at it.
    /// </summary>
    internal static bool Gone(int processId, DateTimeOffset launchedAt) => Gone(processId, null, launchedAt, out _);

    private static bool Gone(int processId, long? startedUtcTicks, DateTimeOffset launchedAt, out bool reused)
    {
        reused = false;
        if (processId <= 0 || startedUtcTicks is <= 0) return false;
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited) return true;
            long actual = process.StartTime.ToUniversalTime().Ticks;
            reused = startedUtcTicks is long recorded ? actual != recorded
                : actual - launchedAt.UtcTicks > StartTolerance.Ticks;
            return reused;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the harness's whole containment boundary is gone: on Linux and macOS no member of its process group remains,
    /// including a reparented descendant; on Windows its Job Object closed with the worker's last handle, terminating every
    /// member, so the harness's own absence is the boundary's.
    /// </summary>
    internal static bool BoundaryGone(int processId, DateTimeOffset launchedAt) =>
        Gone(processId, launchedAt) && (OperatingSystem.IsWindows() || ContainedProcess.UnixGroupGone(processId));
}
