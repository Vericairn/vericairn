// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;

namespace Vericairn.Runtime.Workers;

internal static class LinuxProcessDescriptor
{
    private const nint PidFsMagic = 0x50494446;
    private const int EmptyPath = 0x1000; // AT_EMPTY_PATH
    private const uint Inode = 0x0100; // STATX_INO
    private const short PollIn = 0x0001; // POLLIN

    internal static ulong? ReadInode(int pid)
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

    internal static bool HasExited(int pid)
    {
        try
        {
            // Flags zero open a thread-group pidfd, including on kernels without pidfs.
            int fd = pidfd_open(pid, 0);
            if (fd < 0) return false;
            try
            {
                var descriptor = new PollDescriptor { FileDescriptor = fd, Events = PollIn };
                return poll(ref descriptor, 1, 0) == 1 && (descriptor.ReturnedEvents & PollIn) != 0;
            }
            finally
            {
                _ = close(fd);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int FileDescriptor;
        public short Events;
        public short ReturnedEvents;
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
    private static extern int poll(ref PollDescriptor descriptor, nuint count, int timeout);

    [DllImport("libc")]
    private static extern int close(int fd);
}
