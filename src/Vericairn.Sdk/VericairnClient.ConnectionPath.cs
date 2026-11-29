// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics.CodeAnalysis;

namespace Vericairn.Sdk;

/// <summary>The direct or relayed path most recently used by a paired client.</summary>
public interface IPairedConnectionPath
{
    /// <summary>Direct or relayed, or null before the client has tried a path.</summary>
    string? ConnectionPath { get; }

    /// <summary>Raised on the connection's thread when its path changes.</summary>
    event EventHandler? ConnectionPathChanged;
}

public sealed partial class VericairnClient
{
    private string? connectionPath;

    /// <inheritdoc />
    public string? ConnectionPath => Volatile.Read(ref connectionPath);

    /// <inheritdoc />
    public event EventHandler? ConnectionPathChanged;

    internal Stream TrackConnectionPath(Stream stream, string path) =>
        new ConnectionPathStream(stream, () => ObserveConnectionPath(path));

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "An observer cannot affect the result of a request that may already have been sent.")]
    private void ObserveConnectionPath(string path)
    {
        if (Interlocked.Exchange(ref connectionPath, path) == path || ConnectionPathChanged is not { } changed) return;

        foreach (EventHandler observer in changed.GetInvocationList())
        {
            try { observer(this, EventArgs.Empty); }
            catch (Exception) { /* A path notification cannot alter a request's outcome. */ }
        }
    }

    // Tag writes on each authenticated stream, including requests that reuse a pooled stream.
    private sealed class ConnectionPathStream(Stream inner, Action observe) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => inner.CanSeek;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            if (!buffer.IsEmpty) observe();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (!buffer.IsEmpty) observe();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
