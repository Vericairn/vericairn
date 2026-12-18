// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    private const uint WindowsDelete = 0x00010000;

    /// <summary>What retiring a verified file did to its entry.</summary>
    internal enum Retirement
    {
        /// <summary>The name held no entry, or an empty file that an earlier retirement left.</summary>
        AlreadyRetired,
        /// <summary>The handle that verified the file deleted exactly that file.</summary>
        Removed,
        /// <summary>The verified file was emptied through its descriptor and its entry stays in place.</summary>
        EmptiedInPlace,
    }

    internal sealed partial class OpenedDirectory
    {
        /// <summary>
        /// Retires a regular file whose exact contents the caller wrote, acting only through the handle that verified them. On Windows
        /// that handle refuses other deletes and renames while it deletes exactly that file. POSIX has no removal by descriptor, so
        /// the verified file is emptied through its descriptor and its entry is left in place. A link, a hard-linked file, another kind
        /// of entry or different contents are refused and left unchanged.
        /// </summary>
        internal Retirement RetireFile(string leaf, ReadOnlySpan<byte> contents)
        {
            string full = Path.Combine(FullPath, leaf);
            if (OperatingSystem.IsWindows())
            {
                if (!WindowsRelativeEntries) throw new IOException("the file can be retired only through its pinned directory.");
                SafeFileHandle file;
                try
                {
                    // Sharing read access only: no other handle can write, rename or delete this file while it is checked.
                    file = OpenWindowsRelative(DirectoryHandle, leaf, full, WindowsGenericRead | WindowsDelete, share: 1, out WindowsFileInfo info);
                    try
                    {
                        RefuseWindowsReparsePoint(info, full);
                        if ((info.Attributes & FileAttributes.Directory) != 0) throw new NonRegularFileException();
                        if (info.Links != 1) throw new HardLinkedFileException();
                    }
                    catch
                    {
                        file.Dispose();
                        throw;
                    }
                }
                catch (FileNotFoundException) { return Retirement.AlreadyRetired; }

                using (file)
                {
                    if (RequireContents(file, contents) == 0) return Retirement.AlreadyRetired;
                    byte delete = 1; // FILE_DISPOSITION_INFO.DeleteFile
                    if (!SetFileInformationByHandle(file, 4, ref delete, 1)) // FileDispositionInfo
                        throw NativeFailure("the verified file could not be deleted through its handle.");
                    return Retirement.Removed;
                }
            }

            SafeFileHandle descriptor;
            try { descriptor = OpenUnixForUpdate(leaf, full); }
            catch (FileNotFoundException) { return Retirement.AlreadyRetired; }

            using (descriptor)
            {
                if (RequireContents(descriptor, contents) == 0) return Retirement.AlreadyRetired;
                RandomAccess.SetLength(descriptor, 0);
                return Retirement.EmptiedInPlace;
            }
        }

        private SafeFileHandle OpenUnixForUpdate(string leaf, string full)
        {
            UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
            int opened = UnixFileOpen.OpenAt(Descriptor, leaf,
                UnixFileOpenFlags.ReadWrite | flags.NoFollow | flags.CloseOnExec | flags.NonBlock | flags.NoControllingTerminal);
            if (opened < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == (OperatingSystem.IsMacOS() ? 62 : 40)) throw new LinkRefusedException(full); // ELOOP
                throw OpenFailure(error, full, "the file could not be opened for update without following links.");
            }

            var file = new SafeFileHandle(opened, ownsHandle: true);
            try
            {
                byte[] stat = new byte[256];
                if ((MacIntel ? FstatMac(file, stat) : fstat(file, stat)) != 0) throw NativeFailure("the opened file could not be classified.");
                RequireRegular(Stat(stat), singleLink: true);
                ClearUnixNonBlocking(file);
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
    }

    // Returns the length read: zero for an empty file. Any other mismatch with the expected bytes is refused.
    private static int RequireContents(SafeFileHandle file, ReadOnlySpan<byte> contents)
    {
        byte[] actual = new byte[contents.Length + 1];
        int length = 0;
        while (length < actual.Length)
        {
            int read = RandomAccess.Read(file, actual.AsSpan(length), length);
            if (read == 0) break;
            length += read;
        }

        if (length != 0 && !actual.AsSpan(0, length).SequenceEqual(contents))
            throw new IOException("the file does not hold the contents that were recorded.");
        return length;
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte information, uint size);
#pragma warning restore SYSLIB1054
}
