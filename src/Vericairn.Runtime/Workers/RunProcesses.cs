// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Vericairn.Records.Estate;

namespace Vericairn.Runtime.Workers;

internal enum ProcessJudgment { Unresolved, Alive, Gone }

internal readonly record struct ProcessObservation(ProcessJudgment Judgment, bool Reused = false, bool GroupGone = false);

/// <summary>Checks the worker's retained process identities against local process and containment evidence.</summary>
internal static partial class RunProcesses
{
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(5);

    internal static void ReadStarts(RunObservedState state, ContainedProcess? ownedChild = null)
    {
        if (UsesLinuxProcessEvidence)
        {
            ReadLinuxStarts(state, ownedChild?.Id);
        }
        else
        {
            state.SupervisorStartedUtcTicks = ReadUtcStart(state.Supervisor);
            state.ProcessStartedUtcTicks = ReadUtcStart(state.ProcessId.GetValueOrDefault());
        }
    }

    private static long? ReadUtcStart(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception error) when (error is ArgumentException || Uninspectable(error))
        {
            return null;
        }
    }

    // The run snapshot is machine-local mutable evidence. Reconciliation also requires the retained launch to agree
    // with the records and checks the containment boundary anew at preview, signing and storage.
    internal static ProcessJudgment ObservedBoundary(RunDirectory directory, AgentRuns.Run run)
    {
        try
        {
            if (directory.Read() is not { ProcessId: > 0 } state || state.Run != run.Id
                || !Timestamp(state.LaunchedAt, out DateTimeOffset launched)
                || run.Revisions.Any(record => EstateModel.BodyString(record, "dispatchedAt") is string at && at != state.LaunchedAt))
                return ProcessJudgment.Unresolved;

            bool boundaryExited = Timestamp(state.ExitedAt, out DateTimeOffset exited) && exited >= launched;
            ProcessJudgment boundary = Boundary(state, launched, boundaryExited);
            if (boundary == ProcessJudgment.Gone && !UsesLinuxProcessEvidence && OperatingSystem.IsWindows() && !boundaryExited
                && Supervisor(state, launched).Judgment != ProcessJudgment.Gone)
                return ProcessJudgment.Unresolved;
            return boundary;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return ProcessJudgment.Unresolved;
        }
    }

    private static bool Timestamp(string? value, out DateTimeOffset time) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);

    internal static ProcessObservation Supervisor(RunObservedState state, DateTimeOffset launched) =>
        Observe(state, state.Supervisor, state.SupervisorStartedUtcTicks, state.SupervisorStartedBootTicks, state.SupervisorLinuxPidInode, launched);

    internal static ProcessObservation Harness(RunObservedState state, DateTimeOffset launched) =>
        Observe(state, state.ProcessId.GetValueOrDefault(), state.ProcessStartedUtcTicks, state.ProcessStartedBootTicks, state.ProcessLinuxPidInode, launched);

    private static ProcessObservation Observe(RunObservedState state, int pid, long? utc, long? ticks, ulong? inode, DateTimeOffset launched)
    {
        if (!UsesLinuxProcessEvidence) return ObserveUtc(pid, utc, launched);
        if (pid <= 0 || utc is <= 0 || utc > DateTime.MaxValue.Ticks || ticks is < 0) return new(ProcessJudgment.Unresolved);
        return ObserveLinux(state, pid, ticks, inode);
    }

    // Lost observation and custody use the launch window on macOS and Windows. Reconciliation can use a retained start.
    internal static bool NativeProcessGone(int pid, DateTimeOffset launched) =>
        ObserveUtc(pid, null, launched).Judgment == ProcessJudgment.Gone;

    private static ProcessObservation ObserveUtc(int pid, long? utc, DateTimeOffset launched)
    {
        if (pid <= 0 || utc is <= 0) return new(ProcessJudgment.Unresolved);
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited) return new(ProcessJudgment.Gone);

            long start = process.StartTime.ToUniversalTime().Ticks;
            if (utc is long recorded)
                return start == recorded ? new(ProcessJudgment.Alive) : new(ProcessJudgment.Gone, Reused: true);
            return start - launched.UtcTicks > StartTolerance.Ticks
                ? new(ProcessJudgment.Gone, Reused: true) : new(ProcessJudgment.Unresolved);
        }
        catch (ArgumentException)
        {
            return new(ProcessJudgment.Gone);
        }
        catch (Exception error) when (Uninspectable(error))
        {
            return new(ProcessJudgment.Unresolved);
        }
    }

    private static bool Uninspectable(Exception error) =>
        error is InvalidOperationException or Win32Exception or NotSupportedException or UnauthorizedAccessException;

    // Windows callers also need a gone supervisor or a retained boundary exit. The job closes with the
    // last supervising handle, terminating the remaining members. On Unix the group can outlive its leader.
    internal static ProcessJudgment Boundary(RunObservedState state, DateTimeOffset launched, bool boundaryExited = false)
    {
        ProcessObservation harness = Harness(state, launched);
        if (harness.Judgment != ProcessJudgment.Gone) return harness.Judgment;
        if (UsesLinuxProcessEvidence)
            return LinuxBoundary(harness, !harness.GroupGone && LinuxGroupGone(state.ProcessId!.Value), boundaryExited);
        if (OperatingSystem.IsWindows()) return ProcessJudgment.Gone;

        return (ContainedProcess.UnixGroupGone(state.ProcessId!.Value) || harness.Reused && boundaryExited)
            ? ProcessJudgment.Gone : ProcessJudgment.Unresolved;
    }

    internal static ProcessJudgment LinuxBoundary(ProcessObservation harness, bool groupGone, bool boundaryExited = false)
    {
        if (harness.Judgment != ProcessJudgment.Gone) return harness.Judgment;
        return harness.GroupGone || groupGone || (harness.Reused && boundaryExited) ? ProcessJudgment.Gone : ProcessJudgment.Unresolved;
    }
}
