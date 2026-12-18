// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal const UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// Opens a directory without following links and requires it to be private to this user. With <paramref name="tighten"/>, a
    /// directory this user owns with a wider mode is restricted to 0700 through the descriptor that verified its owner.
    /// </summary>
    internal static OpenedDirectory OpenPrivateDirectory(string path, bool create = false, bool tighten = false)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool windows = OperatingSystem.IsWindows();
        // Unix bind uses the literal address. Refuse paths whose kernel traversal could differ
        // from the directory walk, for example when a ".." would traverse out of a symlink target.
        if (!windows && full != Path.TrimEndingDirectorySeparator(path))
            throw new IOException("the daemon launch directory path is not absolute and normalized.");
        if (create) CreatePrivateDirectory(full, windows);
        OpenedDirectory directory = OpenUnredirectedRoot(full, windowsRelativeEntries: windows);
        try
        {
            directory.RequirePrivateUnixDirectory(tighten);
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private static void CreatePrivateDirectory(string path, bool windows)
    {
        try
        {
            using OpenedDirectory existing = OpenUnredirectedRoot(path, windowsRelativeEntries: windows);
        }
        catch (Exception error) when ((error is FileNotFoundException or DirectoryNotFoundException)
            && Path.GetDirectoryName(path) is { } parent)
        {
            CreatePrivateDirectory(parent, windows);
            using OpenedDirectory directory = OpenUnredirectedRoot(parent, windowsRelativeEntries: windows);
            using OpenedDirectory created = directory.OpenOrCreateDirectory(Path.GetFileName(path), PrivateDirectoryMode);
        }
    }

    internal const int SocketMode = 0xc000;

    // Change time distinguishes a newly created socket even if the filesystem reuses its inode.
    internal readonly record struct SocketIdentity(ulong Device, ulong Inode, long ChangedSeconds, long ChangedNanoseconds);

    internal sealed partial class OpenedDirectory
    {
        /// <summary>
        /// Requires a directory reached without links, owned by this user, with mode 0700 and, on macOS, no extended access control
        /// list. With <paramref name="tighten"/>, a directory this user owns with another mode is restricted to 0700 through the
        /// descriptor that verified its owner; no path is resolved again for that change.
        /// </summary>
        internal void RequirePrivateUnixDirectory(bool tighten = false)
        {
            if (OperatingSystem.IsWindows()) return;

            byte[] stat = ReadPrivateDirectoryStatus();
            int ownerOffset = OperatingSystem.IsMacOS() ? 16
                : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 24 : 28;
            Entry entry = Stat(stat);
            if (entry.Type != DirectoryMode || BitConverter.ToUInt32(stat, ownerOffset) != geteuid())
                throw new IOException("the daemon launch directory is not owned by the current user with mode 0700.");
            if ((entry.Mode & 0xfff) == (int)PrivateDirectoryMode) return;
            if (!tighten) throw new IOException("the daemon launch directory is not owned by the current user with mode 0700.");

            if (fchmod(DirectoryHandle, (int)PrivateDirectoryMode) != 0)
                throw NativeFailure("the daemon launch directory could not be restricted to mode 0700.");
            if ((Stat(ReadPrivateDirectoryStatus()).Mode & 0xfff) != (int)PrivateDirectoryMode)
                throw new IOException("the daemon launch directory is not owned by the current user with mode 0700.");
        }

        private byte[] ReadPrivateDirectoryStatus()
        {
            byte[] stat = new byte[256];
            int result = OperatingSystem.IsMacOS() ? StatMacPrivateDirectory(stat) : fstat(DirectoryHandle, stat);
            if (result != 0) throw NativeFailure("the daemon launch directory could not be verified.");
            return stat;
        }

        private int StatMacPrivateDirectory(byte[] stat)
        {
            const int aclProperty = 5; // FILESEC_ACL
            nint security = filesec_init();
            if (security == 0) throw NativeFailure("the daemon launch directory permissions could not be read.");
            try
            {
                int result = MacIntel ? FstatxMac(DirectoryHandle, stat, security) : fstatx_np(DirectoryHandle, stat, security);
                if (result != 0) throw NativeFailure("the daemon launch directory permissions could not be read.");
                if (filesec_query_property(security, aclProperty, out int hasAcl) != 0)
                    throw NativeFailure("the daemon launch directory's extended permissions could not be verified.");
                if (hasAcl != 0)
                    throw new IOException("the daemon launch directory has an extended access control list.");
                return result;
            }
            finally
            {
                filesec_free(security);
            }
        }

        internal SocketIdentity? ReadSocketIdentity(string leaf)
        {
            const int socketMode = 0xc000;
            byte[] stat = new byte[256];
            const int noEntry = 2;
            int flags = OperatingSystem.IsMacOS() ? 0x20 : 0x100; // AT_SYMLINK_NOFOLLOW
            int result = MacIntel ? FstatAtMac(Descriptor, leaf, stat, flags) : fstatat(Descriptor, leaf, stat, flags);
            if (result != 0)
            {
                if (Marshal.GetLastPInvokeError() == noEntry) return null;
                throw NativeFailure("the launch entry could not be classified without following links.");
            }

            if (Stat(stat).Type != socketMode) throw new IOException("the launch entry is not a Unix socket.");

            bool mac = OperatingSystem.IsMacOS();
            ulong device = mac ? BitConverter.ToUInt32(stat, 0) : BitConverter.ToUInt64(stat, 0);
            ulong inode = BitConverter.ToUInt64(stat, 8);
            int changedOffset = mac ? 64 : 104;
            return new SocketIdentity(device, inode, BitConverter.ToInt64(stat, changedOffset),
                BitConverter.ToInt64(stat, changedOffset + sizeof(long)));
        }

        internal void RemoveSocket(string leaf, SocketIdentity? expected)
        {
            SocketIdentity? actual = ReadSocketIdentity(leaf);
            if (actual is null) return;
            if (expected is null || actual != expected)
                throw new IOException("the Unix socket's identity does not match the launch's bound socket.");

            if (unlinkat(Descriptor, leaf, 0) != 0 && Marshal.GetLastPInvokeError() != 2) // ENOENT
                throw NativeFailure("the verified launch socket could not be removed.");
        }

        /// <summary>The file type bits of an entry, read without following a link at that name; null when the name is unused.</summary>
        internal int? EntryType(string leaf)
        {
            byte[] stat = new byte[256];
            int flags = OperatingSystem.IsMacOS() ? 0x20 : 0x100; // AT_SYMLINK_NOFOLLOW
            int result = MacIntel ? FstatAtMac(Descriptor, leaf, stat, flags) : fstatat(Descriptor, leaf, stat, flags);
            if (result == 0) return Stat(stat).Type;
            if (Marshal.GetLastPInvokeError() == 2) return null; // ENOENT
            throw NativeFailure("the entry could not be classified without following links.");
        }

        /// <summary>Restricts the mode of an entry without following a link at its name. False when the platform cannot.</summary>
        internal bool TrySetEntryMode(string leaf, UnixFileMode mode)
        {
            int flags = OperatingSystem.IsMacOS() ? 0x20 : 0x100; // AT_SYMLINK_NOFOLLOW
            return fchmodat(Descriptor, leaf, (int)mode, flags) == 0;
        }

        /// <summary>Atomically gives an entry a second name's place only while that name is unused. False when the name is taken.</summary>
        internal bool TryRenameExclusive(string leaf, string newLeaf)
        {
            int result = OperatingSystem.IsMacOS()
                ? renameatx_np(Descriptor, leaf, Descriptor, newLeaf, 4) // RENAME_EXCL
                : renameat2(Descriptor, leaf, Descriptor, newLeaf, 1); // RENAME_NOREPLACE
            if (result == 0) return true;
            if (Marshal.GetLastPInvokeError() == 17) return false; // EEXIST
            throw NativeFailure("the entry could not be renamed without replacing another.");
        }

        /// <summary>
        /// Atomically exchanges the entries at two names of this directory; neither entry is removed. False when the filesystem
        /// offers no atomic exchange.
        /// </summary>
        internal bool TryExchange(string leaf, string otherLeaf)
        {
            int result = OperatingSystem.IsMacOS()
                ? renameatx_np(Descriptor, leaf, Descriptor, otherLeaf, 2) // RENAME_SWAP
                : renameat2(Descriptor, leaf, Descriptor, otherLeaf, 2); // RENAME_EXCHANGE
            if (result == 0) return true;
            int error = Marshal.GetLastPInvokeError();
            if (error == 22 || error == (OperatingSystem.IsMacOS() ? 45 : 95)) return false; // EINVAL, ENOTSUP
            throw NativeFailure("the entries could not be exchanged atomically.");
        }
    }

    [DllImport("libc", SetLastError = true)] private static extern nint filesec_init();
    [DllImport("libc")] private static extern void filesec_free(nint security);
    [DllImport("libc", SetLastError = true)] private static extern int filesec_query_property(nint security, int property, out int present);
    [DllImport("libc", SetLastError = true)] private static extern int fstatx_np(
        SafeFileHandle file, [Out] byte[] stat, nint security);
    [DllImport("libc", EntryPoint = "fstatx_np$INODE64", SetLastError = true)] private static extern int FstatxMac(
        SafeFileHandle file, [Out] byte[] stat, nint security);

    [DllImport("libc")]
    private static extern uint geteuid();

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Explicit UTF-8 Unix paths.
    [DllImport("libc", SetLastError = true)]
    private static extern int fchmodat(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int mode, int flags);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
}
