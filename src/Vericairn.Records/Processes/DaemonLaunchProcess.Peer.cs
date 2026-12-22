// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

/// <summary>A local stream whose operating-system peer is not the launched daemon.</summary>
internal sealed class LocalPeerException(string message) : IOException(message)
{
    /// <summary>The peer refusal anywhere in an exception's chain of causes.</summary>
    internal static LocalPeerException? Find(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is LocalPeerException refusal) return refusal;
        }

        return null;
    }
}

internal sealed partial class DaemonLaunchProcess
{
    /// <summary>
    /// Refuses a connected Unix stream unless the kernel names the launched process as its peer while this reference still holds
    /// that process. Linux reports the process that created the listener (SO_PEERCRED) and, from Linux 6.5, a descriptor for
    /// that process (SO_PEERPIDFD), which must still be live. macOS reports the last process to use the peer socket
    /// (LOCAL_PEERPID); <see cref="WatchPeer"/> asks again once the peer has sent data.
    /// </summary>
    internal void RequirePeer(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (OperatingSystem.IsLinux())
        {
            Span<byte> credentials = stackalloc byte[12]; // struct ucred: pid, uid, gid
            RequirePeer(ReadOption(socket, SocketLevel, PeerCredentials, credentials) >= sizeof(int)
                ? BitConverter.ToInt32(credentials) : 0);
            RequireLiveLinuxPeer(socket);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Span<byte> pid = stackalloc byte[sizeof(int)];
            RequirePeer(ReadOption(socket, LocalLevel, LocalPeerProcess, pid) == sizeof(int) ? BitConverter.ToInt32(pid) : 0);
            return;
        }

        throw new LocalPeerException("This platform cannot identify the process at the other end of a local socket.");
    }

    /// <summary>Refuses a connected named pipe unless Windows names the launched process as the creator of its server end.</summary>
    internal void RequirePeer(PipeStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        if (!OperatingSystem.IsWindows())
            throw new LocalPeerException("This platform cannot identify the process at the other end of a named pipe.");
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server))
            throw new LocalPeerException($"Windows could not identify the process serving the launch pipe: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
        RequirePeer(unchecked((int)server));
    }

    /// <summary>On macOS, checks the peer again after the first bytes it sends, when the kernel names the process that sent them.</summary>
    internal Stream WatchPeer(Socket socket, Stream stream) =>
        OperatingSystem.IsMacOS() ? new PeerCheckedStream(this, socket, stream) : stream;

    private void RequirePeer(int peer)
    {
        if (peer != receipt.ProcessId)
        {
            throw new LocalPeerException(peer > 0
                ? $"Process {peer}, not launched daemon {receipt.ProcessId}, answered the launch's private address"
                : $"The operating system did not identify launched daemon {receipt.ProcessId} as the process answering the launch's private address");
        }

        if (!IsAlive)
            throw new LocalPeerException($"Launched daemon {receipt.ProcessId} is no longer the process this launch recorded");
    }

    private static void RequireLiveLinuxPeer(Socket socket)
    {
        // SO_PEERCRED names the listener's creator by number. Where the kernel offers a descriptor for that process, require it to
        // be live, so a number reused by the launched daemon cannot vouch for a listener whose creator has exited.
        Span<byte> descriptor = stackalloc byte[sizeof(int)];
        int length;
        try { length = socket.GetRawSocketOption(SocketLevel, PeerProcessDescriptor, descriptor); }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ProtocolOption)
        {
            return; // Linux before 6.5: the process number is the evidence available.
        }
        catch (SocketException exception)
        {
            throw new LocalPeerException($"The process that created the listener at the launch's private address could not be held: {exception.Message}");
        }

        if (length != sizeof(int))
            throw new LocalPeerException("The kernel returned no descriptor for the process answering the launch's private address");

        using var peer = new SafeFileHandle(BitConverter.ToInt32(descriptor), ownsHandle: true);
        int result = UseLinuxSystemCalls
            ? (int)SignalPidSystemCall(424, (int)peer.DangerousGetHandle(), 0, 0, 0)
            : SendSignalToPidFileDescriptor(peer, 0, 0, 0);
        if (result != 0)
            throw new LocalPeerException("The process that created the listener at the launch's private address has exited");
    }

    private static int ReadOption(Socket socket, int level, int name, Span<byte> value)
    {
        try { return socket.GetRawSocketOption(level, name, value); }
        catch (SocketException exception)
        {
            throw new LocalPeerException($"The operating system could not identify the process answering the launch's private address: {exception.Message}");
        }
    }

    // Linux: SOL_SOCKET with SO_PEERCRED and SO_PEERPIDFD. macOS: SOL_LOCAL with LOCAL_PEERPID.
    private const int SocketLevel = 1, PeerCredentials = 17, PeerProcessDescriptor = 77;
    private const int LocalLevel = 0, LocalPeerProcess = 2;

    // Read-only consumers of the stream see every byte; the peer is checked again before the first bytes are returned.
    private sealed class PeerCheckedStream(DaemonLaunchProcess launch, Socket socket, Stream inner) : Stream
    {
        private volatile bool checkedAfterData;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanTimeout => inner.CanTimeout;
        public override int ReadTimeout { get => inner.ReadTimeout; set => inner.ReadTimeout = value; }
        public override int WriteTimeout { get => inner.WriteTimeout; set => inner.WriteTimeout = value; }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Checked(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Checked(inner.Read(buffer));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Checked(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Checked(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        private int Checked(int read)
        {
            if (read > 0 && !checkedAfterData)
            {
                launch.RequirePeer(socket);
                checkedAfterData = true;
            }

            return read;
        }
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
#pragma warning restore SYSLIB1054
}
