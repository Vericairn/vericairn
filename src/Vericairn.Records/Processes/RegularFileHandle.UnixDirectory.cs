// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal sealed partial class OpenedDirectory
    {
        [UnsupportedOSPlatform("windows")]
        internal (uint Owner, UnixFileMode Mode) UnixPermissions()
        {
            byte[] stat = new byte[256];
            if ((MacIntel ? FstatMac(DirectoryHandle, stat) : fstat(DirectoryHandle, stat)) != 0)
                throw NativeFailure("the directory's ownership and permissions could not be read.");
            int ownerOffset = OperatingSystem.IsMacOS() ? 16
                : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 24 : 28;
            return (BitConverter.ToUInt32(stat, ownerOffset), (UnixFileMode)(Stat(stat).Mode & 0xfff));
        }

        [UnsupportedOSPlatform("windows")]
        internal bool IsPrivateUnixDirectory()
            => UnixPermissions() == (UnixEffectiveUser(), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)
                && (!OperatingSystem.IsMacOS() || !MacAclGrantsAccess(MacDirectoryAccess));

        [UnsupportedOSPlatform("windows")]
        internal bool UnixGrantsOtherAccountsAccess(UnixFileMode permissions)
        {
            (_, UnixFileMode mode) = UnixPermissions();
            return UnixModeGrantsOtherAccountsAccess(mode, permissions)
                || (OperatingSystem.IsMacOS() && MacAclGrantsAccess(permissions switch
                {
                    UnixFileMode.OtherExecute => MacSearch,
                    UnixFileMode.OtherWrite => MacDirectoryWrite,
                    _ => MacDirectoryAccess,
                }));
        }

        [UnsupportedOSPlatform("windows")]
        internal void RequireProtectedUnixName(uint childOwner)
        {
            if (!UnixProtectsName(childOwner))
                throw new IOException("The directory cannot protect the next pathname component.");
        }

        [UnsupportedOSPlatform("windows")]
        internal bool UnixProtectsName(uint childOwner)
        {
            uint user = UnixEffectiveUser();
            (uint owner, UnixFileMode mode) = UnixPermissions();
            const UnixFileMode publicSticky = UnixFileMode.StickyBit | UnixFileMode.OtherWrite;
            bool stickyProtectsChild = (mode & publicSticky) == publicSticky && childOwner == user;
            // Even a sticky directory must be controlled by a trusted owner. The sticky exception
            // constrains mode-bit write access. An explicit Darwin grant may authorize deletion.
            return (owner == 0 || owner == user)
                && (stickyProtectsChild || !UnixModeGrantsOtherAccountsAccess(mode, UnixFileMode.OtherWrite))
                && (!OperatingSystem.IsMacOS() || (!MacAclGrantsAccess(MacDirectoryWrite)
                    && (UnixFilesystemFlags() & MacIgnoreOwnership) == 0));
        }

        [UnsupportedOSPlatform("windows")]
        internal string? UnixExecutableStagingProblem()
        {
            bool mac = OperatingSystem.IsMacOS();
            ulong flags = UnixFilesystemFlags();
            const int readOnly = 1; // MNT_RDONLY / ST_RDONLY
            int noExec = mac ? 4 : 8; // MNT_NOEXEC / ST_NOEXEC
            if ((flags & (uint)noExec) != 0) return "is mounted noexec";
            if ((flags & readOnly) != 0) return "is mounted read-only";
            if (!CanWriteUnixDirectory()) return "is unwritable";
            return null;
        }

        private const int MacIgnoreOwnership = 0x00200000; // MNT_IGNORE_OWNERSHIP

        private ulong UnixFilesystemFlags()
        {
            bool mac = OperatingSystem.IsMacOS();
            if (!mac && !OperatingSystem.IsLinux())
                throw new IOException("the filesystem's execution flags are unavailable on this platform.");
            byte[] status = new byte[mac ? 4096 : 256];
            // Query the pinned filesystem. An access check alone does not identify a noexec mount.
            if ((mac ? MacIntel ? FstatfsMac64(DirectoryHandle, status) : FstatfsMac(DirectoryHandle, status)
                : FstatvfsLinux(DirectoryHandle, status)) != 0)
                throw NativeFailure("the filesystem's execution flags could not be read.");
            // Darwin's statfs.f_flags is a uint32_t. Linux's 64-bit statvfs.f_flag is an unsigned long.
            return mac ? BitConverter.ToUInt32(status, 64) : BitConverter.ToUInt64(status, 72);
        }

        [UnsupportedOSPlatform("windows")]
        internal bool CanWriteUnixDirectory()
            => faccessat(Descriptor, ".", 3, OperatingSystem.IsMacOS() ? 0x10 : 0x200) == 0; // W_OK | X_OK, AT_EACCESS

        internal SafeFileHandle UnixSnapshotLease => handle;

        // Unlink leftover leaves relative to the already verified private directory.
        // Symbolic links are removed as entries. A foreign mount or owner is never traversed.
        [UnsupportedOSPlatform("windows")]
        internal void RemoveUnixContents(string marker, int depth = 0, string? device = null)
        {
            if (depth > 32) throw new IOException("the private directory is nested too deeply to clean.");
            device ??= Identity[..(OperatingSystem.IsMacOS() ? 8 : 16)];
            foreach (string leaf in Names().Where(name => name != marker).ToArray())
            {
                if (!SafeName(leaf)) throw new IOException("the private directory contains an unsafe name.");
                try
                {
                    if (Classify(leaf).Type == DirectoryMode)
                    {
                        using OpenedDirectory child = OpenDirectory(leaf);
                        if (child.UnixPermissions().Owner != UnixEffectiveUser() || !child.Identity.StartsWith(device, StringComparison.Ordinal))
                            throw new IOException("the private directory contains an unverified directory.");
                        child.RemoveUnixContents(string.Empty, depth + 1, device);
                        RemoveEmptyUnixDirectory(leaf, child.Identity);
                        continue;
                    }
                }
                catch (LinkRefusedException) { /* unlinkat below does not follow links. */ }
                if (unlinkat(Descriptor, leaf, 0) != 0 && Marshal.GetLastPInvokeError() != 2) // ENOENT
                    throw NativeFailure("the private directory entry could not be removed.");
            }
        }
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", EntryPoint = "geteuid")]
    internal static extern uint UnixEffectiveUser();

    [DllImport("libc", EntryPoint = "fstatvfs", SetLastError = true)]
    private static extern int FstatvfsLinux(SafeFileHandle directory, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static extern int FstatfsMac(SafeFileHandle directory, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "fstatfs$INODE64", SetLastError = true)]
    private static extern int FstatfsMac64(SafeFileHandle directory, [Out] byte[] buffer);

#pragma warning restore SYSLIB1054
}
