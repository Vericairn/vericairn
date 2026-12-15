// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal sealed partial class OpenedDirectory
    {
        internal OpenedDirectory OpenOrCreateDirectory(string leaf, UnixFileMode mode = (UnixFileMode)0x1ff)
        {
            try { return OpenDirectory(leaf); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                string full = Path.Combine(FullPath, leaf);
                if (WindowsRelativeEntries) return CreateWindowsRelativeDirectory(leaf, full);
                bool created = OperatingSystem.IsWindows()
                    ? CreateDirectoryW(ExtendedWindowsPath(full), 0)
                    : mkdirat(Descriptor, leaf, (int)mode) == 0;
                int code = Marshal.GetLastPInvokeError();
                if (!created && code != (OperatingSystem.IsWindows() ? 183 : 17)) // ERROR_ALREADY_EXISTS / EEXIST
                    throw OpenFailure(code, full, "the directory could not be created safely.");
                // Another process can create the name too. OpenDirectory still refuses a redirected name.
                return OpenDirectory(leaf);
            }
        }

        internal OpenedDirectory CreateDirectory(string leaf, UnixFileMode mode)
        {
            if (!SafeName(leaf)) throw new IOException("the directory has an unsafe name.");
            string full = Path.Combine(FullPath, leaf);
            if (WindowsRelativeEntries) return CreateWindowsRelativeDirectory(leaf, full, exclusive: true);
            bool created = OperatingSystem.IsWindows()
                ? CreateDirectoryW(ExtendedWindowsPath(full), 0)
                : mkdirat(Descriptor, leaf, (int)mode) == 0;
            if (!created) throw NativeFailure("the directory could not be created exclusively.");
            return OpenDirectory(leaf);
        }

        internal SafeFileHandle CreateFile(string leaf, UnixFileMode mode, bool exactMode = false, bool renameWhileOpen = false)
        {
            string full = Path.Combine(FullPath, leaf);
            if (HasEntry(leaf)) throw new IOException("the file already exists.");
            if (WindowsRelativeEntries) return CreateWindowsRelativeFile(leaf, full, renameWhileOpen);
            SafeFileHandle file;
            if (OperatingSystem.IsWindows())
            {
                const uint createNew = 1;
                file = CreateFileW(ExtendedWindowsPath(full), WindowsGenericWrite, 0, 0, createNew, WindowsOpenReparsePoint, 0);
            }
            else
            {
                UnixFileOpenFlags nativeFlags = UnixFileOpenFlags.Current;
                int flags = UnixFileOpenFlags.WriteOnly | nativeFlags.Create | nativeFlags.Exclusive | nativeFlags.NoFollow
                    | nativeFlags.CloseOnExec | nativeFlags.NonBlock | nativeFlags.NoControllingTerminal;
                int descriptor = UnixFileOpen.CreateAt(Descriptor, leaf, flags, mode);
                file = new SafeFileHandle(descriptor, ownsHandle: true);
                if (!file.IsInvalid)
                {
                    try
                    {
                        // A successful exclusive create yields a new regular file. Switch to blocking
                        // mode before FileStream inspects the descriptor and chooses how to seek.
                        ClearUnixNonBlocking(file);
                        if (exactMode && fchmod(file, (int)mode) != 0)
                            throw NativeFailure("the staging file's private permissions could not be set.");
                    }
                    catch
                    {
                        file.Dispose();
                        _ = unlinkat(Descriptor, leaf, 0);
                        throw;
                    }
                }
            }

            if (!file.IsInvalid) return file;
            int code = Marshal.GetLastPInvokeError();
            file.Dispose();
            // Exclusive creation refuses every existing name. Classify it without following a link so a refusal names the link.
            bool collision = OperatingSystem.IsWindows() ? code is 5 or 80 or 183 : code == 17;
            if (collision && HasEntry(leaf)) throw new IOException("the file already exists.");
            throw OpenFailure(code, full, "the file could not be created exclusively.");
        }

        internal void Move(string oldLeaf, OpenedDirectory target, string newLeaf, bool overwrite)
        {
            // Move replaces directory entries, never follows a target file. Refuse preexisting linked or special entries.
            ValidateRegular(oldLeaf);
            if (overwrite && target.HasEntry(newLeaf)) target.ValidateRegular(newLeaf);
            Rename(oldLeaf, target, newLeaf, overwrite);
        }

        // The caller has verified the lock entry and the destination under its ref transaction.
        internal void MoveHeldFile(SafeFileHandle file, string oldLeaf, string newLeaf, bool overwrite)
        {
            if (OperatingSystem.IsWindows()) RenameWindowsHeldFile(file, newLeaf, overwrite);
            else Rename(oldLeaf, this, newLeaf, overwrite);
        }

        private void Rename(string oldLeaf, OpenedDirectory target, string newLeaf, bool overwrite)
        {
            bool moved;
            if (OperatingSystem.IsWindows())
            {
                moved = MoveFileExW(ExtendedWindowsPath(Path.Combine(FullPath, oldLeaf)),
                    ExtendedWindowsPath(Path.Combine(target.FullPath, newLeaf)), overwrite ? 1u : 0u);
            }
            else if (overwrite)
            {
                moved = renameat(Descriptor, oldLeaf, target.Descriptor, newLeaf) == 0;
            }
            else if (OperatingSystem.IsMacOS())
            {
                moved = renameatx_np(Descriptor, oldLeaf, target.Descriptor, newLeaf, 4) == 0; // RENAME_EXCL
            }
            else
            {
                moved = renameat2(Descriptor, oldLeaf, target.Descriptor, newLeaf, 1) == 0; // RENAME_NOREPLACE
            }
            if (!moved) throw NativeFailure("the staging file could not be published atomically.");
        }

        internal void RemoveEmptyDirectory(string leaf)
        {
            bool removed = OperatingSystem.IsWindows()
                ? RemoveDirectoryW(ExtendedWindowsPath(Path.Combine(FullPath, leaf)))
                : unlinkat(Descriptor, leaf, OperatingSystem.IsMacOS() ? 0x80 : 0x200) == 0;
            if (!removed && Marshal.GetLastPInvokeError() != 2) throw NativeFailure("the empty staging directory could not be removed.");
        }

        internal void Remove(string leaf)
        {
            if (!HasEntry(leaf)) return;
            ValidateRegular(leaf);
            bool removed = OperatingSystem.IsWindows()
                ? DeleteFileW(ExtendedWindowsPath(Path.Combine(FullPath, leaf)))
                : unlinkat(Descriptor, leaf, 0) == 0;
            if (!removed && Marshal.GetLastPInvokeError() != 2) throw NativeFailure("the staging file could not be removed.");
        }

        private void ValidateRegular(string leaf)
        {
            using SafeFileHandle file = OpenFile(leaf, Classify(leaf), out _);
        }
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Explicit UTF-8 Unix paths and Unicode Windows paths.
    [DllImport("libc", SetLastError = true)]
    private static extern int mkdirat(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string leaf, int mode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, nint security);
    [DllImport("libc", SetLastError = true)]
    private static extern int fchmod(SafeFileHandle file, int mode);

    [DllImport("libc", SetLastError = true)] private static extern int unlinkat(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int renameat(int source, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        int destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    [DllImport("libc", SetLastError = true)] private static extern int renameat2(int source, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        int destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);
    [DllImport("libc", SetLastError = true)] private static extern int renameatx_np(int source, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        int destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string source, string destination, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFileW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string path);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
}
