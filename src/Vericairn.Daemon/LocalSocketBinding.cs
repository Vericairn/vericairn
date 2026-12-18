// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Vericairn.Records.Processes;

namespace Vericairn.Daemon;

/// <summary>
/// Binds the daemon's Unix listeners without removing any directory entry. Neither macOS nor Linux can remove a name only while it
/// still holds the object that was checked, so nothing here deletes. A listener is bound at a fresh private name beside its address
/// and given the address by an exclusive rename. Where the ordinary address holds a socket that refuses connections (an earlier
/// daemon's socket, which no daemon removes at stop), an atomic exchange moves that socket aside to the fresh name and leaves it
/// there; the exchange is undone unless what moved aside is a socket that refuses connections. Anything else at an address is refused
/// and left in place, and every entry left in place is named in the diagnostic log.
/// </summary>
internal static class LocalSocketBinding
{
    private const int Attempts = 3;
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// Binds a listener for <paramref name="address"/>. With <paramref name="moveStaleAside"/>, a stale socket at the address is moved
    /// aside; otherwise any entry at the address refuses the bind. The returned socket is bound and not yet listening.
    /// </summary>
    internal static Socket Bind(string address, bool moveStaleAside, Action<string>? log)
    {
        if (!Path.IsPathFullyQualified(address) || Path.GetFullPath(address) != address || address.Contains('\0'))
            throw new IOException($"The local socket address {address} is not an absolute, normalized path.");

        string directoryPath = Path.GetDirectoryName(address)!;
        string leaf = Path.GetFileName(address);
        using RegularFileHandle.OpenedDirectory directory = RegularFileHandle.OpenUnredirectedRoot(directoryPath);
        // 15 random bytes give 20 characters: the fresh path is never longer than the ordinary or launch socket path.
        string fresh = "." + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(15));
        string freshPath = Path.Combine(directoryPath, fresh);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        bool bound = false;
        try
        {
            // Linux gives a new socket entry the mode of the unbound socket, so restricting the socket first touches no name.
            if (OperatingSystem.IsLinux() && fchmod(socket.SafeHandle, (int)OwnerReadWrite) != 0)
                throw new IOException($"The local socket could not be restricted to its owner (errno {Marshal.GetLastPInvokeError()}).");
            socket.Bind(new HeldEndPoint(new UnixDomainSocketEndPoint(freshPath), address));
            bound = true;
            // macOS ignores the socket's own mode, so the fresh private name is restricted without following a link there.
            if (OperatingSystem.IsMacOS() && !directory.TrySetEntryMode(fresh, OwnerReadWrite))
                throw new IOException($"The local socket {freshPath} could not be restricted to its owner (errno {Marshal.GetLastPInvokeError()}).");
            Place(directory, fresh, freshPath, leaf, address, moveStaleAside, log);
            return socket;
        }
        catch (Exception exception) when (exception is IOException or SocketException or UnauthorizedAccessException)
        {
            socket.Dispose();
            string unused = bound
                ? $" This daemon's unused socket {freshPath} was left in place: no operation on this platform removes exactly the socket it bound."
                : string.Empty;
            log?.Invoke(exception.Message + unused);
            throw new IOException(exception.Message + unused, exception);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static void Place(RegularFileHandle.OpenedDirectory directory, string fresh, string freshPath, string leaf, string address,
        bool moveStaleAside, Action<string>? log)
    {
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            if (directory.TryRenameExclusive(fresh, leaf)) return;

            int? held = directory.EntryType(leaf);
            if (held is null) continue; // The address was freed after the exclusive rename found it taken.
            if (!moveStaleAside) throw Refused(address, "another entry already holds this launch's private address");
            if (held != RegularFileHandle.SocketMode) throw Refused(address, $"it holds {Describe(held.Value)}, not a socket");

            Probe probe = ProbeListener(address);
            if (probe == Probe.Gone) continue;
            if (probe == Probe.Listening) throw Refused(address, "a process accepts connections on the socket there");
            if (!directory.TryExchange(fresh, leaf))
                throw Refused(address, "this filesystem cannot exchange two entries atomically, so the stale socket there cannot be moved aside");

            // The exchange moved whatever held the address at that instant. Keep it only if that is a socket refusing connections.
            if (directory.EntryType(fresh) == RegularFileHandle.SocketMode && ProbeListener(freshPath) == Probe.Refused)
            {
                log?.Invoke($"Moved the stale socket that held {address} aside to {freshPath} and left it there: no operation on this platform removes exactly a socket that was checked.");
                return;
            }

            if (!directory.TryExchange(fresh, leaf))
                throw new IOException($"The entry that held {address} changed while it was moved aside to {freshPath} and could not be moved back. Both entries were left in place.");
            throw Refused(address, "the entry there changed while it was moved aside, so it was moved back");
        }

        throw Refused(address, "the entry there kept changing");
    }

    private static IOException Refused(string address, string reason) =>
        new($"Did not take the local socket address {address}: {reason}. The entry there was left in place; remove it, or stop the process that serves it, and start the daemon again.");

    private static string Describe(int type) => type switch
    {
        RegularFileHandle.RegularMode => "a regular file",
        RegularFileHandle.DirectoryMode => "a directory",
        RegularFileHandle.SymbolicLinkMode => "a symbolic link",
        _ => "an entry of another kind",
    };

    private enum Probe { Refused, Listening, Gone }

    // A stale socket refuses a connection at once. A queue that is full, or any other answer, counts as a listener.
    private static Probe ProbeListener(string path)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { Blocking = false };
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
            return Probe.Listening;
        }
        catch (SocketException exception)
        {
            return exception.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => Probe.Refused,
                SocketError.AddressNotAvailable => Probe.Gone,
                _ => Probe.Listening,
            };
        }
    }

    // Socket.Dispose unlinks the path a UnixDomainSocketEndPoint bound, whatever entry holds that name by then. Binding through this
    // wrapper keeps every path out of that cleanup. The socket reports the address it was moved to as its local endpoint.
    private sealed class HeldEndPoint(UnixDomainSocketEndPoint bound, string address) : EndPoint
    {
        public override AddressFamily AddressFamily => bound.AddressFamily;

        public override SocketAddress Serialize() => bound.Serialize();

        public override EndPoint Create(SocketAddress socketAddress)
        {
            EndPoint created = bound.Create(socketAddress);
            return created.ToString() == bound.ToString() ? new UnixDomainSocketEndPoint(address) : created;
        }

        public override string ToString() => address;
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", SetLastError = true)]
    private static extern int fchmod(SafeSocketHandle socket, int mode);
#pragma warning restore SYSLIB1054
}
