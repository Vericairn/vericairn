// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using Vericairn.Runtime.Providers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

/// <summary>Copies only ordinary files into a private directory for Git to inspect.</summary>
internal static partial class AcquisitionWorkingTree
{
    internal const long MaximumWorkingFileBytes = 64L * 1024 * 1024;
    private const long MaximumWorkingBytes = 512L * 1024 * 1024;
    // Untracked content is copied only within a budget of its own, so build outputs never use up the budget tracked files need;
    // past it an untracked file keeps only its name.
    private const long MaximumUntrackedBytes = 64L * 1024 * 1024;
    private const long MaximumObjectBytes = 4L * 1024 * 1024 * 1024;
    private const int MaximumEntries = 100_000;
    private const int MaximumDepth = 128;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    /// <summary>Takes a bounded snapshot without giving Git a path to the original tree.</summary>
    internal static void Copy(string root, string destination, Func<string, bool>? include = null, bool workingTree = true)
        => CopyFrom(root, root, destination, include, workingTree);

    /// <summary>
    /// Copies a directory reached through the selected acquisition boundary. A file <paramref name="withholdable"/> names (an
    /// untracked one, whose name is all Git's status reads) that is not a single-link regular file, or would exceed a limit, is
    /// written as an empty placeholder of the same name and added to <paramref name="withheld"/> instead of refusing the copy.
    /// </summary>
    internal static void CopyFrom(string root, string source, string destination, Func<string, bool>? include = null, bool workingTree = false,
        Func<string, bool>? withholdable = null, ISet<string>? withheld = null)
    {
        var watch = Stopwatch.StartNew();
        int entries = 0;
        long totalBytes = 0;
        long untrackedBytes = 0;
        long maximumBytes = workingTree ? MaximumWorkingBytes : MaximumObjectBytes;
        long maximumFileBytes = workingTree ? MaximumWorkingFileBytes : MaximumObjectBytes;
        byte[] buffer = new byte[64 * 1024];
        string current = ".";
        string kind = workingTree ? "working tree" : "Git metadata";
        try
        {
            string[] names = RelativeNames(root, source, allowRoot: true);
            using OpenedDirectory start = OpenUnredirectedRoot(root);
            Directory.CreateDirectory(destination);
            Enter(start, names, 0);
            CheckTime();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            string detail = error is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException
                ? "the entry is unavailable." : error.Message;
            if (!workingTree && error is HardLinkedFileException)
                detail += " Its files are shared through hard links with another local clone, made from it or it from another: remove that clone, or replace this one with an independent clone made with git clone --no-hardlinks, and retry.";
            throw new ProviderRefusedException($"Could not read the {kind} at {Display(current)}: {detail}", error);
        }

        void Enter(OpenedDirectory directory, string[] names, int index)
        {
            if (index == names.Length)
            {
                Visit(directory, destination, string.Empty, 0);
                return;
            }

            current = string.Join('/', names.AsSpan(0, index + 1).ToArray());
            CheckTime();
            using OpenedDirectory child = directory.OpenDirectory(names[index]);
            Enter(child, names, index + 1);
        }

        void Visit(OpenedDirectory directory, string target, string prefix, int depth)
        {
            CheckTime();
            if (depth >= MaximumDepth) throw new IOException("the directory depth exceeds the acquisition limit.");
            if (workingTree && depth > 0)
            {
                current = prefix + ".git";
                // Detect a populated submodule or nested repository before copying any of its children.
                if (directory.HasEntry(".git")) throw new IOException("nested Git administration or a submodule is outside this working-tree read.");
            }
            foreach (string leaf in directory.Names())
            {
                current = prefix + leaf;
                CheckTime();
                if (++entries > MaximumEntries) throw new IOException("the entry count exceeds the acquisition limit.");
                if (workingTree && string.Equals(leaf, ".git", StringComparison.OrdinalIgnoreCase))
                {
                    if (depth != 0) throw new IOException("nested Git administration or a submodule is outside this working-tree read.");
                    continue;
                }
                if (!SafeName(leaf)) throw new IOException("the file name cannot be resolved safely.");
                if (include?.Invoke(current) == false) continue;

                string next = Path.Combine(target, leaf);
                bool mayWithhold = withholdable?.Invoke(current) == true;
                Entry info;
                try
                {
                    info = directory.Classify(leaf);
                }
                catch (IOException) when (mayWithhold)
                {
                    // A link or reparse point is never followed; an untracked one keeps only its name.
                    Withhold(next);
                    continue;
                }

                if (info.Type == DirectoryMode)
                {
                    using var child = directory.OpenDirectory(leaf);
                    Directory.CreateDirectory(next);
                    Visit(child, next, current + "/", depth + 1);
                    continue;
                }

                if (mayWithhold && (info.Type != RegularMode || info.Links != 1))
                {
                    // Never opened: a special file, link or hard-linked file that is untracked keeps only its name.
                    Withhold(next);
                    continue;
                }

                SafeFileHandle file;
                int mode;
                try
                {
                    file = directory.OpenFile(leaf, info, out mode);
                }
                catch (IOException) when (mayWithhold)
                {
                    // Windows reports a file's link count only once it is open: an untracked hard-linked file keeps only its name.
                    Withhold(next);
                    continue;
                }

                using (file)
                {
                using var source = new FileStream(file, FileAccess.Read, bufferSize: 1);
                long budget = mayWithhold ? MaximumUntrackedBytes - untrackedBytes : maximumBytes - totalBytes;
                if (source.Length > maximumFileBytes || source.Length > budget)
                {
                    if (!mayWithhold) throw new IOException("the file size exceeds the acquisition limit.");
                    Withhold(next);
                    continue;
                }

                long copied = 0;
                bool grew = false;
                using (var output = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    while (true)
                    {
                        CheckTime();
                        int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, Math.Min(maximumFileBytes - copied, budget - copied) + 1));
                        if (read == 0) break;
                        copied += read;
                        if (copied > maximumFileBytes || copied > budget)
                        {
                            if (!mayWithhold) throw new IOException("the file grew beyond the acquisition limit.");
                            grew = true;
                            break;
                        }

                        output.Write(buffer, 0, read);
                    }
                }

                if (grew)
                {
                    File.Delete(next);
                    Withhold(next);
                    continue;
                }

                if (mayWithhold) untrackedBytes += copied;
                else totalBytes += copied;
                }
                CheckTime();
                if (!OperatingSystem.IsWindows() && (mode & 0x40) != 0)
                    File.SetUnixFileMode(next, File.GetUnixFileMode(next) | UnixFileMode.UserExecute);
            }
        }

        void CheckTime()
        {
            if (watch.Elapsed >= Deadline) throw new IOException("the acquisition deadline expired.");
        }

        void Withhold(string next)
        {
            using (new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            withheld?.Add(current);
        }
    }

    /// <summary>Opens a single-link regular file through directories anchored to the specified root.</summary>
    internal static SafeFileHandle OpenRegular(string root, string path)
        => OpenRegularCore(root, path, missingOk: false)!;

    /// <summary>Returns null only for a missing entry. A present link or unreadable entry is refused.</summary>
    internal static SafeFileHandle? TryOpenRegular(string root, string path)
        => OpenRegularCore(root, path, missingOk: true);

    private static SafeFileHandle? OpenRegularCore(string root, string path, bool missingOk)
    {
        string[] names = RelativeNames(root, path, allowRoot: false);
        using OpenedDirectory directory = OpenUnredirectedRoot(root);
        try { return Open(directory, 0); }
        catch (Exception error) when (missingOk && error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The Git entry {Display(string.Join('/', names))} could not be opened safely.", error);
        }

        SafeFileHandle Open(OpenedDirectory parent, int index)
        {
            string name = names[index];
            Entry info = parent.Classify(name);
            if (index == names.Length - 1) return parent.OpenFile(name, info, out _);
            if (info.Type != DirectoryMode) throw new IOException("the parent is not an ordinary directory.");
            using OpenedDirectory child = parent.OpenDirectory(name);
            return Open(child, index + 1);
        }
    }

    private static string[] RelativeNames(string root, string path, bool allowRoot)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string relative = Path.GetRelativePath(root, Path.GetFullPath(path, root));
        if (allowRoot && relative == ".") return [];
        string[] names = relative.Split(Path.DirectorySeparatorChar);
        return !Path.IsPathRooted(relative) && names.Length < MaximumDepth && names.All(SafeName)
            ? names : throw new IOException($"The Git entry {Display(relative)} is outside the acquisition boundary or has an unsafe name.");
    }

    // Validate the index spelling before any Git command compares paths against a physical working tree.
    internal static bool IsIndexPath(string path) => !Path.IsPathRooted(path) && path.Split('/').All(SafeIndexComponent);

    private static bool SafeIndexComponent(string name)
    {
        if (!SafeName(name)) return false;
        // HFS can treat invisible Unicode format controls as absent in a path component.
        string significant = OperatingSystem.IsMacOS() ? string.Concat(name.Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)) : name;
        if (significant is "" or "." or ".." || significant.Equals(".git", StringComparison.OrdinalIgnoreCase)) return false;
        if (!OperatingSystem.IsWindows()) return true;
        string device = significant.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return device is not ("GIT~1" or "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            && !(device.Length == 4 && device[..3] is "COM" or "LPT" && "123456789¹²³".Contains(device[3]));
    }

    private static string Display(string path) => System.Text.Json.JsonSerializer.Serialize(path);
}
