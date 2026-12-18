// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>The kept-hook environment, arguments, and ref bytes on the shim's private input pipe.</summary>
internal sealed class GitPushGuardInput(string shim, string remoteAddress, GitPushGuardInput.NativeInput native, MemoryStream refs) : IDisposable
{
    internal const string WindowsArgumentExpansion = "windows-argument-expansion";
    private static readonly byte[] WindowsArgumentExpansionBytes = Encoding.ASCII.GetBytes(WindowsArgumentExpansion);
    private const int MaxFieldBytes = 128 * 1024;
    private const int MaxEnvironmentBytes = 4 * 1024 * 1024;
    // Four UTF-8 bytes per character, plus the control fields, for the maximum accepted ref input.
    private const int MaxBytes = (4096 + 1) * 4096 * 4 + 4 * MaxFieldBytes + MaxEnvironmentBytes + 1;

    internal string Shim { get; } = shim;
    internal string RemoteAddress { get; } = remoteAddress;
    internal Stream Refs { get; } = refs;
    internal NativeInput Native { get; } = native;

    internal abstract record NativeInput;
    internal sealed record UnixInput(byte[] Environment, byte[][] Arguments) : NativeInput;
    internal sealed record WindowsInput(string Shell, string EnvironmentBlock, string RemoteName,
        string? UnderscoreEntry) : NativeInput;

    internal static GitPushGuardInput Read(Stream source, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        byte[] block = new byte[8192];
        int count;
        while ((count = source.ReadAsync(block.AsMemory(), token).AsTask().GetAwaiter().GetResult()) != 0)
        {
            if (buffer.Length + count > MaxBytes) throw InvalidInput();
            buffer.Write(block, 0, count);
        }

        ReadOnlySpan<byte> data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (data.IsEmpty || data[^1] != 0) throw InvalidInput();
        data = data[..^1];
        var utf8 = new UTF8Encoding(false, true);
        int snapshotStart = data.Length;
        Dictionary<string, string>? windowsEntries = OperatingSystem.IsWindows()
            ? new(StringComparer.Ordinal) : null;
        ReadOnlySpan<byte> entry;
        while (!(entry = Field(ref data, MaxEnvironmentBytes)).IsEmpty)
        {
            if (snapshotStart - data.Length > MaxEnvironmentBytes) throw InvalidInput();
            if (windowsEntries is null) continue;
            string text = Decode(entry, utf8);
            int equals = text.IndexOf('=', text[0] == '=' ? 1 : 0);
            if (equals <= 0) throw InvalidInput();
            string entryName = text[..equals];
            if (!windowsEntries.TryAdd(entryName, text)) throw InvalidInput();
        }

        Span<byte> snapshot = buffer.GetBuffer().AsSpan(0, snapshotStart - data.Length);
        if (data.SequenceEqual(WindowsArgumentExpansionBytes))
        {
            snapshot.Clear();
            throw new GuardRefusedException("guard.unavailable",
                "Git for Windows' shell supplied more than two pre-push arguments. Rename the remote or set MSYS=noglob, then retry the push.");
        }

        string shim = Decode(Field(ref data, MaxFieldBytes), utf8);
        string shell = Decode(Field(ref data, MaxFieldBytes), utf8);
        ReadOnlySpan<byte> remote = Field(ref data, MaxFieldBytes);
        ReadOnlySpan<byte> addressBytes = Field(ref data, MaxFieldBytes);
        string address = Decode(addressBytes, utf8);
        if (shim.Length == 0 || OperatingSystem.IsWindows() != (shell.Length != 0) || address.Length == 0)
            throw InvalidInput();

        // The destination must be understood by the guard. The Unix hook receives the original
        // argument bytes, including remote names that have no Unicode representation.
        string name = Decode(remote, windowsEntries is null ? Encoding.UTF8 : utf8);
        if (string.IsNullOrWhiteSpace(name)) throw InvalidInput();

        NativeInput native;
        if (windowsEntries is null)
            native = new UnixInput(snapshot[..^1].ToArray(), [remote.ToArray(), addressBytes.ToArray()]);
        else
        {
            // CreateProcessW takes a list of strings. Sort for Win32 without folding either
            // the names or the values through ProcessStartInfo.Environment's dictionary.
            string nativeBlock = string.Join('\0', windowsEntries.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .Select(e => e.Value)) + "\0\0";
            native = new WindowsInput(shell, nativeBlock, name, windowsEntries.GetValueOrDefault("_"));
        }

        snapshot.Clear();
        int offset = (int)buffer.Length - 1 - data.Length;
        var refs = new MemoryStream(buffer.GetBuffer(), offset, data.Length, writable: false);
        return new(shim, address, native, refs);
    }

    private static ReadOnlySpan<byte> Field(scoped ref ReadOnlySpan<byte> data, int limit)
    {
        int end = data.IndexOf((byte)0);
        if (end < 0 || end > limit) throw InvalidInput();
        ReadOnlySpan<byte> field = data[..end];
        data = data[(end + 1)..];
        return field;
    }

    private static string Decode(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        try { return encoding.GetString(bytes); }
        catch (DecoderFallbackException) { throw InvalidInput(); }
    }

    private static ProviderRefusedException InvalidInput() =>
        new("The saved hook did not receive complete arguments and ref input from the installed shim. Run vericairn doctor --repair-guard.");

    internal void Rewind() => Refs.Position = 0;

    public void Dispose()
    {
        if (Native is UnixInput unix) unix.Environment.AsSpan().Clear();
        Refs.Dispose();
    }
}
