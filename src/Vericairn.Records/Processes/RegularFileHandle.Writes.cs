// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal sealed partial class OpenedDirectory
    {
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        internal OpenedDirectory CreatePrivateUnixDirectory(string leaf)
        {
            if (!SafeName(leaf)) throw new IOException("the directory has an unsafe name.");
            const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            if (mkdirat(Descriptor, leaf, (int)privateMode) != 0)
                throw NativeFailure("the private directory could not be created exclusively.");
            return OpenDirectory(leaf);
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        internal void RemoveEmptyUnixDirectory(string leaf, string expectedIdentity)
        {
            if (!SafeName(leaf)) throw new IOException("the directory has an unsafe name.");
            using OpenedDirectory inspected = OpenDirectory(leaf);
            if (inspected.Identity != expectedIdentity)
                throw new IOException("the private directory's identity has changed.");
            int removeDirectory = OperatingSystem.IsMacOS() ? 0x80 : 0x200; // AT_REMOVEDIR
            if (unlinkat(Descriptor, leaf, removeDirectory) != 0)
                throw NativeFailure("the private directory could not be removed.");
        }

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

        internal SafeFileHandle CreateFile(string leaf, UnixFileMode mode, bool exactMode = false)
        {
            string full = Path.Combine(FullPath, leaf);
            if (HasEntry(leaf)) throw new IOException("the file already exists.");
            if (WindowsRelativeEntries) return CreateWindowsRelativeFile(leaf, full);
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

        internal void Move(string oldLeaf, OpenedDirectory target, string newLeaf, bool overwrite,
            string? sourceIdentity = null, string? targetIdentity = null, bool linkedTarget = false)
        {
            // Move replaces directory entries, never follows a target file. Refuse preexisting linked or special entries.
            ValidateRegular(oldLeaf, sourceIdentity);
            if (overwrite && (targetIdentity is not null || target.HasEntry(newLeaf)))
                target.ValidateRegular(newLeaf, targetIdentity, linkedTarget);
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

        internal void LinkForReplacement(string oldLeaf, string newLeaf, string identity)
        {
            if (!SafeName(newLeaf)) throw new IOException("the entry has an unsafe name.");
            ValidateRegular(oldLeaf, identity);
            bool linked = OperatingSystem.IsWindows()
                ? CreateHardLinkW(ExtendedWindowsPath(Path.Combine(FullPath, newLeaf)),
                    ExtendedWindowsPath(Path.Combine(FullPath, oldLeaf)), 0)
                : linkat(Descriptor, oldLeaf, Descriptor, newLeaf, 0) == 0;
            if (!linked) throw NativeFailure("the original file could not be preserved before replacement.");
            ValidateRegular(newLeaf, identity, allowPair: true);
        }

        internal void Remove(string leaf, string? expectedIdentity = null, bool allowPair = false)
        {
            if (expectedIdentity is null && !HasEntry(leaf)) return;
            if (OperatingSystem.IsWindows() && WindowsRelativeEntries && expectedIdentity is not null)
            {
                RemoveWindowsInspected(leaf, expectedIdentity, allowPair);
                return;
            }
            bool removed;
            if (OperatingSystem.IsWindows())
            {
                ValidateRegular(leaf, expectedIdentity, allowPair);
                removed = DeleteFileW(ExtendedWindowsPath(Path.Combine(FullPath, leaf)));
            }
            else
            {
                using SafeFileHandle file = OpenInspected(leaf, expectedIdentity, allowPair);
                removed = unlinkat(Descriptor, leaf, 0) == 0;
            }
            if (!removed && Marshal.GetLastPInvokeError() != 2) throw NativeFailure("the staging file could not be removed.");
        }

        private void RemoveWindowsInspected(string leaf, string expectedIdentity, bool allowPair)
        {
            const uint delete = 0x10000;
            const int fileDispositionInfo = 4;
            string full = Path.Combine(FullPath, leaf);
            using SafeFileHandle file = OpenWindowsRelative(DirectoryHandle, leaf, full, delete | WindowsReadAttributes,
                share: (uint)FileShare.Read, out WindowsFileInfo info);
            RefuseWindowsReparsePoint(info, full);
            if ((info.Attributes & FileAttributes.Directory) != 0) throw new NonRegularFileException();
            if (info.Links != 1 && !(allowPair && info.Links == 2)) throw new HardLinkedFileException();
            if (RegularFileHandle.Identity(file) != expectedIdentity)
                throw new IOException("the inspected entry's identity has changed.");
            if (!SetFileInformationByHandle(file, fileDispositionInfo, [1], 1))
                throw NativeFailure("the inspected file could not be removed.");
        }

        private void ValidateRegular(string leaf, string? expectedIdentity = null, bool allowPair = false)
        {
            using SafeFileHandle file = OpenInspected(leaf, expectedIdentity, allowPair);
        }

        private SafeFileHandle OpenInspected(string leaf, string? expectedIdentity, bool allowPair)
        {
            Entry entry = Classify(leaf);
            if (allowPair && (expectedIdentity is null || entry.Links is not (1 or 2))) throw new HardLinkedFileException();
            SafeFileHandle file = OpenFile(leaf, entry, out _, singleLink: !allowPair);
            try
            {
                if (expectedIdentity is not null && RegularFileHandle.Identity(file) != expectedIdentity)
                    throw new IOException("the inspected entry's identity has changed.");
                return file;
            }
            catch { file.Dispose(); throw; }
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
    [DllImport("libc", SetLastError = true)] private static extern int linkat(int source, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        int destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, int flags);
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
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newFile, string existingFile, nint security);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, byte[] buffer, int size);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
}
