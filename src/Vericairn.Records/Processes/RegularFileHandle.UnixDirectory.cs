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
                && (!OperatingSystem.IsMacOS() || !MacAclGrantsAccess());

        [UnsupportedOSPlatform("windows")]
        internal string? UnixExecutableStagingProblem()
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
            ulong flags = mac ? BitConverter.ToUInt32(status, 64) : BitConverter.ToUInt64(status, 72);
            const int readOnly = 1; // MNT_RDONLY / ST_RDONLY
            int noExec = mac ? 4 : 8; // MNT_NOEXEC / ST_NOEXEC
            if ((flags & (uint)noExec) != 0) return "is mounted noexec";
            if ((flags & readOnly) != 0) return "is mounted read-only";
            if (mac && (flags & 0x00200000) != 0) return "ignores filesystem ownership"; // MNT_IGNORE_OWNERSHIP
            if (!CanWriteUnixDirectory()) return "is unwritable";
            (uint owner, UnixFileMode mode) = UnixPermissions();
            if ((owner != 0 && owner != UnixEffectiveUser())
                || ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0 && (mode & UnixFileMode.StickyBit) == 0)
                || (mac && MacAclGrantsAccess()))
                return "does not protect a private snapshot's name";
            return null;
        }

        private bool MacAclGrantsAccess()
        {
            const int extendedAcl = 0x100;
            nint acl = acl_get_fd_np(DirectoryHandle, extendedAcl);
            if (acl == 0)
            {
                if (Marshal.GetLastPInvokeError() is 2 or 45) return false; // ENOENT or ENOTSUP
                throw NativeFailure("the directory's access control list could not be read.");
            }
            if (acl == 1) return false; // Darwin's _FILESEC_REMOVE_ACL sentinel.
            try
            {
                int selector = 0; // ACL_FIRST_ENTRY
                while (acl_get_entry(acl, selector, out nint entry) == 0)
                {
                    if (acl_get_tag_type(entry, out int tag) != 0)
                        throw NativeFailure("a directory access control entry could not be read.");
                    if (tag == 1) return true; // ACL_EXTENDED_ALLOW
                    selector = -1; // ACL_NEXT_ENTRY
                }
                if (Marshal.GetLastPInvokeError() != 22) throw NativeFailure("the directory access control list could not be verified.");
                return false;
            }
            finally { _ = acl_free(acl); }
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

    [DllImport("libc", SetLastError = true)]
    private static extern nint acl_get_fd_np(SafeFileHandle directory, int type);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_entry(nint acl, int selector, out nint entry);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_tag_type(nint entry, out int tag);

    [DllImport("libc")]
    private static extern int acl_free(nint acl);
#pragma warning restore SYSLIB1054
}
