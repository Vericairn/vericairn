// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal const UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // Change time distinguishes a newly created socket even if the filesystem reuses its inode.
    internal readonly record struct SocketIdentity(ulong Device, ulong Inode, long ChangedSeconds, long ChangedNanoseconds);

    internal sealed partial class OpenedDirectory
    {
        internal void RequirePrivateUnixDirectory()
        {
            if (OperatingSystem.IsWindows()) return;

            byte[] stat = new byte[256];
            int result = MacIntel ? FstatMac(DirectoryHandle, stat) : fstat(DirectoryHandle, stat);
            if (result != 0) throw NativeFailure("the daemon launch directory could not be verified.");

            int ownerOffset = OperatingSystem.IsMacOS() ? 16
                : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 24 : 28;
            Entry entry = Stat(stat);
            if (entry.Type != DirectoryMode || (entry.Mode & 0xfff) != (int)PrivateDirectoryMode
                || BitConverter.ToUInt32(stat, ownerOffset) != geteuid())
            {
                throw new IOException("the daemon launch directory is not owned by the current user with mode 0700.");
            }
        }

        internal SocketIdentity? ReadSocketIdentity(string leaf)
        {
            const int socketMode = 0xc000;
            byte[] stat = new byte[256];
            string full = Path.Combine(FullPath, leaf);
            try
            {
                if (ClassifyUnix(Descriptor, leaf, full, stat).Type != socketMode)
                    throw new IOException("the launch entry is not a Unix socket.");
            }
            catch (FileNotFoundException)
            {
                return null;
            }

            bool mac = OperatingSystem.IsMacOS();
            ulong device = mac ? BitConverter.ToUInt32(stat, 0) : BitConverter.ToUInt64(stat, 0);
            ulong inode = BitConverter.ToUInt64(stat, 8);
            int changedOffset = mac ? 64 : 104;
            return new SocketIdentity(device, inode, BitConverter.ToInt64(stat, changedOffset),
                BitConverter.ToInt64(stat, changedOffset + sizeof(long)));
        }

        internal void RemoveSocket(string leaf, SocketIdentity? expected)
        {
            SocketIdentity? actual = ReadSocketIdentity(leaf);
            if (actual is null) return;
            if (expected is null || actual != expected)
                throw new IOException("the Unix socket's identity does not match the launch's bound socket.");

            if (unlinkat(Descriptor, leaf, 0) != 0 && Marshal.GetLastPInvokeError() != 2) // ENOENT
                throw NativeFailure("the verified launch socket could not be removed.");
        }
    }

    [DllImport("libc")]
    private static extern uint geteuid();
}
