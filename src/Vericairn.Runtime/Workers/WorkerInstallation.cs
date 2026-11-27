// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Signing;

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
                OwnerOnlyState.CreateDirectory(directory, home);
                string id = Guid.NewGuid().ToString("N");
                string temporary = path + "." + id + ".tmp";
                try
                {
                    OwnerOnlyState.WriteAllBytes(temporary, Encoding.UTF8.GetBytes(id));
                    File.Move(temporary, path);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Another worker published the installation's identifier first.
                }
                finally
                {
                    File.Delete(temporary);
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
