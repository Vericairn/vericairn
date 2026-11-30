// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Workers;

/// <summary>An opaque identifier for the worker's home in this estate, shared by its local clones.</summary>
internal static class WorkerInstallation
{
    internal static string? ReadOrCreate(string home, string estate)
    {
        string directory = Path.Combine(home, "estates", estate);
        string path = Path.Combine(directory, "worker-installation");
        try
        {
            if (!File.Exists(path))
            {
                string lockRoot = Path.Combine(directory, "worker-installation-lock");
                // This lock is shared by clones using the same home and separate from their record write locks.
                using var publication = WorkingTreeLock.For(lockRoot, "local-only", Path.Combine(lockRoot, "installation"), home);
                publication.Wait = TimeSpan.FromSeconds(2);
                string lockDirectory = Path.GetDirectoryName(publication.LockPath)!;
                if (new DirectoryInfo(directory).LinkTarget is not null || new DirectoryInfo(lockRoot).LinkTarget is not null
                    || new DirectoryInfo(lockDirectory).LinkTarget is not null || new FileInfo(publication.LockPath).LinkTarget is not null)
                    return null;
                OwnerOnlyState.CreateDirectory(lockDirectory, home);

                using WorkingTreeLock.Hold held = publication.Enter();
                if (new FileInfo(path).LinkTarget is not null || Directory.Exists(path)) return null;
                if (!File.Exists(path))
                {
                    string id = Guid.NewGuid().ToString("N");
                    string temporary = path + "." + id + ".tmp";
                    try
                    {
                        OwnerOnlyState.WriteAllBytes(temporary, Encoding.UTF8.GetBytes(id));
                        File.Move(temporary, path);
                    }
                    finally
                    {
                        File.Delete(temporary);
                    }
                }
            }

            return new FileInfo(path) is { Length: 32, LinkTarget: null } ? ValidId(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The display leaves the machine unknown; its identity is not an admission or custody input.
            return null;
        }
    }

    internal static string? ValidId(string? value) =>
        Guid.TryParseExact(value, "N", out Guid parsed) && parsed != Guid.Empty ? parsed.ToString("N") : null;
}
