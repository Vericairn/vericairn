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
        handle = directory.CreateFile(name, UnixFileMode.UserRead | UnixFileMode.UserWrite, renameWhileOpen: true);
        try { identity = FileIdentity(handle); }
        catch
        {
            handle.Dispose();
            directory.Remove(name);
            throw;
        }
    }

    internal bool Held => !handle.IsClosed && (OperatingSystem.IsWindows() || OwnsEntry());

    internal void Prepare(string commit)
    {
        RandomAccess.Write(handle, Encoding.ASCII.GetBytes(commit + "\n"), fileOffset: 0);
        RandomAccess.FlushToDisk(handle);
    }

    internal void Place(bool replaceLooseRef)
    {
        directory.MoveHeldFile(handle, name, leaf, overwrite: replaceLooseRef);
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
