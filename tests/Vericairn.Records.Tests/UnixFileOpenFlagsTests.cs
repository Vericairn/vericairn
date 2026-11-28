// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class UnixFileOpenFlagsTests
{
    // XNU bsd/sys/fcntl.h, Linux include/uapi/asm-generic/fcntl.h and arch/arm64/include/uapi/asm/fcntl.h.
    [Theory]
    [InlineData("OSX", Architecture.X64, 0x100, 0x01000000, 0x100000, 0x4, 0x20000, 0x200, 0x800)]
    [InlineData("OSX", Architecture.Arm64, 0x100, 0x01000000, 0x100000, 0x4, 0x20000, 0x200, 0x800)]
    [InlineData("LINUX", Architecture.X64, 0x20000, 0x80000, 0x10000, 0x800, 0x100, 0x40, 0x80)]
    [InlineData("LINUX", Architecture.Arm64, 0x8000, 0x80000, 0x4000, 0x800, 0x100, 0x40, 0x80)]
    public void EverySupportedUnixAbiMatchesItsDocumentedOpenFlags(string platform, Architecture architecture,
        int noFollow, int closeOnExec, int directory, int nonBlock, int noControllingTerminal, int create, int exclusive)
    {
        UnixFileOpenFlags flags = UnixFileOpenFlags.For(OSPlatform.Create(platform), architecture);

        Assert.Equal(noFollow, flags.NoFollow);
        Assert.Equal(closeOnExec, flags.CloseOnExec);
        Assert.Equal(directory, flags.Directory);
        Assert.Equal(nonBlock, flags.NonBlock);
        Assert.Equal(noControllingTerminal, flags.NoControllingTerminal);
        Assert.Equal(create, flags.Create);
        Assert.Equal(exclusive, flags.Exclusive);
        Assert.Equal(noFollow | closeOnExec | directory, flags.DirectoryNoFollow);
    }

    [Fact]
    public void AccessAndEventModesMatchTheirDocumentedOpenFlags()
    {
        Assert.Equal(0, UnixFileOpenFlags.ReadOnly);
        Assert.Equal(1, UnixFileOpenFlags.WriteOnly);
        Assert.Equal(2, UnixFileOpenFlags.ReadWrite);
        Assert.Equal(0x8000, UnixFileOpenFlags.MacEventOnly);
    }
}
