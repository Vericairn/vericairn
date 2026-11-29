// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;

namespace Vericairn.Records.Processes;

/// <summary>Native open flags from XNU's sys/fcntl.h and Linux's architecture-specific UAPI asm/fcntl.h.</summary>
internal readonly record struct UnixFileOpenFlags(
    int NoFollow, int CloseOnExec, int Directory, int NonBlock, int NoControllingTerminal, int Create, int Exclusive)
{
    internal const int ReadOnly = 0;
    internal const int WriteOnly = 1;
    internal const int ReadWrite = 2;
    internal const int MacEventOnly = 0x8000;

    internal int DirectoryNoFollow => ReadOnly | NoFollow | CloseOnExec | Directory;

    internal static UnixFileOpenFlags Current => For(
        OperatingSystem.IsMacOS() ? OSPlatform.OSX : OperatingSystem.IsLinux() ? OSPlatform.Linux : default,
        RuntimeInformation.ProcessArchitecture);

    internal static UnixFileOpenFlags For(OSPlatform platform, Architecture architecture) => architecture switch
    {
        Architecture.X64 or Architecture.Arm64 when platform == OSPlatform.OSX =>
            new(NoFollow: 0x100, CloseOnExec: 0x01000000, Directory: 0x100000, NonBlock: 0x4,
                NoControllingTerminal: 0x20000, Create: 0x200, Exclusive: 0x800),
        Architecture.X64 when platform == OSPlatform.Linux =>
            new(NoFollow: 0x20000, CloseOnExec: 0x80000, Directory: 0x10000, NonBlock: 0x800,
                NoControllingTerminal: 0x100, Create: 0x40, Exclusive: 0x80),
        Architecture.Arm64 when platform == OSPlatform.Linux =>
            new(NoFollow: 0x8000, CloseOnExec: 0x80000, Directory: 0x4000, NonBlock: 0x800,
                NoControllingTerminal: 0x100, Create: 0x40, Exclusive: 0x80),
        _ => throw new IOException("this platform cannot safely open repository files."),
    };
}
