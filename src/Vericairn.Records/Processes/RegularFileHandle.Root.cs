// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vericairn.Records.Processes;

internal static partial class RegularFileHandle
{
    /// <summary>Resolves the operator-selected directory and pins it before looking up any of its entries.</summary>
    internal static OpenedDirectory OpenRoot(string root, bool forWrites = false)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        try
        {
            if (OperatingSystem.IsWindows()) return OpenResolvedWindowsRoot(full, forWrites);

            // Only this lookup follows links. The kernel opens the resolved root without opening its parents for reading.
            UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
            int descriptor = openat(-1, full, UnixFileOpenFlags.ReadOnly | flags.CloseOnExec | flags.Directory);
            if (descriptor < 0) throw OpenFailure(Marshal.GetLastPInvokeError(), full, "the selected directory could not be opened.");
            return new OpenedDirectory(full, new SafeFileHandle(descriptor, ownsHandle: true));
        }
        catch (IOException error) when (error is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new RootOpenException(error);
        }
    }

    private static OpenedDirectory OpenResolvedWindowsRoot(string full, bool forWrites)
    {
        using SafeFileHandle selected = OpenWindows(full, directory: true, followLinks: true);
        char[] buffer = new char[32768];
        uint length = GetFinalPathNameByHandleW(selected, buffer, (uint)buffer.Length, 0);
        if (length == 0) throw NativeFailure("the resolved directory path could not be read.");
        if (length >= buffer.Length) throw new IOException("the resolved directory path is too long.");

        // Windows child opens use paths. Hold the canonical ancestry without delete sharing and confirm it still names the selected root.
        OpenedDirectory resolved = OpenUnredirectedRoot(new string(buffer, 0, (int)length));
        if (resolved.MatchesWindowsDirectory(selected))
        {
            if (!forWrites) resolved.UseWindowsHandleRelativeReads();
            return resolved;
        }
        resolved.Dispose();
        throw new IOException("the selected directory changed while it was being resolved.");
    }

    internal sealed class RootOpenException(IOException cause) : IOException("The selected directory could not be opened.", cause);

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);
#pragma warning restore SYSLIB1054
}
