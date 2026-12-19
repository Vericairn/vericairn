// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

/// <summary>Opens ordinary files and traverses directories without following links.</summary>
internal static partial class RegularFileHandle
{
    internal const int DirectoryMode = 0x4000;
    internal const int RegularMode = 0x8000;
    internal const int SymbolicLinkMode = 0xa000;
    private const int FileTypeMask = 0xf000;
    private const int Interrupted = 4; // EINTR

    internal static bool SafeName(string name) => name.Length > 0 && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\', ':', '\0', '\ufffd']) < 0
        && (!OperatingSystem.IsWindows() || name[^1] is not ('.' or ' '));

    internal static OpenedDirectory OpenUnredirectedRoot(string root, bool windowsRelativeEntries = false,
        bool protectUnixAncestry = false)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (OperatingSystem.IsMacOS()) full = ResolveMacSystemAlias(full);
        string filesystem = Path.GetPathRoot(full)!;
        bool windows = OperatingSystem.IsWindows();
        var current = new OpenedDirectory(filesystem,
            windows ? OpenWindows(filesystem, directory: true) : OpenUnix(-1, filesystem, directory: true, filesystem),
            windowsRelativeEntries: windows && windowsRelativeEntries,
            // Anchored workspace reads retain the sharing of the previous path-based reads.
            windowsRelativeFileShare: FileShare.ReadWrite | FileShare.Delete);
        try
        {
            // The caller has already resolved its boundary. Reject a replacement anywhere along its ancestry.
            foreach (string component in full[filesystem.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                OpenedDirectory child = current.OpenDirectory(component, retainParent: windows);
                try
                {
                    if (!windows && protectUnixAncestry)
                        current.RequireProtectedUnixName(child.UnixPermissions().Owner);
                }
                catch
                {
                    child.Dispose();
                    throw;
                }
                if (!windows) current.Dispose();
                current = child;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    internal static string ResolveMacSystemAlias(string full)
    {
        // macOS supplies these aliases even for paths created by the system temporary directory API.
        int end = full.IndexOf('/', 1);
        string alias = end < 0 ? full : full[..end];
        if (alias is not ("/etc" or "/tmp" or "/var")) return full;
        string physical = "/private" + alias;
        string? target = new DirectoryInfo(alias).LinkTarget;
        return target == physical || target == physical[1..] ? "/private" + full : full;
    }

    /// <summary>Refuses links at the final component of a path whose parents the caller observes separately.</summary>
    internal static SafeFileHandle Open(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return OpenWindows(full, directory: false, fileShare: 7);
        RequireRegular(ClassifyUnix(-1, full, full), singleLink: false);
        return OpenUnixFile(-1, full, full, singleLink: false, out _);
    }

    // The installed command may use a normal system symlink. Check the path's actual execute access.
    internal static bool CanExecutePath(string path)
        => Path.IsPathFullyQualified(path) && File.Exists(path)
            && (OperatingSystem.IsWindows() ? CanExecuteWindows(path) : faccessat(-1, path, 1, 0) == 0);

    internal static bool CanReadPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        try
        {
            using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    // Case aliases are accepted only when the volume opens the very same file.
    internal static bool SameFile(SafeFileHandle first, SafeFileHandle second) =>
        Identity(first) == Identity(second);

    // Retain the identity encoding already used by held receiver pins.
    internal static string FileIdentity(SafeFileHandle file)
    {
        byte[] information = ReadIdentity(file);
        ulong device = OperatingSystem.IsMacOS() ? BitConverter.ToUInt32(information) : BitConverter.ToUInt64(information);
        ulong low = BitConverter.ToUInt64(information, 8);
        return OperatingSystem.IsWindows() ? FormattableString.Invariant($"{device}:{low}:{BitConverter.ToUInt64(information, 16)}")
            : FormattableString.Invariant($"{device}:{low}");
    }

    internal static string Identity(SafeFileHandle file)
    {
        byte[] information = ReadIdentity(file);
        if (OperatingSystem.IsWindows()) return Convert.ToHexStringLower(information);
        int deviceBytes = OperatingSystem.IsMacOS() ? 4 : 8;
        return Convert.ToHexStringLower(information.AsSpan(0, deviceBytes)) + Convert.ToHexStringLower(information.AsSpan(8, 8));
    }

    private static byte[] ReadIdentity(SafeFileHandle file)
    {
        bool windows = OperatingSystem.IsWindows();
        byte[] information = new byte[windows ? 24 : 256];
        if (windows)
        {
            // FILE_ID_INFO includes the volume serial number and the 128-bit file id.
            if (!GetFileInformationByHandleEx(file, 18, information, information.Length))
                throw new IOException("The observed file's identity is unavailable.");
            return information;
        }

        int status = MacIntel ? FstatMac(file, information) : fstat(file, information);
        if (status != 0)
            throw new IOException("The observed file's identity is unavailable.");
        return information;
    }

    internal sealed partial class OpenedDirectory(string path, SafeFileHandle handle, OpenedDirectory? parent = null,
        bool windowsRelativeEntries = false, FileShare windowsRelativeFileShare = FileShare.Read) : IDisposable
    {
        private int Descriptor => handle.DangerousGetHandle().ToInt32();

        private string FullPath => path;

        private SafeFileHandle DirectoryHandle => handle;

        private bool WindowsRelativeEntries => windowsRelativeEntries;

        internal string Identity => RegularFileHandle.Identity(handle);

        internal string FileIdentity => RegularFileHandle.FileIdentity(handle);

        // The lock follows the verified directory and is released when this handle closes.
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        internal bool TryLockUnixExclusive(TimeSpan timeout)
        {
            const int exclusiveNonBlocking = 2 | 4; // LOCK_EX | LOCK_NB
            int wouldBlock = OperatingSystem.IsMacOS() ? 35 : 11; // EWOULDBLOCK
            long started = Stopwatch.GetTimestamp();
            do
            {
                if (flock(Descriptor, exclusiveNonBlocking) == 0) return true;
                int error = Marshal.GetLastPInvokeError();
                if (error != Interrupted && error != wouldBlock)
                    throw NativeFailure("the verified directory could not be locked.");
                if (error == wouldBlock) Thread.Sleep(20);
            }
            while (Stopwatch.GetElapsedTime(started) < timeout);

            return false;
        }

        // Git tests X_OK using the process account. Git for Windows maps X_OK to an existence check.
        internal bool CanExecute(string leaf) => OperatingSystem.IsWindows() || faccessat(Descriptor, leaf, 1, 0) == 0;

        internal bool HasEntry(string leaf)
        {
            try { _ = Classify(leaf); return true; }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
        }

        internal Entry Classify(string leaf)
        {
            string full = Path.Combine(path, leaf);
            if (OperatingSystem.IsWindows())
            {
                if (windowsRelativeEntries) return ClassifyWindowsRelative(leaf, full);
                FileAttributes attributes = File.GetAttributes(full);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new LinkRefusedException(full);
                // This fallback is used for type checks outside the anchored estate walk.
                return new Entry((attributes & FileAttributes.Directory) != 0 ? DirectoryMode : RegularMode, 1, Length: 0, LastWriteTicks: 0);
            }

            return ClassifyUnix(Descriptor, leaf, full);
        }

        internal OpenedDirectory OpenDirectory(string leaf, bool retainParent = false)
        {
            string child = Path.Combine(path, leaf);
            SafeFileHandle directory = !OperatingSystem.IsWindows() ? OpenUnix(Descriptor, leaf, directory: true, child)
                : windowsRelativeEntries ? OpenWindowsRelativeDirectory(leaf, child)
                : OpenWindows(child, directory: true);
            return new OpenedDirectory(child, directory, retainParent ? this : null, windowsRelativeEntries, windowsRelativeFileShare);
        }

        internal SafeFileHandle OpenFile(string leaf, Entry before, out int mode, bool singleLink = true)
        {
            RequireRegular(before, singleLink);
            string full = Path.Combine(path, leaf);
            if (!OperatingSystem.IsWindows()) return OpenUnixFile(Descriptor, leaf, full, singleLink, out mode);
            mode = RegularMode;
            if (windowsRelativeEntries) return OpenWindowsRelativeFile(leaf, full, singleLink, windowsRelativeFileShare);
            return OpenWindows(full, directory: false, singleLink: singleLink);
        }

        // Keep a verified Windows entry readable and deny changes or renames while another process opens it.
        internal SafeFileHandle OpenPinnedRead(string leaf)
        {
            Entry entry = Classify(leaf);
            if (!OperatingSystem.IsWindows() || !windowsRelativeEntries) return OpenFile(leaf, entry, out _);
            RequireRegular(entry, singleLink: true);
            return OpenWindowsRelativeFile(leaf, Path.Combine(path, leaf), singleLink: true, FileShare.Read);
        }

        internal FileStream OpenSharedRead(string leaf, Entry before, out int mode, bool singleLink = false)
        {
            SafeFileHandle file = OpenFile(leaf, before, out mode, singleLink);
            UnixReadLock? share = null;
            try
            {
                // Windows enforces sharing at open. On Unix match FileStream's advisory lock on this descriptor.
                if (OperatingSystem.IsWindows()) return new FileStream(file, FileAccess.Read);
                share = new UnixReadLock(file);
                share.Acquire();
                return new UnixSharedReadStream(file, share);
            }
            catch
            {
                share?.Dispose();
                file.Dispose();
                throw;
            }
        }

        internal IEnumerable<string> Names()
        {
            if (OperatingSystem.IsWindows())
            {
                IEnumerable<string> names = windowsRelativeEntries ? EnumerateWindowsRelative()
                    : Directory.EnumerateFileSystemEntries(path).Select(entry => Path.GetFileName(entry));
                foreach (string name in names) yield return name;
                yield break;
            }

            // Open "." relative to the pinned directory for enumeration. fdopendir takes ownership of this second descriptor.
            int descriptor = UnixFileOpen.OpenAt(Descriptor, ".", UnixOpenFlags(directory: true));
            if (descriptor < 0) throw NativeFailure("the directory could not be opened for enumeration.");
            nint directory = MacIntel ? FdOpenDirMac(descriptor) : fdopendir(descriptor);
            if (directory == 0)
            {
                int error = Marshal.GetLastPInvokeError();
                _ = close(descriptor);
                throw new IOException("the directory could not be enumerated.", new System.ComponentModel.Win32Exception(error));
            }
            try
            {
                while (true)
                {
                    nint entry = MacIntel ? ReadDirMac(directory) : readdir(directory);
                    if (entry == 0)
                    {
                        if (Marshal.GetLastPInvokeError() != 0) throw NativeFailure("the directory could not be completely enumerated.");
                        break;
                    }
                    // Darwin's 64-bit dirent adds a 16-bit d_namlen before d_type. Both platforms NUL-terminate d_name.
                    string leaf = Marshal.PtrToStringUTF8(entry + (OperatingSystem.IsMacOS() ? 21 : 19))!;
                    if (leaf is not ("." or "..")) yield return leaf;
                }
            }
            finally
            {
                _ = closedir(directory);
            }
        }

        public void Dispose()
        {
            handle.Dispose();
            parent?.Dispose();
        }
    }

    private static bool MacIntel => OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    internal readonly record struct Entry(int Mode, ulong Links, long Length, long LastWriteTicks)
    {
        internal int Type => Mode & FileTypeMask;
    }

    private static void RequireRegular(Entry entry, bool singleLink)
    {
        if (entry.Type != RegularMode) throw new NonRegularFileException();
        if (singleLink && entry.Links != 1) throw new HardLinkedFileException();
    }

    internal sealed class HardLinkedFileException() : IOException("hard links are refused.");

    internal sealed class NonRegularFileException() : IOException("the entry is a symbolic link or another kind of non-regular file.");

    internal sealed class LinkRefusedException(string path) : IOException("symbolic links and reparse points are refused.")
    {
        internal string Path { get; } = path;
    }

    // Native stat layout on supported 64-bit platforms.
    private static Entry Stat(byte[] stat)
    {
        if (OperatingSystem.IsMacOS())
            return new Entry(BitConverter.ToUInt16(stat, 4), BitConverter.ToUInt16(stat, 6), BitConverter.ToInt64(stat, 96), UnixWriteTicks(stat, 48));

        long length = BitConverter.ToInt64(stat, 48);
        long written = UnixWriteTicks(stat, 88);
        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => new Entry(BitConverter.ToUInt16(stat, 16), BitConverter.ToUInt32(stat, 20), length, written),
            Architecture.X64 => new Entry(BitConverter.ToUInt16(stat, 24), BitConverter.ToUInt64(stat, 16), length, written),
            _ => throw new IOException("this architecture cannot safely classify repository files."),
        };
    }

    private static long UnixWriteTicks(byte[] stat, int offset)
    {
        long seconds = BitConverter.ToInt64(stat, offset);
        long nanoseconds = BitConverter.ToInt64(stat, offset + sizeof(long));
        long epoch = DateTime.UnixEpoch.Ticks;
        // Match UTC DateTime ticks used by the live store, including the range limits of File.GetLastWriteTimeUtc.
        if (seconds < -epoch / TimeSpan.TicksPerSecond) return DateTime.MinValue.Ticks;
        if (seconds > (DateTime.MaxValue.Ticks - epoch) / TimeSpan.TicksPerSecond) return DateTime.MaxValue.Ticks;
        return epoch + seconds * TimeSpan.TicksPerSecond + nanoseconds / 100;
    }

    private static Entry ClassifyUnix(int parent, string name, string full)
    {
        byte[] stat = new byte[256];
        int flags = OperatingSystem.IsMacOS() ? 0x20 : 0x100; // AT_SYMLINK_NOFOLLOW
        int result = MacIntel ? FstatAtMac(parent, name, stat, flags) : fstatat(parent, name, stat, flags);
        if (result != 0) throw OpenFailure(Marshal.GetLastPInvokeError(), full, "the file could not be classified without following links.");
        Entry entry = Stat(stat);
        if (entry.Type == SymbolicLinkMode) throw new LinkRefusedException(full);
        return entry;
    }

    private static SafeFileHandle OpenUnixFile(int parent, string name, string full, bool singleLink, out int mode)
    {
        SafeFileHandle file = OpenUnix(parent, name, directory: false, full);
        try
        {
            byte[] stat = new byte[256];
            int result = MacIntel ? FstatMac(file, stat) : fstat(file, stat);
            if (result != 0) throw NativeFailure("the opened file could not be classified.");
            Entry current = Stat(stat);
            RequireRegular(current, singleLink);
            // O_NONBLOCK keeps openat from waiting on a substituted FIFO. Once fstat proves this
            // descriptor is regular, clear the flag so .NET 11 uses offset-based reads on it.
            ClearUnixNonBlocking(file);
            mode = current.Mode;
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenUnix(int parent, string name, bool directory, string full)
    {
        int descriptor = UnixFileOpen.OpenAt(parent, name, UnixOpenFlags(directory));
        if (descriptor >= 0) return new SafeFileHandle(descriptor, ownsHandle: true);
        int error = Marshal.GetLastPInvokeError();
        int linkLoop = OperatingSystem.IsMacOS() ? 62 : 40; // ELOOP
        if (error == linkLoop) throw new LinkRefusedException(full);
        // On Linux, O_DIRECTORY can take precedence over the no-follow error.
        if (directory && error == 20 && ClassifyUnix(parent, name, full).Type is not (DirectoryMode or RegularMode)) // ENOTDIR
            throw new NonRegularFileException();
        throw OpenFailure(error, full, directory ? "the directory could not be opened without following links." : "the file could not be opened without following links.");
    }

    private static void ClearUnixNonBlocking(SafeFileHandle file)
    {
        const int getFileStatus = 3; // F_GETFL
        const int setFileStatus = 4; // F_SETFL
        int flags;
        do { flags = GetUnixStatusFlags(file, getFileStatus); }
        while (flags < 0 && Marshal.GetLastPInvokeError() == Interrupted);
        if (flags < 0) throw NativeFailure("the opened file's status flags could not be read.");

        int blocking = flags & ~UnixFileOpenFlags.Current.NonBlock;
        if (blocking == flags) return;
        bool macArm64 = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        int result;
        do
        {
            result = macArm64 ? SetUnixStatusFlagsMacArm64(file, setFileStatus, 0, 0, 0, 0, 0, 0, blocking)
                : SetUnixStatusFlags(file, setFileStatus, blocking);
        }
        while (result < 0 && Marshal.GetLastPInvokeError() == Interrupted);
        if (result < 0) throw NativeFailure("the opened file could not be set to blocking mode.");
    }

    private sealed class UnixSharedReadStream(SafeFileHandle file, UnixReadLock share) : FileStream(file, FileAccess.Read)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) share.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class UnixReadLock(SafeFileHandle file) : SafeHandleMinusOneIsInvalid(ownsHandle: true)
    {
        internal void Acquire()
        {
            const int sharedNonBlocking = 1 | 4; // LOCK_SH | LOCK_NB
            int wouldBlock = OperatingSystem.IsMacOS() ? 35 : 11; // EWOULDBLOCK
            bool held = false;
            try
            {
                // Keep the descriptor valid even if the stream is finalized or fails during construction.
                file.DangerousAddRef(ref held);
                int descriptor = file.DangerousGetHandle().ToInt32();
                while (flock(descriptor, sharedNonBlocking) != 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == wouldBlock) throw NativeFailure("the estate file is held exclusively.");
                    if (error != Interrupted) return; // Like FileStream, allow reads on filesystems without flock support.
                }
                SetHandle(descriptor);
                held = false; // ReleaseHandle now owns the reference.
            }
            finally
            {
                if (held) file.DangerousRelease();
            }
        }

        protected override bool ReleaseHandle()
        {
            const int unlock = 8; // LOCK_UN
            try
            {
                // A forked child can hold the same open file description until exec closes its copy.
                int result;
                do { result = flock(handle.ToInt32(), unlock); }
                while (result != 0 && Marshal.GetLastPInvokeError() == Interrupted);
                return result == 0;
            }
            finally
            {
                file.DangerousRelease();
            }
        }
    }

    private static int UnixOpenFlags(bool directory)
    {
        UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
        return directory ? flags.DirectoryNoFollow
            : UnixFileOpenFlags.ReadOnly | flags.NoFollow | flags.CloseOnExec | flags.NonBlock | flags.NoControllingTerminal;
    }

    private static SafeFileHandle OpenWindows(string path, bool directory, bool singleLink = false, uint fileShare = 1,
        bool followLinks = false, uint fileAccess = WindowsGenericRead)
    {
        const uint openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        SafeFileHandle handle = CreateFileW(ExtendedWindowsPath(path),
            directory ? 0x81u : fileAccess, directory ? 3u : fileShare, 0, 3,
            (followLinks ? 0u : openReparsePoint) | (directory ? backupSemantics : 0u), 0);
        string error = directory ? "the directory could not be opened without following links." : "the file could not be opened without following links.";
        try
        {
            if (handle.IsInvalid) throw OpenFailure(Marshal.GetLastPInvokeError(), path, error);
            if (GetFileType(handle) != 1 || !GetFileInformationByHandle(handle, out WindowsFileInfo info)) throw NativeFailure(error);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new LinkRefusedException(path);
            if ((info.Attributes & FileAttributes.Directory) != (directory ? FileAttributes.Directory : 0)) throw new IOException(error);
            if (singleLink && info.Links != 1) throw new HardLinkedFileException();
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static string ExtendedWindowsPath(string full) =>
        full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full
            : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;

    private static IOException OpenFailure(int error, string path, string detail) => error switch
    {
        2 => new FileNotFoundException("the entry is absent.", path), // ENOENT / ERROR_FILE_NOT_FOUND
        3 when OperatingSystem.IsWindows() => new DirectoryNotFoundException("the directory is absent."), // ERROR_PATH_NOT_FOUND
        _ => new IOException(detail, new System.ComponentModel.Win32Exception(error)),
    };

    private static IOException NativeFailure(string detail) =>
        new(detail, new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInfo
    {
        public FileAttributes Attributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Explicit UTF-8 Unix paths and Unicode Windows paths.
    [DllImport("libc", SetLastError = true)] private static extern int close(int descriptor);
    [DllImport("libc", SetLastError = true)] private static extern int flock(int descriptor, int operation);
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int GetUnixStatusFlags(SafeFileHandle file, int command);
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int SetUnixStatusFlags(SafeFileHandle file, int command, int flags);
    // Darwin ARM64 passes fcntl's variadic flags in the first stack slot after the eight argument registers.
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int SetUnixStatusFlagsMacArm64(SafeFileHandle file, int command,
        long unusedX2, long unusedX3, long unusedX4, long unusedX5, long unusedX6, long unusedX7, long flags);
    [DllImport("libc", SetLastError = true)] private static extern int fstat(SafeFileHandle file, [Out] byte[] stat);
    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)] private static extern int FstatMac(SafeFileHandle file, [Out] byte[] stat);
    [DllImport("libc", SetLastError = true)] private static extern int fstatat(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] stat, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int faccessat(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int mode, int flags);
    [DllImport("libc", EntryPoint = "fstatat$INODE64", SetLastError = true)] private static extern int FstatAtMac(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] stat, int flags);
    [DllImport("libc", SetLastError = true)] private static extern nint fdopendir(int descriptor);
    [DllImport("libc", EntryPoint = "fdopendir$INODE64", SetLastError = true)] private static extern nint FdOpenDirMac(int descriptor);
    [DllImport("libc", SetLastError = true)] private static extern nint readdir(nint directory);
    [DllImport("libc", EntryPoint = "readdir$INODE64", SetLastError = true)] private static extern nint ReadDirMac(nint directory);
    [DllImport("libc")] private static extern int closedir(nint directory);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInfo info);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
}
