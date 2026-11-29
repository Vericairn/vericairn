// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Records.Estate;

internal static partial class EstateFiles
{
    internal static bool ReportInCloneLoadLink(string root, EstatePathRefusedException refused, FindingList findings)
    {
        if (!refused.IsLink || IsProtected(refused.Path) || !ResolvesInside(root, refused.Path)) return false;
        if (!findings.Any(finding => finding.Code == "estate.link" && finding.Location == refused.Path))
        {
            findings.Warning("estate.link", refused.Path, "A symbolic link or junction inside the clone was not read. Use a regular file or directory.");
        }

        return true;
    }

    private static bool ResolvesInside(string root, string path)
    {
        // Resolve link text ourselves. No OS lookup is allowed to follow a link or leave the pinned directory, even
        // if a target would eventually lead back into the clone. A dangling, looping or unsupported link is refused.
        using IDisposable pin = Pin(root);
        var pending = new LinkedList<string>(path.Split('/'));
        var resolved = new List<string>();
        int links = 0;
        try
        {
            while (pending.First is { } next)
            {
                string name = next.Value;
                pending.RemoveFirst();
                if (name is "" or ".") continue;
                if (name == "..")
                {
                    if (resolved.Count == 0) return false;
                    resolved.RemoveAt(resolved.Count - 1);
                    continue;
                }

                if (!SafeEstateName(name) || resolved.Count == 128) return false;
                resolved.Add(name);
                string relative = string.Join('/', resolved);
                (int type, string? target) = Visit<(int, string?)>(root, relative,
                    static (_, _, entry) => (entry.Type, null),
                    readLink: static (parent, leaf) => (0, parent.ReadLink(leaf)));
                if (target is null)
                {
                    if (type != DirectoryMode && (type != RegularMode || pending.Count != 0)) return false;
                    continue;
                }

                if (++links > 40) return false;
                resolved.RemoveAt(resolved.Count - 1);
                if (Path.IsPathRooted(target))
                {
                    if (!Path.IsPathFullyQualified(target) || !TryMakeRelative(root, target, out target)) return false;
                    resolved.Clear();
                }

                if (OperatingSystem.IsWindows()) target = target.Replace('\\', '/');
                string[] components = target.Split('/');
                for (int i = components.Length - 1; i >= 0; i--) pending.AddFirst(components[i]);
            }

            return links != 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryMakeRelative(string root, string target, out string relative)
    {
        relative = string.Empty;
        string? physical = AtRoot(root, directory => directory.PhysicalPath());
        if (physical is null) return false;
        if (OperatingSystem.IsMacOS()) target = ResolveMacSystemAlias(target);
        if (OperatingSystem.IsWindows())
        {
            target = ExtendedWindowsPath(target.Replace('/', '\\'));
            physical = ExtendedWindowsPath(physical);
        }

        physical = Path.TrimEndingDirectorySeparator(physical);
        if (Path.TrimEndingDirectorySeparator(target) == physical) return true;
        string prefix = Path.EndsInDirectorySeparator(physical) ? physical : physical + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, StringComparison.Ordinal)) return false;
        relative = target[prefix.Length..];
        return true;
    }
}
