// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    internal sealed partial class OpenedDirectory
    {
        private bool UnixModeGrantsOtherAccountsAccess(UnixFileMode mode, UnixFileMode permissions)
        {
            if ((mode & permissions) != 0) return true;
            // A Linux access ACL stores its mask in the group mode bits. Named user/group
            // permissions must also survive that mask, and the mask alone grants nothing.
            int groupAccess = ((int)mode >> 3) & (int)permissions;
            return groupAccess != 0 && (!OperatingSystem.IsLinux() || LinuxAclGrantsAccess(groupAccess));
        }

        private bool LinuxAclGrantsAccess(int mask)
        {
            const string name = "system.posix_acl_access";
            nint size = fgetxattr(DirectoryHandle, name, null, 0);
            if (size < 0)
            {
                if (Marshal.GetLastPInvokeError() is 61 or 95) return true; // ENODATA or ENOTSUP: ordinary group mode.
                throw NativeFailure("the directory's access control list could not be read.");
            }
            const int header = 4;
            const int entrySize = 8;
            if (size < header || size > 65536 || (size - header) % entrySize != 0)
                throw new IOException("The directory's access control list is invalid.");
            byte[] acl = new byte[(int)size];
            if (fgetxattr(DirectoryHandle, name, acl, (nuint)acl.Length) != size
                || BinaryPrimitives.ReadUInt32LittleEndian(acl) != 2) // POSIX_ACL_XATTR_VERSION
                throw new IOException("The directory's access control list could not be verified.");

            uint user = UnixEffectiveUser();
            for (int offset = header; offset < acl.Length; offset += entrySize)
            {
                ReadOnlySpan<byte> entry = acl.AsSpan(offset, entrySize);
                int tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
                int access = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
                if ((access & mask) == 0) continue;
                if (tag is 4 or 8) return true; // ACL_GROUP_OBJ or ACL_GROUP.
                if (tag == 2) // ACL_USER.
                {
                    uint id = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                    if (id != 0 && id != user) return true;
                }
            }
            return false;
        }

        private const ulong MacSearch = 1 << 3;
        private const ulong MacDirectoryWrite = (1 << 2) | (1 << 4) | (1 << 5) | (1 << 6)
            | (1 << 8) | (1 << 10) | (1 << 12) | (1 << 13);
        private const ulong MacDirectoryAccess = (1 << 14) - 2;

        private bool MacAclGrantsAccess(ulong rights)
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
                var denials = new Dictionary<Guid, ulong>();
                int selector = 0; // ACL_FIRST_ENTRY
                while (acl_get_entry(acl, selector, out nint entry) == 0)
                {
                    selector = -1; // ACL_NEXT_ENTRY
                    if (acl_get_tag_type(entry, out int tag) != 0
                        || acl_get_permset_mask_np(entry, out ulong permissions) != 0
                        || acl_get_flagset_np(entry, out nint flags) != 0)
                        throw NativeFailure("a directory access control entry could not be read.");
                    int inheritOnly = acl_get_flag_np(flags, 1 << 8); // ACL_ENTRY_ONLY_INHERIT
                    if (inheritOnly < 0) throw NativeFailure("a directory access control flag could not be read.");
                    if (inheritOnly != 0 || (permissions & rights) == 0) continue;

                    nint qualifier = acl_get_qualifier(entry);
                    if (qualifier == 0) throw NativeFailure("a directory access control principal could not be read.");
                    Guid principal;
                    try { principal = Marshal.PtrToStructure<Guid>(qualifier); }
                    finally { _ = acl_free(qualifier); }
                    ulong denied = denials.GetValueOrDefault(principal);
                    if (tag == 2) denials[principal] = denied | permissions; // ACL_EXTENDED_DENY
                    if (tag == 1 && (permissions & rights & ~denied) != 0 && !MacTrustedUser(principal))
                        return true; // ACL_EXTENDED_ALLOW
                }
                if (Marshal.GetLastPInvokeError() != 22) throw NativeFailure("the directory access control list could not be verified.");
                return false;
            }
            finally { _ = acl_free(acl); }
        }

        private static bool MacTrustedUser(Guid principal)
            => (mbr_uid_to_uuid(UnixEffectiveUser(), out Guid user) == 0 && principal == user)
                || (mbr_uid_to_uuid(0, out Guid root) == 0 && principal == root);
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", SetLastError = true)]
    private static extern nint fgetxattr(SafeFileHandle file, string name, [Out] byte[]? value, nuint size);

    [DllImport("libc", SetLastError = true)]
    private static extern nint acl_get_fd_np(SafeFileHandle file, int type);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_entry(nint acl, int selector, out nint entry);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_tag_type(nint entry, out int tag);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_permset_mask_np(nint entry, out ulong mask);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_flagset_np(nint entry, out nint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int acl_get_flag_np(nint flags, int flag);

    [DllImport("libc", SetLastError = true)]
    private static extern nint acl_get_qualifier(nint entry);

    [DllImport("libc")]
    private static extern int acl_free(nint acl);

    [DllImport("libc")]
    private static extern int mbr_uid_to_uuid(uint id, out Guid uuid);
#pragma warning restore SYSLIB1054
}
