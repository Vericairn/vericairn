// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.TestSupport;

internal static class TestDirectoryCleanup
{
    internal static void Delete(string path)
    {
        var directory = new DirectoryInfo(path);
        if (RemoveReparsePoint(directory)) return;

        RemoveReparsePoints(directory);
        directory.Delete(recursive: true);
    }

    private static void RemoveReparsePoints(DirectoryInfo directory)
    {
        foreach (FileSystemInfo entry in directory.GetFileSystemInfos())
        {
            if (!RemoveReparsePoint(entry) && entry is DirectoryInfo child)
                RemoveReparsePoints(child);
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
