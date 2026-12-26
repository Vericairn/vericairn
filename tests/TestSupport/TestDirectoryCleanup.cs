// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.TestSupport;

internal static class TestDirectoryCleanup
{
    // Opt in only for owned files, since hard links share attributes.
    internal static void Delete(string path, bool clearReadOnlyFiles = false)
    {
        var directory = new DirectoryInfo(path);
        if (RemoveReparsePoint(directory)) return;

        PrepareForDeletion(directory, clearReadOnlyFiles);
        directory.Delete(recursive: true);
    }

    private static void PrepareForDeletion(DirectoryInfo directory, bool clearReadOnlyFiles)
    {
        foreach (FileSystemInfo entry in directory.GetFileSystemInfos())
        {
            if (RemoveReparsePoint(entry)) continue;
            if (entry is DirectoryInfo child)
                PrepareForDeletion(child, clearReadOnlyFiles);
            else if (clearReadOnlyFiles && (entry.Attributes & FileAttributes.ReadOnly) != 0)
                entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    private static bool RemoveReparsePoint(FileSystemInfo entry)
    {
        FileAttributes attributes = entry.Attributes;
        if (attributes == (FileAttributes)(-1) || (attributes & FileAttributes.ReparsePoint) == 0) return false;

        // Nonrecursive removal bypasses the Windows recursive-delete path for junctions.
        if (OperatingSystem.IsWindows() && (attributes & FileAttributes.Directory) != 0)
            Directory.Delete(entry.FullName, recursive: false);
        else
            File.Delete(entry.FullName); // On Unix, unlink also handles dangling directory symlinks.

        return true;
    }
}
