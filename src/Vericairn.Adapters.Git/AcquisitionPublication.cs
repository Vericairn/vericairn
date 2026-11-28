// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Microsoft.Win32.SafeHandles;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class AcquisitionWorkingTree
{
    /// <summary>Creates missing ordinary directories without writing through a redirected parent.</summary>
    internal static void CreateDirectories(string root, string path)
    {
        string[] names = RelativeNames(root, path, allowRoot: true);
        using OpenedDirectory directory = OpenUnredirectedRoot(root);
        Create(directory, 0);

        void Create(OpenedDirectory parent, int index)
        {
            if (index == names.Length) return;
            using OpenedDirectory child = parent.OpenOrCreateDirectory(names[index], UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Create(child, index + 1);
        }
    }

    /// <summary>Writes a new file without overwriting a name another process already owns.</summary>
    internal static void WriteNew(string root, string path, Stream bytes) => AtParent(root, path, (parent, leaf) =>
    {
        using SafeFileHandle file = parent.CreateFile(leaf, UnixFileMode.UserRead | UnixFileMode.UserWrite, exactMode: true);
        try
        {
            using var stream = new FileStream(file, FileAccess.Write);
            bytes.CopyTo(stream);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            file.Dispose();
            try { parent.Remove(leaf); }
            catch (IOException) { /* Keep the original write failure. */ }
            throw;
        }
    });

    /// <summary>Publishes an existing regular staging file by an atomic move beneath the same selected root.</summary>
    internal static void Move(string root, string from, string to, bool overwrite)
    {
        string[] sourceNames = RelativeNames(root, from, allowRoot: false);
        string[] targetNames = RelativeNames(root, to, allowRoot: false);
        using OpenedDirectory directory = OpenUnredirectedRoot(root);
        AtParent(directory, sourceNames, (source, oldLeaf) =>
            AtParent(directory, targetNames, (target, newLeaf) => source.Move(oldLeaf, target, newLeaf, overwrite)));
    }

    /// <summary>Removes a staging file from the selected root. An already-moved file is absent.</summary>
    internal static void RemoveFile(string root, string path) =>
        AtParent(root, path, (parent, leaf) => parent.Remove(leaf));

    private static void AtParent(string root, string path, Action<OpenedDirectory, string> action)
    {
        string[] names = RelativeNames(root, path, allowRoot: false);
        using OpenedDirectory directory = OpenUnredirectedRoot(root);
        AtParent(directory, names, action);
    }

    private static void AtParent(OpenedDirectory directory, string[] names, Action<OpenedDirectory, string> action)
    {
        Enter(directory, 0);

        void Enter(OpenedDirectory parent, int index)
        {
            if (index == names.Length - 1)
            {
                action(parent, names[index]);
                return;
            }

            using OpenedDirectory child = parent.OpenDirectory(names[index]);
            Enter(child, index + 1);
        }
    }
}
