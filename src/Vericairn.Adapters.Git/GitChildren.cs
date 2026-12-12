// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Adapters.Git;

/// <summary>
/// From 0.9.6 (FIX-212): every git process the adapter starts ends with this process. On Windows each is assigned, as it starts, to
/// one job object of this process that kills its members when its last handle closes, which the system does when this process ends
/// however it ends; a git started there by Git for Windows' launcher joins the job with it. Everywhere, the long-lived readers
/// (<see cref="GitBlobBatch"/>) are also ended when the process exits normally, so a command, a daemon or a test host never leaves
/// one behind.
/// </summary>
internal static class GitChildren
{
    private const uint KillOnJobClose = 0x2000;
    private static readonly object Gate = new();
    private static readonly HashSet<Process> Live = [];
    private static readonly Lazy<SafeFileHandle?> Job = new(CreateJob);
    private static bool exitHooked;

    /// <summary>Puts a started git process in this process's job, on Windows; elsewhere, and if the job cannot be used, nothing.</summary>
    internal static void Contain(Process process)
    {
        if (!OperatingSystem.IsWindows() || Job.Value is not { } job) return;
        try
        {
            // A process that has already exited cannot join; there is nothing left to end.
            _ = AssignProcessToJobObject(job, process.SafeHandle);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It exited before it could be assigned.
        }
    }

    /// <summary>Whether a process is in this process's job, on Windows; null elsewhere or without a job. For tests.</summary>
    internal static bool? Contained(Process process)
    {
        if (!OperatingSystem.IsWindows() || Job.Value is not { } job) return null;
        return IsProcessInJob(process.SafeHandle, job, out bool member) ? member : null;
    }

    /// <summary>Tracks a long-lived reader until <see cref="Release"/>, ending it when this process exits first.</summary>
    internal static void Track(Process process)
    {
        lock (Gate)
        {
            Live.Add(process);
            if (exitHooked) return;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => EndAll();
            exitHooked = true;
        }
    }

    /// <summary>Stops tracking a reader its owner has ended.</summary>
    internal static void Release(Process process)
    {
        lock (Gate) Live.Remove(process);
    }

    /// <summary>The long-lived readers this process still runs, for tests.</summary>
    internal static int LiveCount
    {
        get { lock (Gate) return Live.Count(p => !Exited(p)); }
    }

    /// <summary>Ends every tracked reader and its process tree and waits briefly for each to go: what the process-exit hook runs.</summary>
    internal static void EndAll() => EndAll(static _ => true);

    /// <summary>
    /// Ends the tracked readers <paramref name="which"/> selects, as <see cref="EndAll()"/> ends them all; a test ends only its own,
    /// since other tests in the same host may be reading through theirs.
    /// </summary>
    internal static void EndAll(Func<Process, bool> which)
    {
        Process[] ending;
        lock (Gate)
        {
            ending = [.. Live.Where(which)];
            foreach (Process process in ending) Live.Remove(process);
        }
        foreach (Process process in ending) End(process, TimeSpan.FromSeconds(2));
    }

    /// <summary>Ends a process and its tree, then waits up to <paramref name="wait"/> for it to exit; true when it has.</summary>
    internal static bool End(Process process, TimeSpan wait)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return process.WaitForExit(wait);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already exited or never started.
            return true;
        }
    }

    private static bool Exited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    private static SafeFileHandle? CreateJob()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            SafeFileHandle job = CreateJobObjectW(0, null);
            if (job.IsInvalid)
            {
                job.Dispose();
                return null;
            }
            var limits = new JobLimits { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };
            if (SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>())) return job;
            job.Dispose();
            return null;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

#pragma warning disable SYSLIB1054
#pragma warning disable CA2101
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateJobObjectW(nint security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits information, int size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool result);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054

    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits { public long ProcessTime, JobTime; public uint LimitFlags; public nuint Minimum, Maximum; public uint ActiveLimit; public nuint Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct JobLimits { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob; }
}
