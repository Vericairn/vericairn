// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>The kept-hook environment, arguments, and ref bytes on the shim's private input pipe.</summary>
internal sealed class GitPushGuardInput(string shim, string? windowsShell, string remoteName, string remoteAddress,
    Dictionary<string, string?> environment, MemoryStream refs) : IDisposable
{
    private const int MaxFieldBytes = 128 * 1024;
    private const int MaxEnvironmentBytes = 4 * 1024 * 1024;
    // Four UTF-8 bytes per character, plus the control fields, for the maximum accepted ref input.
    private const int MaxBytes = (4096 + 1) * 4096 * 4 + 4 * MaxFieldBytes + MaxEnvironmentBytes + 1;

    internal string Shim { get; } = shim;
    internal string? WindowsShell { get; } = windowsShell;
    internal string RemoteName { get; } = remoteName;
    internal string RemoteAddress { get; } = remoteAddress;
    internal Stream Refs { get; } = refs;
    internal IReadOnlyDictionary<string, string?> Environment => environment;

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
        var environment = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        for (string entry = Field(ref data, utf8); entry.Length != 0; entry = Field(ref data, utf8))
        {
            if (snapshotStart - data.Length > MaxEnvironmentBytes) throw InvalidInput();
            int equals = entry.IndexOf('=');
            if (equals <= 0 || !environment.TryAdd(entry[..equals], entry[(equals + 1)..])) throw InvalidInput();
        }
        buffer.GetBuffer().AsSpan(0, snapshotStart - data.Length).Clear();
        string shim = Field(ref data, utf8);
        string shell = Field(ref data, utf8);
        string remote = Field(ref data, utf8);
        string address = Field(ref data, utf8);
        if (shim.Length == 0 || OperatingSystem.IsWindows() != (shell.Length != 0)
            || string.IsNullOrWhiteSpace(remote) || address.Length == 0) throw InvalidInput();
        int offset = (int)buffer.Length - 1 - data.Length;
        var refs = new MemoryStream(buffer.GetBuffer(), offset, data.Length, writable: false);
        return new(shim, shell.Length == 0 ? null : shell, remote, address, environment, refs);
    }

    private static string Field(ref ReadOnlySpan<byte> data, Encoding encoding)
    {
        int end = data.IndexOf((byte)0);
        if (end < 0 || end > MaxFieldBytes) throw InvalidInput();
        string result;
        try { result = encoding.GetString(data[..end]); }
        catch (DecoderFallbackException) { throw InvalidInput(); }
        data = data[(end + 1)..];
        return result;
    }

    private static ProviderRefusedException InvalidInput() =>
        new("The saved hook did not receive complete arguments and ref input from the installed shim. Run vericairn doctor --repair-guard.");

    internal void Rewind() => Refs.Position = 0;

    public void Dispose()
    {
        environment.Clear();
        Refs.Dispose();
    }
}
