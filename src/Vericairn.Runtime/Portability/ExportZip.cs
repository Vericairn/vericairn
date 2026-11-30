// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.IO.Compression;
using ArmCrc32 = System.Runtime.Intrinsics.Arm.Crc32;

namespace Vericairn.Runtime.Portability;

internal static class ExportZip
{
    private const int CrcTableWidth = 256;
    private static readonly uint[] CrcTable = BuildCrcTable();

    internal static byte[]? ReadEntry(ZipArchiveEntry entry) => ReadEntry(entry, out _);

    internal static byte[]? ReadEntry(ZipArchiveEntry entry, out bool truncated)
    {
        truncated = false;
        // Vericairn exports do not use ZIP encryption. Read the flag from the central directory, as ZipArchive does.
        if (entry.IsEncrypted) return null;

        long length = entry.Length;
        try
        {
            using Stream stream = entry.Open();
            using var data = new MemoryStream();
            Span<byte> buffer = stackalloc byte[8192];
            int read;
            while ((read = stream.Read(buffer)) != 0)
            {
                if (read > length - data.Length) return null;
                data.Write(buffer[..read]);
            }

            truncated = data.Length < length;
            if (truncated || Crc32(data.GetBuffer().AsSpan(0, (int)data.Length)) != entry.Crc32) return null;
            return data.ToArray();
        }
        catch (InvalidDataException)
        {
            // The runtime can reject the entry while opening, decompressing or checking its checksum.
            return null;
        }
    }

    internal static uint Crc32(ReadOnlySpan<byte> bytes) =>
        ArmCrc32.Arm64.IsSupported ? Crc32Arm64(bytes) : Crc32SlicingByEight(bytes);

    private static uint Crc32Arm64(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        int offset = 0;
        for (; offset <= bytes.Length - sizeof(ulong); offset += sizeof(ulong))
        {
            crc = ArmCrc32.Arm64.ComputeCrc32(crc, BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]));
        }

        for (; offset < bytes.Length; offset++)
        {
            crc = ArmCrc32.ComputeCrc32(crc, bytes[offset]);
        }

        return ~crc;
    }

    private static uint Crc32SlicingByEight(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        int offset = 0;
        for (; offset <= bytes.Length - sizeof(ulong); offset += sizeof(ulong))
        {
            // Each slice advances its byte's contribution through the bytes that follow it in the word.
            ulong word = BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]) ^ crc;
            crc = CrcTable[7 * CrcTableWidth + (byte)word]
                ^ CrcTable[6 * CrcTableWidth + (byte)(word >> 8)]
                ^ CrcTable[5 * CrcTableWidth + (byte)(word >> 16)]
                ^ CrcTable[4 * CrcTableWidth + (byte)(word >> 24)]
                ^ CrcTable[3 * CrcTableWidth + (byte)(word >> 32)]
                ^ CrcTable[2 * CrcTableWidth + (byte)(word >> 40)]
                ^ CrcTable[CrcTableWidth + (byte)(word >> 48)]
                ^ CrcTable[(byte)(word >> 56)];
        }

        for (; offset < bytes.Length; offset++)
        {
            crc = (crc >> 8) ^ CrcTable[(crc ^ bytes[offset]) & 0xff];
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        const uint reflectedPolynomial = 0xedb88320; // ZIP CRC-32 (IEEE).
        var table = new uint[sizeof(ulong) * CrcTableWidth];
        for (uint index = 0; index < CrcTableWidth; index++)
        {
            uint crc = index;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : reflectedPolynomial);
            }

            table[index] = crc;
        }

        for (int index = CrcTableWidth; index < table.Length; index++)
        {
            uint previous = table[index - CrcTableWidth];
            table[index] = (previous >> 8) ^ table[previous & 0xff];
        }

        return table;
    }
}
