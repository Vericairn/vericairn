// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

/// <summary>A process reference held while observing or cleaning up one recorded local daemon launch.</summary>
internal sealed class DaemonLaunchProcess(Process process, DaemonLaunchReceipt receipt, SafeFileHandle? descriptor, bool ownsProcess) : IDisposable
{
    private const int NoSuchProcess = 3, NotImplemented = 38, PermissionDenied = 1, KillSignal = 9;
    internal DaemonLaunchReceipt Receipt => receipt;

    internal static DaemonLaunchProcess Capture(Process child, Guid instanceId) =>
        Attach(child, () => new(child.Id, DaemonLaunchReceipt.ReadCreationMarker(child), instanceId), ownsProcess: false)
        ?? throw new InvalidOperationException("The daemon process exited before its launch could be recorded.");

    internal static DaemonLaunchProcess? Open(DaemonLaunchReceipt receipt)
    {
        Process process;
        try { process = Process.GetProcessById(receipt.ProcessId); }
        catch (ArgumentException) { return null; }

        return Attach(process, () => receipt, ownsProcess: true);
    }

    private static DaemonLaunchProcess? Attach(Process process, Func<DaemonLaunchReceipt> getReceipt, bool ownsProcess)
    {
        SafeFileHandle? descriptor = null;
        bool attached = false;
        try
        {
            if (process.HasExited) return null;
            // Acquire the lifetime-bound reference before sampling or comparing the creation marker.
            if (OperatingSystem.IsWindows()) _ = process.SafeHandle;
            if (OperatingSystem.IsLinux()) descriptor = OpenLinuxDescriptor(process.Id);

            if (process.HasExited) return null;
            DaemonLaunchReceipt receipt = getReceipt();
            var launch = new DaemonLaunchProcess(process, receipt, descriptor, ownsProcess);
            if (!receipt.Matches(process) || !launch.IsAlive) return null;
            attached = true;
            return launch;
        }
        finally
        {
            if (!attached)
            {
                descriptor?.Dispose();
                if (ownsProcess) process.Dispose();
            }
        }
    }

    internal bool IsAlive
    {
        get
        {
            if (descriptor is not null)
            {
                var poll = new PollDescriptor { Descriptor = (int)descriptor.DangerousGetHandle(), Events = 1 }; // POLLIN on exit
                int result = Poll(ref poll, 1, 0);
                if (result < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                return result == 0;
            }

            return OperatingSystem.IsWindows() ? !process.HasExited : MatchesLivePid();
        }
    }

    internal bool TryKill()
    {
        if (OperatingSystem.IsWindows())
        {
            // Process.Kill uses the process handle retained before the marker comparison.
            try { process.Kill(); }
            catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception) && process.HasExited) { return false; }
            return true;
        }

        if (descriptor is not null)
        {
            return SignalSucceeded(SignalLinuxDescriptor(descriptor));
        }

        // macOS and Linux without usable pidfds have no process-bound kill here. Read a fresh marker immediately before kill.
        return MatchesLivePid() && SignalSucceeded(Kill(receipt.ProcessId, KillSignal));
    }

    private bool MatchesLivePid()
    {
        // Process.StartTime can cache the value, so each numeric-PID check uses a new process reader.
        try
        {
            using Process current = Process.GetProcessById(receipt.ProcessId);
            return receipt.Matches(current);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        while (IsAlive) await Task.Delay(25, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        descriptor?.Dispose();
        if (ownsProcess) process.Dispose();
    }

    private static bool SignalSucceeded(int result)
    {
        if (result == 0) return true;
        int error = Marshal.GetLastPInvokeError();
        if (error == NoSuchProcess) return false;
        throw new Win32Exception(error);
    }

    private static bool UseLinuxSystemCalls => RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    private static SafeFileHandle? OpenLinuxDescriptor(int pid)
    {
        try
        {
            // Supported 64-bit Linux ABIs expose these calls even when the installed libc lacks wrappers.
            int fd = UseLinuxSystemCalls ? (int)OpenPidSystemCall(434, pid, 0) : OpenPidFileDescriptor(pid, 0);
            if (fd >= 0) return new SafeFileHandle(fd, ownsHandle: true);
            int error = Marshal.GetLastPInvokeError();
            if (error is NotImplemented or PermissionDenied or NoSuchProcess) return null;
            throw new Win32Exception(error);
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    private static int SignalLinuxDescriptor(SafeFileHandle descriptor) => UseLinuxSystemCalls
        ? (int)SignalPidSystemCall(424, (int)descriptor.DangerousGetHandle(), KillSignal, 0, 0)
        : SendSignalToPidFileDescriptor(descriptor, KillSignal, 0, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static extern int Poll(ref PollDescriptor descriptor, nuint count, int timeout);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint OpenPidSystemCall(nint number, int pid, uint flags);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint SignalPidSystemCall(nint number, int descriptor, int signal, nint info, uint flags);

    [DllImport("libc", EntryPoint = "pidfd_open", SetLastError = true)]
    private static extern int OpenPidFileDescriptor(int pid, uint flags);

    [DllImport("libc", EntryPoint = "pidfd_send_signal", SetLastError = true)]
    private static extern int SendSignalToPidFileDescriptor(SafeFileHandle descriptor, int signal, nint info, uint flags);
}
