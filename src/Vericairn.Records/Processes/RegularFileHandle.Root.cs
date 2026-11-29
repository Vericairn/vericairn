// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    /// <summary>Resolves the operator-selected directory and pins it before looking up any of its entries.</summary>
    internal static OpenedDirectory OpenRoot(string root)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // The kernel traverses the ancestors while opening the selected root. No ancestor is opened for listing.
                return new OpenedDirectory(full, OpenWindows(full, directory: true, followLinks: true), windowsRelativeEntries: true);
            }

            // Only this lookup follows links. The kernel opens the resolved root without opening its parents for reading.
            UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
            int descriptor = UnixFileOpen.OpenAt(-1, full, UnixFileOpenFlags.ReadOnly | flags.CloseOnExec | flags.Directory);
            if (descriptor < 0) throw OpenFailure(Marshal.GetLastPInvokeError(), full, "the selected directory could not be opened.");
            return new OpenedDirectory(full, new SafeFileHandle(descriptor, ownsHandle: true));
        }
        catch (IOException error) when (error is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new RootOpenException(error);
        }
    }

    private static string? GetWindowsPhysicalPath(SafeFileHandle directory)
    {
        char[] buffer = new char[32768];
        uint length = GetFinalPathNameByHandleW(directory, buffer, (uint)buffer.Length, 0);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : null;
    }

    internal sealed class RootOpenException(IOException cause) : IOException("The selected directory could not be opened.", cause);

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);
#pragma warning restore SYSLIB1054
}
