// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    private const uint WindowsListDirectory = 0x00000001;
    private const uint WindowsReadAttributes = 0x00000080;
    private const uint WindowsSynchronize = 0x00100000;
    private const uint WindowsGenericWrite = 0x40000000;
    private const uint WindowsGenericRead = 0x80000000;
    private const uint WindowsOpenReparsePoint = 0x00200000;
    private const uint WindowsOpenExisting = 1, WindowsCreateNew = 2;
    private const uint WindowsDirectoryFile = 0x00000001, WindowsNonDirectoryFile = 0x00000040;

    internal sealed partial class OpenedDirectory
    {
        private Entry ClassifyWindowsRelative(string leaf, string full)
        {
            using SafeFileHandle child = OpenWindowsRelative(DirectoryHandle, leaf, full, WindowsReadAttributes, share: 7, out WindowsFileInfo info);
            RefuseWindowsReparsePoint(info, full);
            long length = ((long)info.SizeHigh << 32) | info.SizeLow;
            long writeTime = ((long)info.WriteHigh << 32) | info.WriteLow;
            return new Entry((info.Attributes & FileAttributes.Directory) != 0 ? DirectoryMode : RegularMode, info.Links, length,
                DateTime.FromFileTimeUtc(writeTime).Ticks);
        }

        private SafeFileHandle OpenWindowsRelativeDirectory(string leaf, string full)
        {
            SafeFileHandle child = OpenWindowsRelative(DirectoryHandle, leaf, full, WindowsListDirectory | WindowsReadAttributes, share: 3, out WindowsFileInfo info);
            try
            {
                RefuseWindowsReparsePoint(info, full);
                if ((info.Attributes & FileAttributes.Directory) == 0) throw new DirectoryNotFoundException();
                return child;
            }
            catch
            {
                child.Dispose();
                throw;
            }
        }

        private SafeFileHandle OpenWindowsRelativeFile(string leaf, string full, bool singleLink, FileShare share)
        {
            SafeFileHandle child = OpenWindowsRelative(DirectoryHandle, leaf, full, WindowsGenericRead, (uint)share, out WindowsFileInfo info);
            try
            {
                RefuseWindowsReparsePoint(info, full);
                if ((info.Attributes & FileAttributes.Directory) != 0) throw new NonRegularFileException();
                if (singleLink && info.Links != 1) throw new HardLinkedFileException();
                return child;
            }
            catch
            {
                child.Dispose();
                throw;
            }
        }

        private OpenedDirectory CreateWindowsRelativeDirectory(string leaf, string full, bool exclusive = false)
        {
            try
            {
                SafeFileHandle child = OpenWindowsRelativeEntry(DirectoryHandle, leaf, full,
                    WindowsListDirectory | WindowsReadAttributes, share: 3, WindowsCreateNew, WindowsDirectoryFile,
                    "the directory could not be created safely.");
                return new OpenedDirectory(full, child, windowsRelativeEntries: true);
            }
            catch (IOException error) when (!exclusive && error.InnerException is Win32Exception { NativeErrorCode: 183 })
            {
                // Another process created the entry first. The regular directory open still refuses a link.
                return OpenDirectory(leaf);
            }
        }

        private SafeFileHandle CreateWindowsRelativeFile(string leaf, string full, bool renameWhileOpen)
        {
            try
            {
                const uint delete = 0x00010000;
                uint access = WindowsGenericWrite | (renameWhileOpen ? delete | WindowsReadAttributes : 0);
                return OpenWindowsRelativeEntry(DirectoryHandle, leaf, full, access, share: 0,
                    WindowsCreateNew, WindowsNonDirectoryFile, "the file could not be created exclusively.");
            }
            catch (IOException error) when (error.InnerException is Win32Exception { NativeErrorCode: 5 or 80 or 183 })
            {
                if (HasEntry(leaf)) throw new IOException("the file already exists.");
                throw;
            }
        }

        private void RenameWindowsHeldFile(SafeFileHandle file, string leaf, bool overwrite)
        {
            // FILE_RENAME_INFO has a pointer-aligned directory handle followed by the byte count and UTF-16 name.
            const int fileRenameInfo = 3;
            int directoryOffset = IntPtr.Size;
            int lengthOffset = directoryOffset + IntPtr.Size;
            int nameOffset = lengthOffset + sizeof(int);
            int length = Encoding.Unicode.GetByteCount(leaf);
            var information = new byte[nameOffset + length + sizeof(char)];
            if (overwrite) information[0] = 1;
            BitConverter.TryWriteBytes(information.AsSpan(lengthOffset), length);
            Encoding.Unicode.GetBytes(leaf, information.AsSpan(nameOffset));
            bool held = false;
            try
            {
                DirectoryHandle.DangerousAddRef(ref held);
                nint root = DirectoryHandle.DangerousGetHandle();
                MemoryMarshal.Write(information.AsSpan(directoryOffset), in root);
                if (!SetFileInformationByHandle(file, fileRenameInfo, information, information.Length))
                    throw NativeFailure("the held staging file could not be published atomically.");
            }
            finally
            {
                if (held) DirectoryHandle.DangerousRelease();
            }
        }

        private List<string> EnumerateWindowsRelative()
        {
            const int fileFullDirectoryInfo = 14, fileFullDirectoryRestartInfo = 15;
            const int fileNameOffset = 68, noMoreFiles = 18;

            // The enumeration cursor belongs to the directory handle. Finish reading it before a caller can begin again.
            lock (DirectoryHandle)
            {
                var names = new List<string>();
                byte[] buffer = new byte[16384];
                int informationClass = fileFullDirectoryRestartInfo;
                while (GetFileInformationByHandleEx(DirectoryHandle, informationClass, buffer, buffer.Length))
                {
                    int offset = 0;
                    while (true)
                    {
                        int next = BitConverter.ToInt32(buffer, offset);
                        int length = BitConverter.ToInt32(buffer, offset + 60);
                        if (length <= 0 || (length & 1) != 0 || length > buffer.Length - offset - fileNameOffset)
                            throw new IOException("the directory returned an invalid filename.");
                        string name = new(MemoryMarshal.Cast<byte, char>(buffer.AsSpan(offset + fileNameOffset, length)));
                        if (name is not ("." or "..")) names.Add(name);
                        if (next == 0) break;
                        if (next < fileNameOffset + length || next > buffer.Length - offset - fileNameOffset)
                            throw new IOException("the directory returned an invalid enumeration entry.");
                        offset += next;
                    }

                    informationClass = fileFullDirectoryInfo;
                }

                if (Marshal.GetLastPInvokeError() != noMoreFiles) throw NativeFailure("the directory could not be completely enumerated.");
                return names;
            }
        }

        internal string? ReadWindowsLink(string leaf)
        {
            using SafeFileHandle child = OpenWindowsRelative(DirectoryHandle, leaf, Path.Combine(FullPath, leaf), WindowsReadAttributes,
                share: 7, out WindowsFileInfo info);
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return null;
            const uint getReparsePoint = 0x000900a8, symbolicLink = 0xa000000c, mountPoint = 0xa0000003;
            byte[] buffer = new byte[16384];
            if (!DeviceIoControl(child, getReparsePoint, 0, 0, buffer, buffer.Length, out int returned, 0) || returned < 16)
                return null;

            uint tag = BitConverter.ToUInt32(buffer);
            int namesOffset = tag switch { symbolicLink => 20, mountPoint => 16, _ => 0 };
            if (namesOffset == 0 || returned < namesOffset) return null;
            int start = namesOffset + BitConverter.ToUInt16(buffer, 8);
            int count = BitConverter.ToUInt16(buffer, 10);
            if (count == 0 || ((start | count) & 1) != 0 || start + count > returned) return null;

            // Use the substitute name, which is the actual reparse destination. The print name is only a label.
            string target = new(MemoryMarshal.Cast<byte, char>(buffer.AsSpan(start, count)));
            if (tag == symbolicLink && (BitConverter.ToUInt32(buffer, 16) & 1) != 0)
                return Path.IsPathRooted(target) ? null : target;
            if (target.StartsWith(@"\??\", StringComparison.Ordinal)) target = @"\\?\" + target[4..];
            return Path.IsPathFullyQualified(target) ? target : null;
        }
    }

    private static SafeFileHandle OpenWindowsRelative(SafeFileHandle parent, string leaf, string full, uint access, uint share,
        out WindowsFileInfo info)
    {
        const string error = "the entry could not be opened without following links.";
        SafeFileHandle child = OpenWindowsRelativeEntry(parent, leaf, full, access, share, WindowsOpenExisting,
            WindowsOpenReparsePoint, error);
        try
        {
            if (GetFileType(child) != 1 || !GetFileInformationByHandle(child, out info)) throw NativeFailure(error);
            return child;
        }
        catch
        {
            child.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenWindowsRelativeEntry(SafeFileHandle parent, string leaf, string full, uint access,
        uint share, uint disposition, uint options, string error)
    {
        if (!SafeName(leaf)) throw new IOException("the entry has an unsafe name.");
        const uint caseInsensitive = 0x40, dontReparse = 0x1000, synchronousIo = 0x20;
        const int reparsePointEncountered = unchecked((int)0xc000050b);
        int length = checked(leaf.Length * sizeof(char));
        var name = new WindowsUnicodeString { Length = checked((ushort)length), MaximumLength = checked((ushort)(length + sizeof(char))) };
        nint namePointer = Marshal.AllocHGlobal(Marshal.SizeOf<WindowsUnicodeString>());
        bool held = false;
        nint rawHandle;
        try
        {
            name.Buffer = Marshal.StringToHGlobalUni(leaf);
            Marshal.StructureToPtr(name, namePointer, fDeleteOld: false);
            parent.DangerousAddRef(ref held);
            var attributes = new WindowsObjectAttributes
            {
                Length = Marshal.SizeOf<WindowsObjectAttributes>(),
                RootDirectory = parent.DangerousGetHandle(),
                ObjectName = namePointer,
                // Existing entries are opened as themselves for inspection. A create must refuse any reparse.
                Attributes = caseInsensitive | (disposition == WindowsCreateNew ? dontReparse : 0)
            };
            int status = NtCreateFile(out rawHandle, access | WindowsSynchronize, ref attributes, out _, 0, (uint)FileAttributes.Normal, share,
                disposition, options | synchronousIo, 0, 0);
            if (status == reparsePointEncountered) throw new LinkRefusedException(full);
            if (status < 0) throw OpenFailure(RtlNtStatusToDosError(status), full, error);
        }
        finally
        {
            if (held) parent.DangerousRelease();
            Marshal.FreeHGlobal(name.Buffer);
            Marshal.FreeHGlobal(namePointer);
        }

        return new SafeFileHandle(rawHandle, ownsHandle: true);
    }

    private static void RefuseWindowsReparsePoint(WindowsFileInfo info, string full)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new LinkRefusedException(full);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsUnicodeString
    {
        public ushort Length, MaximumLength;
        public nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsObjectAttributes
    {
        public int Length;
        public nint RootDirectory, ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsIoStatusBlock
    {
        public nint Status;
        public nuint Information;
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(out nint file, uint desiredAccess, ref WindowsObjectAttributes attributes,
        out WindowsIoStatusBlock status, nint allocationSize, uint fileAttributes, uint shareAccess, uint disposition,
        uint options, nint extendedAttributes, uint extendedAttributesLength);

    [DllImport("ntdll.dll")]
    private static extern int RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, byte[] information, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, [Out] byte[] buffer, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint control, nint input, int inputSize, [Out] byte[] buffer,
        int outputSize, out int returned, nint overlapped);
#pragma warning restore SYSLIB1054
}
