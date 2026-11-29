// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;

namespace Vericairn.Records.Processes;

internal static class UnixFileOpen
{
    internal static int CreateAt(int parent, string name, int flags, UnixFileMode mode) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? OpenCreateAtMacArm64(parent, name, flags, 0, 0, 0, 0, 0, (long)mode)
            : OpenCreateAt(parent, name, flags, (int)mode);

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Explicit UTF-8 Unix paths.
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    internal static extern int OpenAt(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenCreateAt(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, int mode);

    // Darwin ARM64 puts the variadic mode in the first stack slot. Reserve x3 through x7
    // so the fixed managed declaration places the mode there and the kernel still applies the umask.
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenCreateAtMacArm64(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags,
        long unusedX3, long unusedX4, long unusedX5, long unusedX6, long unusedX7, long mode);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
}
