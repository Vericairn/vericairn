// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Compression;

namespace Vericairn.Runtime.Portability;

internal static class ExportZip
{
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

    internal static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in bytes)
        {
            crc = (crc >> 8) ^ CrcTable[(crc ^ value) & 0xff];
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        const uint reflectedPolynomial = 0xedb88320; // ZIP CRC-32 (IEEE).
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint crc = index;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : reflectedPolynomial);
            }

            table[index] = crc;
        }

        return table;
    }
}
