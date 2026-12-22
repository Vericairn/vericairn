// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;

namespace Vericairn.Records.Processes;

internal sealed partial class DaemonLaunchProcess
{
    internal readonly record struct MacSignalIdentity(int ProcessId, uint Version, long CreationMarker)
    {
        private const string Library = "/usr/lib/libproc.dylib";
        private const string SignalEntryPoint = "proc_signal_with_audittoken";
        private const int BsdInfoWithUniqueId = 18; // PROC_PIDT_BSDINFOWITHUNIQID
        private const int BsdInfoWithUniqueIdSize = 192;

        internal static bool IsAvailable { get; } = HasSignalRoutine();

        private static bool HasSignalRoutine()
        {
            if (!NativeLibrary.TryLoad(Library, out nint library)) return false;
            try { return NativeLibrary.TryGetExport(library, SignalEntryPoint, out _); }
            finally { NativeLibrary.Free(library); }
        }

        internal static MacSignalIdentity? Read(int pid)
        {
            if (ReadProcessInformation(pid, BsdInfoWithUniqueId, 0, out MacProcessInformation info, BsdInfoWithUniqueIdSize)
                != BsdInfoWithUniqueIdSize || info.ProcessId != pid)
            {
                return null;
            }

            // Match Process.StartTime's conversion so earlier local receipts use the same marker.
            long created = DateTime.UnixEpoch.Ticks +
                TimeSpan.FromSeconds(info.StartSeconds + info.StartMicroseconds / 1_000_000d).Ticks;
            return new MacSignalIdentity(pid, info.PidVersion, created);
        }

        internal int Signal(int signal)
        {
            // XNU checks the PID version while holding the process it signals. The wrapper returns the error directly.
            var auditToken = new MacAuditToken { Pid = ProcessId, PidVersion = Version };
            return SignalProcess(ref auditToken, signal);
        }

        // XNU proc_info.h and proc_info_private.h define this 64-bit proc_bsdinfowithuniqid layout.
        [StructLayout(LayoutKind.Explicit, Size = BsdInfoWithUniqueIdSize)]
        private struct MacProcessInformation
        {
            [FieldOffset(12)] public int ProcessId;
            [FieldOffset(120)] public ulong StartSeconds;
            [FieldOffset(128)] public ulong StartMicroseconds;
            [FieldOffset(168)] public uint PidVersion;
        }

        [StructLayout(LayoutKind.Explicit, Size = 32)]
        private struct MacAuditToken
        {
            [FieldOffset(20)] public int Pid;
            [FieldOffset(28)] public uint PidVersion;
        }

        [DllImport(Library, EntryPoint = "proc_pidinfo")]
        private static extern int ReadProcessInformation(int pid, int flavor, ulong arg, out MacProcessInformation info, int size);

        [DllImport(Library, EntryPoint = SignalEntryPoint)]
        private static extern int SignalProcess(ref MacAuditToken auditToken, int signal);
    }
}
