// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Text;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal sealed partial class OpenedDirectory
    {
        // Read the link itself, relative to the already opened directory.
        internal string? ReadLink(string leaf)
        {
            if (OperatingSystem.IsWindows()) return ReadWindowsLink(leaf);
            byte[] bytes = new byte[4096];
            nint length = readlinkat(Descriptor, leaf, bytes, (nuint)bytes.Length);
            return length > 0 && length < bytes.Length ? Encoding.UTF8.GetString(bytes, 0, (int)length) : null;
        }

        internal string? PhysicalPath()
        {
            if (OperatingSystem.IsWindows()) return GetWindowsPhysicalPath(DirectoryHandle);
            if (!OperatingSystem.IsMacOS())
            {
                byte[] bytes = new byte[4096];
                nint length = readlinkat(-1, $"/proc/self/fd/{Descriptor}", bytes, (nuint)bytes.Length);
                return length > 0 && length < bytes.Length ? Encoding.UTF8.GetString(bytes, 0, (int)length) : null;
            }

            const int getPath = 50; // F_GETPATH
            byte[] path = new byte[1024]; // MAXPATHLEN
            int result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? GetPathMacArm64(Descriptor, getPath, 0, 0, 0, 0, 0, 0, path)
                : GetPathMac(Descriptor, getPath, path);
            int end = Array.IndexOf(path, (byte)0);
            return result == 0 && end > 0 ? Encoding.UTF8.GetString(path, 0, end) : null;
        }
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Unix paths are UTF-8.
    [DllImport("libc", SetLastError = true)]
    private static extern nint readlinkat(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string leaf, [Out] byte[] path, nuint size);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int GetPathMac(int descriptor, int command, [Out] byte[] path);

    // Darwin ARM64 puts fcntl's variadic pointer in the first stack slot.
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int GetPathMacArm64(int descriptor, int command,
        long unusedX2, long unusedX3, long unusedX4, long unusedX5, long unusedX6, long unusedX7, [Out] byte[] path);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
}
