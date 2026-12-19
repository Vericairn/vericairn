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
    /// Opens a directory without following a link at its own name and requires it to be private to this user. The path above it is
    /// resolved once, as the system resolves it, so a Vericairn home reached through a link works as it does for the rest of the
    /// runtime; the walk from the resolved path follows no link, and the private check applies to the directory it reaches.
    /// </summary>
    internal static OpenedDirectory OpenPrivateDirectory(string path, bool create = false)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool windows = OperatingSystem.IsWindows();
        // Unix bind uses the literal address. Refuse paths whose kernel traversal could differ
        // from the directory walk, for example when a ".." would traverse out of a symlink target.
        if (!windows && full != Path.TrimEndingDirectorySeparator(path))
            throw new IOException("the daemon launch directory path is not absolute and normalized.");
        full = ResolveAncestry(full);
        if (create) CreatePrivateDirectory(full, windows);
        OpenedDirectory directory = OpenUnredirectedRoot(full, windowsRelativeEntries: windows);
        try
        {
            directory.RequirePrivateUnixDirectory();
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    // Resolves the deepest existing ancestor of the directory through any link and keeps the names below it as given. The
    // directory's own name is never resolved, so the walk that follows still refuses a link there. Where the system cannot name
    // the resolved path, the path is kept and the walk refuses any link along it.
    private static string ResolveAncestry(string full)
    {
        string? existing = Path.GetDirectoryName(full);
        if (existing is null) return full;
        var pending = new Stack<string>();
        pending.Push(Path.GetFileName(full));
        while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } above)
        {
            pending.Push(Path.GetFileName(existing));
            existing = above;
        }

        string? physical;
        try
        {
            using OpenedDirectory resolved = OpenRoot(existing);
            physical = resolved.PhysicalPath();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            physical = null;
        }

        string path = physical switch
        {
            null => existing,
            _ when physical.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) => @"\\" + physical[8..],
            _ when physical.StartsWith(@"\\?\", StringComparison.Ordinal) => physical[4..],
            _ => physical,
        };
        while (pending.Count > 0) path = Path.Combine(path, pending.Pop());
        return path;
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

    internal sealed partial class OpenedDirectory
    {
        /// <summary>
        /// Requires a directory reached without links, owned by this user, with mode 0700 and, on macOS, no extended access control
        /// list.
        /// </summary>
        internal void RequirePrivateUnixDirectory()
        {
            if (OperatingSystem.IsWindows()) return;

            byte[] stat = ReadPrivateDirectoryStatus();
            int ownerOffset = OperatingSystem.IsMacOS() ? 16
                : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 24 : 28;
            Entry entry = Stat(stat);
            if (entry.Type != DirectoryMode || BitConverter.ToUInt32(stat, ownerOffset) != geteuid()
                || (entry.Mode & 0xfff) != (int)PrivateDirectoryMode)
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
}
