// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;

namespace Vericairn.Runtime.Workers;

internal static class LinuxPidInode
{
    private const nint PidFsMagic = 0x50494446;
    private const int EmptyPath = 0x1000; // AT_EMPTY_PATH
    private const uint Inode = 0x0100; // STATX_INO

    internal static ulong? Read(int pid)
    {
        // pidfs has a boot-local 64-bit inode counter. Its 32-bit inode numbers can be reused.
        if (!Environment.Is64BitProcess) return null;
        try
        {
            int fd = pidfd_open(pid, 0);
            if (fd < 0) return null;
            try
            {
                // Older kernels open pidfds on anon_inodefs, where unrelated descriptors share an inode.
                if (fstatfs(fd, out FileSystemStatus fileSystem) != 0 || fileSystem.Type != PidFsMagic) return null;
                if (statx(fd, string.Empty, EmptyPath, Inode, out FileStatus stat) != 0 || (stat.Mask & Inode) == 0) return null;
                return stat.Inode > 0 ? stat.Inode : null;
            }
            finally
            {
                _ = close(fd);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileSystemStatus
    {
        [FieldOffset(0)] public nint Type;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileStatus
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
    }

    [DllImport("libc")]
    private static extern int pidfd_open(int pid, uint flags);

    [DllImport("libc")]
    private static extern int fstatfs(int fd, out FileSystemStatus status);

    [DllImport("libc")]
    private static extern int statx(int fd, string path, int flags, uint mask, out FileStatus status);

    [DllImport("libc")]
    private static extern int close(int fd);
}
