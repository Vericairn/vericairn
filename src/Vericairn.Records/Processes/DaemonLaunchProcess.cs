// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

/// <summary>A process reference held while observing or cleaning up one recorded local daemon launch.</summary>
internal sealed partial class DaemonLaunchProcess(Process process, DaemonLaunchReceipt receipt, SafeFileHandle? descriptor,
    DaemonLaunchProcess.MacSignalIdentity? macIdentity, bool ownsProcess) : IDisposable
{
    private const int NoSuchProcess = 3, Interrupted = 4, NotImplemented = 38, PermissionDenied = 1, KillSignal = 9;
    private const short PollReadable = 1, PollHangup = 16;
    // Set once Dispose releases the process reference. Clients can check streams against this launch from other threads.
    private int released;
    internal DaemonLaunchReceipt Receipt => receipt;

    internal static DaemonLaunchProcess Capture(Process child, Guid instanceId, string? socketPath = null) =>
        Attach(child, () => new(child.Id, DaemonLaunchReceipt.ReadCreationMarker(child), instanceId, socketPath), ownsProcess: false)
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
            MacSignalIdentity? macIdentity = null;
            if (OperatingSystem.IsMacOS() && MacSignalIdentity.IsAvailable)
            {
                // Read the creation time and the signal's PID version in the same kernel snapshot.
                macIdentity = MacSignalIdentity.Read(process.Id);
                if (macIdentity is not { } observed || observed.CreationMarker != receipt.CreationMarker) return null;
            }
            var launch = new DaemonLaunchProcess(process, receipt, descriptor, macIdentity, ownsProcess);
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

    /// <summary>Independently prove exit or replacement. Unreadable identity evidence leaves the artifacts alone.</summary>
    internal static bool IsProvenDead(DaemonLaunchReceipt receipt)
    {
        Process current;
        try { current = Process.GetProcessById(receipt.ProcessId); }
        catch (ArgumentException)
        {
            return OperatingSystem.IsWindows() || PidIsMissing(receipt.ProcessId);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return false;
        }

        using (current)
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var identity = DaemonLaunchReceipt.ReadLinuxIdentity(current);
                return identity.Exited || identity.CreationMarker != receipt.CreationMarker;
            }

            return (OperatingSystem.IsWindows() && current.HasExited)
                || DaemonLaunchReceipt.ReadCreationMarker(current) != receipt.CreationMarker;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception)
        {
            return !OperatingSystem.IsWindows() && PidIsMissing(receipt.ProcessId);
        }
    }

    // Signal 0 only asks the kernel whether the PID exists. Access denied and other errors prove nothing.
    private static bool PidIsMissing(int pid) => Kill(pid, 0) == -1 && Marshal.GetLastPInvokeError() == NoSuchProcess;

    /// <summary>
    /// Whether the held reference still identifies the launched process. A released launch identifies no process, so a stream checked
    /// against it after its client's connection let it go is refused.
    /// </summary>
    internal bool IsAlive
    {
        get
        {
            if (Volatile.Read(ref released) != 0) return false;
            try
            {
                return descriptor is not null ? !DescriptorExited(descriptor)
                    : OperatingSystem.IsWindows() ? !process.HasExited
                    : macIdentity is { } identity ? MacSignalIdentity.Read(receipt.ProcessId) == identity : MatchesLivePid();
            }
            catch (InvalidOperationException) when (Volatile.Read(ref released) != 0)
            {
                return false; // Released while it was asked.
            }
        }
    }

    private static bool DescriptorExited(SafeFileHandle descriptor)
    {
        // Hold the descriptor while it is polled, so a concurrent Dispose cannot close it and let another file take its number.
        bool held = false;
        try { descriptor.DangerousAddRef(ref held); }
        catch (ObjectDisposedException) { return true; }

        try
        {
            var poll = new PollDescriptor { Descriptor = (int)descriptor.DangerousGetHandle(), Events = PollReadable };
            int result;
            do { result = Poll(ref poll, 1, 0); }
            while (result < 0 && Marshal.GetLastPInvokeError() == Interrupted);
            if (result < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (result == 0) return false;
            if ((poll.ReturnedEvents & (PollReadable | PollHangup)) != 0) return true;
            throw new IOException("The daemon's process descriptor reported an unexpected poll result.");
        }
        finally
        {
            if (held) descriptor.DangerousRelease();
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

        if (macIdentity is { } identity)
        {
            return CheckSignalError(identity.Signal(KillSignal));
        }

        // Only the process number remains, and another process can take that number between any check of it and a signal to it.
        throw new InvalidOperationException(
            $"This host offers no reference bound to daemon {receipt.ProcessId}'s lifetime, so it is not signaled by its process number.");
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
        if (!ownsProcess || OperatingSystem.IsWindows())
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        while (descriptor is not null ? !DescriptorExited(descriptor) : !IsProvenDead(receipt))
        {
            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        Volatile.Write(ref released, 1);
        descriptor?.Dispose();
        if (ownsProcess) process.Dispose();
    }

    private static bool SignalSucceeded(int result) => CheckSignalError(result == 0 ? 0 : Marshal.GetLastPInvokeError());

    private static bool CheckSignalError(int error)
    {
        if (error == 0) return true;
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
