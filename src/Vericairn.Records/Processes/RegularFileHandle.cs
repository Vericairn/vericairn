// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

/// <summary>Opens an observed file without following its final component or blocking on a substituted pipe.</summary>
internal static class RegularFileHandle
{
    internal static SafeFileHandle Open(string path, bool singleLink = false)
    {
        if (OperatingSystem.IsWindows())
        {
            SafeFileHandle handle = CreateFileW(ExtendedWindowsPath(Path.GetFullPath(path)), 0x80000000, 7, 0, 3, 0x00200000, 0); // OPEN_REPARSE_POINT
            if (handle.IsInvalid || GetFileType(handle) != 1 || !GetFileInformationByHandleEx(handle, 9, out FileTag tag, 8)
                || (tag.Attributes & (0x400u | 0x10u)) != 0 || singleLink && !HasSingleWindowsLink(handle))
            {
                handle.Dispose();
                throw new IOException("The observed entry is not a regular file.");
            }
            return handle;
        }

        bool darwin = OperatingSystem.IsMacOS();
        int modeOffset = darwin ? 4 : RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => 16,
            Architecture.X64 => 24,
            _ => throw new IOException("This platform cannot observe regular files safely."),
        };

        // Classify first, then open with no-follow and nonblocking flags, then inspect the acquired descriptor.
        byte[] status = new byte[256];
        if (lstat(path, status) != 0 || !Regular())
            throw new IOException("The observed entry is not a regular file.");
        int descriptor = open(path, darwin ? 0x4 | 0x100 : 0x800 | 0x20000);
        var result = new SafeFileHandle(descriptor, ownsHandle: true);
        if (result.IsInvalid || fstat(result, status) != 0 || !Regular() || singleLink && LinkCount() != 1)
        {
            result.Dispose();
            throw new IOException("The observed entry is not a regular file.");
        }
        return result;

        bool Regular() => (BitConverter.ToUInt16(status, modeOffset) & 0xf000) == 0x8000;
        ulong LinkCount() => darwin ? BitConverter.ToUInt16(status, 6) : modeOffset == 16
            ? BitConverter.ToUInt32(status, 20) : BitConverter.ToUInt64(status, 16);
    }

    internal static bool SameFile(SafeFileHandle first, SafeFileHandle second)
    {
        bool windows = OperatingSystem.IsWindows();
        byte[] left = new byte[windows ? 24 : 256];
        byte[] right = new byte[left.Length];
        if (windows)
        {
            // FILE_ID_INFO includes the volume serial number and the 128-bit file id.
            if (!GetFileInformationByHandleEx(first, 18, left, left.Length)
                || !GetFileInformationByHandleEx(second, 18, right, right.Length))
                throw new IOException("The observed file's identity is unavailable.");
            return left.AsSpan().SequenceEqual(right);
        }

        if (fstat(first, left) != 0 || fstat(second, right) != 0)
            throw new IOException("The observed file's identity is unavailable.");
        int deviceBytes = OperatingSystem.IsMacOS() ? 4 : 8;
        return left.AsSpan(0, deviceBytes).SequenceEqual(right.AsSpan(0, deviceBytes))
            && left.AsSpan(8, 8).SequenceEqual(right.AsSpan(8, 8));
    }

    private static bool HasSingleWindowsLink(SafeFileHandle handle)
    {
        byte[] status = new byte[24]; // FILE_STANDARD_INFO
        return GetFileInformationByHandleEx(handle, 1, status, status.Length) && BitConverter.ToUInt32(status, 16) == 1;
    }

    internal static string ExtendedWindowsPath(string full) =>
        full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full
            : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;

#pragma warning disable SYSLIB1054
#pragma warning disable CA2101
    [DllImport("libc", SetLastError = true)] private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int lstat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] status);
    [DllImport("libc", SetLastError = true)] private static extern int fstat(SafeFileHandle file, [Out] byte[] status);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileTag info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, [Out] byte[] info, int size);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
    [StructLayout(LayoutKind.Sequential)] private struct FileTag { public uint Attributes, Tag; }
}
