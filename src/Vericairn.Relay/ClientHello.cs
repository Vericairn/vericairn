// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Text;

namespace Vericairn.Relay;

/// <summary>Extracts the server name from the initial TLS ClientHello and retains the wire bytes unchanged.</summary>
internal sealed record ClientHello(string ServerName, ReadOnlyMemory<byte> Prefix)
{
    private const int RecordLimit = 16 * 1024;
    private const int PrefixLimit = 64 * 1024;

    internal static async Task<ClientHello?> ReadAsync(Stream client, CancellationToken cancellationToken)
    {
        using var prefix = new MemoryStream();
        using var handshake = new MemoryStream();
        var header = new byte[5];
        int helloLength = 0;
        while (prefix.Length <= PrefixLimit - header.Length)
        {
            await client.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(3));
            if (header[0] != 22 || header[1] != 3 || header[2] is < 1 or > 3 || length is 0 or > RecordLimit
                || prefix.Length + header.Length + length > PrefixLimit)
            {
                return null;
            }

            long offset = prefix.Position + header.Length;
            prefix.Write(header);
            prefix.SetLength(offset + length);
            Memory<byte> record = prefix.GetBuffer().AsMemory((int)offset, length);
            await client.ReadExactlyAsync(record, cancellationToken).ConfigureAwait(false);
            prefix.Position = prefix.Length;
            handshake.Write(record.Span);

            if (handshake.Length >= 4 && helloLength == 0)
            {
                byte[] bytes = handshake.GetBuffer();
                helloLength = 4 + (bytes[1] << 16) + (bytes[2] << 8) + bytes[3];
                if (bytes[0] != 1 || helloLength is <= 4 or > PrefixLimit)
                {
                    return null;
                }
            }

            if (helloLength > 0 && handshake.Length >= helloLength)
            {
                string? name = ServerNameFrom(handshake.GetBuffer().AsSpan(4, helloLength - 4));
                return name is null ? null : new ClientHello(name, prefix.GetBuffer().AsMemory(0, (int)prefix.Length));
            }
        }

        return null;
    }

    private static string? ServerNameFrom(ReadOnlySpan<byte> hello)
    {
        // Skip the version, random, session ID, cipher suites and compression methods.
        if (!Take(ref hello, 34, out _) || !Vector(ref hello, 1, out _) || !Vector(ref hello, 2, out _)
            || !Vector(ref hello, 1, out _) || !Vector(ref hello, 2, out ReadOnlySpan<byte> extensions) || !hello.IsEmpty)
        {
            return null;
        }

        string? name = null;
        while (!extensions.IsEmpty)
        {
            if (!Take(ref extensions, 2, out ReadOnlySpan<byte> kind)
                || !Vector(ref extensions, 2, out ReadOnlySpan<byte> content))
            {
                return null;
            }

            if (BinaryPrimitives.ReadUInt16BigEndian(kind) == 0)
            {
                if (name is not null || !Vector(ref content, 2, out ReadOnlySpan<byte> names) || !content.IsEmpty
                    || !Take(ref names, 1, out ReadOnlySpan<byte> type) || type[0] != 0
                    || !Vector(ref names, 2, out ReadOnlySpan<byte> hostname) || !names.IsEmpty
                    || hostname.Length is < 1 or > 253)
                {
                    return null;
                }

                // Every assigned name is ASCII and the route lookup matches the entire name.
                name = Encoding.ASCII.GetString(hostname);
            }
        }

        return name;
    }

    private static bool Vector(ref ReadOnlySpan<byte> source, int width, out ReadOnlySpan<byte> bytes)
    {
        if (!Take(ref source, width, out ReadOnlySpan<byte> size))
        {
            bytes = default;
            return false;
        }

        int length = width == 1 ? size[0] : BinaryPrimitives.ReadUInt16BigEndian(size);
        return Take(ref source, length, out bytes);
    }

    private static bool Take(ref ReadOnlySpan<byte> source, int length, out ReadOnlySpan<byte> bytes)
    {
        if (source.Length < length)
        {
            bytes = default;
            return false;
        }

        bytes = source[..length];
        source = source[length..];
        return true;
    }
}
