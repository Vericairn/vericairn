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
    private const int PidfdOpenSystemCall = 434; // __NR_pidfd_open on Linux x64 and arm64

    internal static ulong? ReadInode(int pid)
    {
        // pidfs has a boot-local 64-bit inode counter. Its 32-bit inode numbers can be reused.
        return Environment.Is64BitProcess ? ReadEvidence(pid, readInode: true, checkExit: false).Inode : null;
    }

    internal static bool HasExited(int pid, Func<int, int>? namedOpen = null, bool procfsGroupExited = false) =>
        ReadEvidence(pid, readInode: false, checkExit: true, namedOpen, procfsGroupExited).Exited;

    internal static (ulong? Inode, bool Exited) ReadEvidence(int pid, bool readInode, bool checkExit,
        Func<int, int>? namedOpen = null, bool procfsGroupExited = false)
    {
        int fd;
        try
        {
            // Flags zero open a thread-group pidfd, including on kernels without pidfs.
            fd = OpenProcessDescriptor(pid, namedOpen);
        }
        catch (EntryPointNotFoundException)
        {
            fd = -1;
        }

        // Only an unavailable open can use the procfs proof. An open descriptor owns the readiness decision.
        if (fd < 0) return (null, checkExit && procfsGroupExited);
        try
        {
            ulong? inode = readInode && Environment.Is64BitProcess ? ReadDescriptorInode(fd) : null;
            return (inode, checkExit && DescriptorHasExited(fd));
        }
        catch (EntryPointNotFoundException)
        {
            return default;
        }
        finally
        {
            _ = close(fd);
        }
    }

    private static ulong? ReadDescriptorInode(int fd)
    {
        try
        {
            // Older kernels open pidfds on anon_inodefs, where unrelated descriptors share an inode.
            if (fstatfs(fd, out FileSystemStatus fileSystem) != 0 || fileSystem.Type != PidFsMagic) return null;
            if (statx(fd, string.Empty, EmptyPath, Inode, out FileStatus stat) != 0 || (stat.Mask & Inode) == 0) return null;
            return stat.Inode > 0 ? stat.Inode : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static bool DescriptorHasExited(int fd)
    {
        var descriptor = new PollDescriptor { FileDescriptor = fd, Events = PollIn };
        return poll(ref descriptor, 1, 0) == 1 && (descriptor.ReturnedEvents & PollIn) != 0;
    }

    internal static int OpenProcessDescriptor(int pid, Func<int, int>? namedOpen = null, Func<int, int>? kernelOpen = null)
    {
        try
        {
            return namedOpen is null ? pidfd_open(pid, 0) : namedOpen(pid);
        }
        catch (EntryPointNotFoundException)
        {
            return kernelOpen is null ? OpenFromKernel(pid) : kernelOpen(pid);
        }
    }

    private static int OpenFromKernel(int pid)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            return -1;

        // The operation takes a PID and flags. Zero flags select the whole thread group.
        return (int)syscall(PidfdOpenSystemCall, pid, 0, 0, 0, 0, 0);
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
    private static extern nint syscall(nint number, nint arg1, nint arg2, nint arg3, nint arg4, nint arg5, nint arg6);

    [DllImport("libc")]
    private static extern int fstatfs(int fd, out FileSystemStatus status);

    [DllImport("libc")]
    private static extern int statx(int fd, string path, int flags, uint mask, out FileStatus status);

    [DllImport("libc")]
    private static extern int poll(ref PollDescriptor descriptor, nuint count, int timeout);

    [DllImport("libc")]
    private static extern int close(int fd);
}
