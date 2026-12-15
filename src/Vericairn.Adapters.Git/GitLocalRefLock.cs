// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Microsoft.Win32.SafeHandles;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

/// <summary>The files ref backend's exclusive lock in an already opened repository directory.</summary>
internal sealed class GitLocalRefLock : IDisposable
{
    private readonly OpenedDirectory directory;
    private readonly string leaf;
    private readonly string name;
    private readonly string identity;
    private readonly SafeFileHandle handle;
    private bool published;

    internal GitLocalRefLock(OpenedDirectory directory, string leaf)
    {
        this.directory = directory;
        this.leaf = leaf;
        name = leaf + ".lock";
        handle = directory.CreateFile(name, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        try { identity = FileIdentity(handle); }
        catch
        {
            handle.Dispose();
            directory.Remove(name);
            throw;
        }
    }

    internal bool Held => !handle.IsClosed && (OperatingSystem.IsWindows() || OwnsEntry());

    internal void Place(string commit, bool replaceLooseRef, Func<bool> otherLocksHeld)
    {
        using (var contents = new FileStream(handle, FileAccess.Write))
        {
            contents.Write(Encoding.ASCII.GetBytes(commit + "\n"));
            contents.Flush(flushToDisk: true);
        }
        // All writes use the pinned directory. On Windows the retained directory handle also
        // prevents path replacement. An absent ref gets an exclusive rename.
        if (!OwnsEntry() || !otherLocksHeld()) throw new IOException("A receiving repository ref lock was lost.");
        directory.Move(name, directory, leaf, overwrite: replaceLooseRef);
        published = true;
    }

    private bool OwnsEntry()
    {
        try
        {
            using SafeFileHandle current = directory.OpenFile(name, directory.Classify(name), out _);
            return FileIdentity(current) == identity;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        handle.Dispose();
        if (!published && OwnsEntry()) directory.Remove(name);
    }
}
