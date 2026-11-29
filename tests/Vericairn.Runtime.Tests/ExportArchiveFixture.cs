// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Text;

namespace Vericairn.Runtime.Tests;

public static class ExportArchiveFixture
{
    // The archives built by these tests have one disk, no ZIP comment and no ZIP64 fields.
    public static (int Local, int Central) MemberHeaders(byte[] archive, string name)
    {
        int end = archive.Length - 22;
        Assert.Equal(0x06054b50u, BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(end)));
        int central = ReadOffset(end + 16);
        byte[] encodedName = Encoding.UTF8.GetBytes(name);
        while (central < end)
        {
            Assert.Equal(0x02014b50u, BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(central)));
            int nameLength = ReadLength(central + 28);
            if (archive.AsSpan(central + 46, nameLength).SequenceEqual(encodedName))
            {
                int local = ReadOffset(central + 42);
                Assert.Equal(0x04034b50u, BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(local)));
                return (local, central);
            }

            central += 46 + nameLength + ReadLength(central + 30) + ReadLength(central + 32);
        }

        throw new InvalidOperationException($"Test archive is missing '{name}'.");

        int ReadOffset(int offset) => BinaryPrimitives.ReadInt32LittleEndian(archive.AsSpan(offset));
        int ReadLength(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan(offset));
    }
}
