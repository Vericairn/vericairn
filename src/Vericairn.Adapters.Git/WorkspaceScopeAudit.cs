// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Records.Estate;
using static Vericairn.Records.Processes.RegularFileHandle;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

/// <summary>A scope observation, not a sandbox or an attribution of who made a concurrent edit.</summary>
internal static class WorkspaceScopeAudit
{
    // Keep the existing wire field so an already captured observation remains readable.
    private const string GuardFingerprintField = "GuardHash";

    internal static string? GuardFingerprint(WorkspaceSnapshot snapshot)
    {
        if (snapshot.ProviderMetadata is not { } metadata) return null;
        if (!metadata.TryGetValue(GuardFingerprintField, out JsonElement fingerprint)
            && !metadata.TryGetValue("guardHash", out fingerprint)) return null;
        return fingerprint.ValueKind == JsonValueKind.String ? fingerprint.GetString() : null;
    }

    internal static TimeSpan Deadline { get; } = TimeSpan.FromSeconds(30);

    public static WorkspaceSnapshot Capture(string workspace) => WorkspaceScopeProbe.Capture(workspace, Deadline);

    internal static WorkspaceSnapshot CaptureLocal(string workspace, TimeSpan deadline, string? branch = null, string? baseline = null, string? gitDirectory = null, bool includeGit = false,
        string? startExclude = null, bool checkInstructionBoundaries = false, Func<string, string>? instructionLookup = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var runFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        string? problem = null;
        string? instructionProblem = null;
        string? guardFingerprint = null;
        string? boundary = null;
        string? identity = null;
        string? head = null;
        var watch = Stopwatch.StartNew();
        var committed = new HashSet<string>(StringComparer.Ordinal);
        WorkspaceScopeFiles? exclusions = null;
        long bytes = 0;
        try
        {
            if (!Path.Exists(Path.Combine(workspace, ".git")))
            {
                return new WorkspaceSnapshot(files, "The workspace repository identity is unavailable; assignment scope is unverified.");
            }

            identity = DirectoryIdentity(workspace);
            if (checkInstructionBoundaries) boundary = WorkspacePaths.Canonical(workspace);
            if (branch is not null) guardFingerprint = GitWorktreeWorkspaces.WorkspaceGuardFingerprint(workspace, deadline - watch.Elapsed);
            try
            {
                if (branch is null) gitDirectory = WorkspaceGitScope.DirectoryOf(workspace);
                else head = WorkspaceGitScope.Changes(gitDirectory, branch, baseline, deadline - watch.Elapsed, committed);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
            {
                problem = "The committed workspace inventory is unavailable; assignment scope is unverified.";
            }
            // Refusal cleanup still needs every byte, including ignored work and Git state. Settlement
            // excludes ignored output before opening it, and uses only isolated Git configuration.
            if (!includeGit)
            {
                try
                {
                    exclusions = branch is null ? new WorkspaceScopeFiles(workspace, gitDirectory!, deadline - watch.Elapsed)
                        : new WorkspaceScopeFiles(workspace, gitDirectory!, baseline ?? string.Empty, startExclude, deadline - watch.Elapsed);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException or ArgumentException)
                {
                    problem ??= "The workspace ignore inventory is unavailable; assignment scope is unverified.";
                }
            }
            using OpenedDirectory workspaceDirectory = OpenUnredirectedRoot(workspace, windowsRelativeEntries: true);
            Visit(workspaceDirectory, workspace, "");
            if (boundary is not null && instructionProblem is null) CheckAncestors(boundary);
            // Excluded output is not inventoried, but a repository there still needs its own audit.
            long searched = 0;
            foreach (string excluded in exclusions?.IgnoredDirectories ?? [])
            {
                if (SearchExcluded(workspaceDirectory, excluded.Split('/'), 0, ref searched))
                {
                    problem = "A submodule or nested repository needs a separate scope audit; assignment scope is incomplete.";
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            problem = "The worker could not read the whole workspace inventory; assignment scope is incomplete.";
        }

        // Retention needs an independently complete committed audit and the same physical workspace.
        try
        {
            if (identity != DirectoryIdentity(workspace))
            {
                head = null;
                problem ??= "The workspace changed identity during its inventory.";
            }
        }
        catch (IOException)
        {
            head = null;
            problem ??= "The workspace identity is unavailable after its inventory.";
        }

        return new WorkspaceSnapshot(files, problem, identity, gitDirectory, committed.Order(StringComparer.Ordinal).ToArray())
        {
            InstructionProblem = instructionProblem, Head = head, RunFiles = runFiles, ExcludeHash = branch is null ? exclusions?.ExcludeHash : null,
            IgnoreChanges = branch is null ? null : exclusions?.Changed,
            ProviderMetadata = guardFingerprint is null ? null : new() { [GuardFingerprintField] = JsonSerializer.SerializeToElement(guardFingerprint) },
        };

        // A names-only search of excluded output, bounded like the inventory; links are not followed.
        bool SearchExcluded(OpenedDirectory parent, string[] names, int index, ref long count)
        {
            if (index == names.Length) return NestedRepository(parent, ref count);
            string leaf = names[index];
            if (!EstateFiles.SafeEstateName(leaf)) throw new IOException("The nested repository search found an unsafe name.");
            using OpenedDirectory child = parent.OpenDirectory(leaf);
            return SearchExcluded(child, names, index + 1, ref count);
        }

        bool NestedRepository(OpenedDirectory directory, ref long count)
        {
            foreach (string leaf in directory.Names())
            {
                if (++count > 1_000_000 || watch.Elapsed >= deadline) throw new IOException("The nested repository search reached its work or time limit.");
                if (leaf == ".git") return true;
                if (!EstateFiles.SafeEstateName(leaf)) throw new IOException("The nested repository search found an unsafe name.");
                try
                {
                    if (directory.Classify(leaf).Type != DirectoryMode) continue;
                    using OpenedDirectory child = directory.OpenDirectory(leaf);
                    if (NestedRepository(child, ref count)) return true;
                }
                catch (LinkRefusedException) { } // Excluded links do not lead to another workspace repository.
            }
            return false;
        }

        void CheckDeadline()
        {
            if (watch.Elapsed >= deadline || files.Count + runFiles.Count >= 100_000 || bytes >= 1024L * 1024 * 1024)
            {
                throw new IOException("The scope audit reached its work or time limit.");
            }
        }

        void Visit(OpenedDirectory parent, string directory, string prefix)
        {
            CheckDeadline();
            bool checkAliases = includeGit && !prefix.StartsWith(".git/", StringComparison.OrdinalIgnoreCase);
            Dictionary<string, string>? instructions = null;
            foreach (string leaf in parent.Names())
            {
                CheckDeadline();
                string path = Path.Combine(directory, leaf);
                string name = prefix + leaf;
                bool runFile = exclusions?.RunFile(name) == true;
                // Keep the two exported fingerprints for refusal cleanup, outside the settlement inventory.
                if (exclusions?.Excludes(name) == true && name != ".vericairn" && !runFile) continue;
                if (leaf == ".git" && !includeGit)
                {
                    if (prefix.Length > 0)
                    {
                        problem = "A submodule or nested repository needs a separate scope audit; assignment scope is incomplete.";
                    }

                    continue;
                }

                Dictionary<string, string> inventory = runFile ? runFiles : files;
                if (!Relative(name) || name.Contains('\ufffd', StringComparison.Ordinal))
                {
                    problem = "An inventory name could not be decoded losslessly or safely; assignment scope is incomplete.";
                    continue;
                }

                string? instruction = checkAliases ? RepositoryInstructionReview.CanonicalName(leaf) : null;
                if (instruction is not null)
                {
                    instructions ??= new(StringComparer.Ordinal);
                    if (!instructions.TryAdd(instruction, leaf)) InstructionMismatch(name);
                }

                try
                {
                    Entry entry = parent.Classify(leaf);
                    if (entry.Type == DirectoryMode)
                    {
                        if (includeGit) inventory[name] = "directory";
                        using OpenedDirectory child = parent.OpenDirectory(leaf);
                        Visit(child, path, name + "/");
                    }
                    else
                    {
                        using SafeFileHandle handle = parent.OpenFile(leaf, entry, out int mode, singleLink: instruction is not null);
                        using var stream = new FileStream(handle, FileAccess.Read);
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        byte[] buffer = new byte[64 * 1024];
                        int read;
                        while ((read = stream.Read(buffer)) != 0)
                        {
                            bytes += read;
                            CheckDeadline();
                            hash.AppendData(buffer, 0, read);
                        }

                        string permissions = OperatingSystem.IsWindows() ? string.Empty : (mode & 0xfff).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        inventory[name] = permissions + ":" + Convert.ToHexString(hash.GetHashAndReset());
                    }
                }
                catch (LinkRefusedException)
                {
                    if (checkAliases && boundary is not null && instructionProblem is null)
                        CheckLink(path, name, boundary, instruction is not null);
                    inventory[name] = "link:" + Hash(Encoding.UTF8.GetBytes(parent.ReadLink(leaf) ?? "unreadable-link"));
                }
                catch (FileNotFoundException)
                {
                    // Deletions are represented by absence.
                }
                catch (DirectoryNotFoundException)
                {
                    // Deletions are represented by absence.
                }
            }

            if (!checkAliases) return;
            foreach (string canonical in RepositoryInstructionReview.CanonicalNames)
            {
                CheckDeadline();
                string? enumerated = instructions?.GetValueOrDefault(canonical);
                if (canonical == enumerated) continue;
                string lookup = canonical;
                if (instructionLookup is not null)
                {
                    string mapped = instructionLookup(Path.Combine(directory, canonical));
                    if (Path.GetDirectoryName(mapped) != directory) { InstructionMismatch(prefix + canonical); continue; }
                    lookup = Path.GetFileName(mapped);
                    if (!SafeName(lookup)) { InstructionMismatch(prefix + canonical); continue; }
                }

                // Ask the actual volume, whose case table and aliases can differ from our portable key.
                // A harness opening the canonical spelling must reach the enumerated instruction file.
                try
                {
                    if (!parent.HasEntry(lookup)) continue;
                    if (enumerated is not null)
                    {
                        using SafeFileHandle opened = parent.OpenFile(lookup, parent.Classify(lookup), out _);
                        using SafeFileHandle initial = parent.OpenFile(enumerated, parent.Classify(enumerated), out _);
                        if (SameFile(opened, initial)) continue;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A lookup that could not be verified remains a mismatch.
                }
                InstructionMismatch(prefix + canonical);
            }
        }

        void CheckLink(string path, string name, string root, bool instructionName)
        {
            string link = $"The prepared workspace link {JsonSerializer.Serialize(name)}";
            if (instructionName)
            {
                instructionProblem = link + " uses a repository instruction-file name. "
                    + "Rename it or replace it with a regular file in the reviewed commit. Correct any setup command that creates it, then prepare a fresh checkout.";
                return;
            }

            // Follow the complete chain to classify the target, without reading its content.
            FileAttributes attributes = FileAttributes.ReparsePoint;
            string reason;
            try
            {
                if (OperatingSystem.IsWindows()) attributes = File.GetAttributes(path);
                string target = WorkspacePaths.Canonical(path);
                FileAttributes targetAttributes = File.GetAttributes(target);
                if ((targetAttributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The resolved link target changed during inspection.");
                if (((attributes | targetAttributes) & FileAttributes.Directory) == 0) return;
                string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
                if (target == root || target.StartsWith(prefix, StringComparison.Ordinal)) return;
                reason = "resolves outside the workspace to a directory";
            }
            catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
            {
                // Windows stores a file/directory flag in its symlinks. POSIX dangling symlinks carry no target type.
                if (OperatingSystem.IsWindows() && (attributes & FileAttributes.Directory) == 0 && new FileInfo(path).LinkTarget is not null)
                    return;
                reason = "has a target whose type or location could not be verified";
            }
            instructionProblem = $"{link} {reason}. "
                + "Remove it or point it to an existing file or a directory inside the workspace. Correct any setup command that creates it, then prepare a fresh checkout.";
        }

        void CheckAncestors(string root)
        {
            int scanned = 0;
            string? directory = Path.GetDirectoryName(root);
            try
            {
                string home = VericairnHome.Path();
                if (Directory.Exists(home)) home = WorkspacePaths.Canonical(home);
                for (; directory is not null; directory = Path.GetDirectoryName(directory))
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                    {
                        CheckDeadline();
                        if (++scanned > 100_000) throw new IOException("The ancestor inventory reached its work limit.");
                        if (!RepositoryInstructionReview.IsInstruction(Path.GetFileName(entry))) continue;
                        AncestorInstruction(entry);
                        return;
                    }
                    foreach (string canonical in RepositoryInstructionReview.CanonicalNames)
                    {
                        CheckDeadline();
                        string lookup = Path.Combine(directory, canonical);
                        if (!Path.Exists(lookup)) continue;
                        AncestorInstruction(lookup);
                        return;
                    }

                    // A configured workspace root outside the active home has a different ancestor chain.
                    if (directory == home) return;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
            {
                instructionProblem = $"The prepared workspace's instruction files could not be checked in workspace ancestor {JsonSerializer.Serialize(directory)}. "
                    + "Make the ancestor readable or choose a workspace root with a readable ancestry.";
            }
        }

        void AncestorInstruction(string path) =>
            instructionProblem = $"The instruction file {JsonSerializer.Serialize(path)} in a workspace ancestor is outside the reviewed commit. "
                + "Move it out of the workspace's ancestry or choose a workspace root without ancestor instruction files.";

        void InstructionMismatch(string name) => instructionProblem ??=
            $"The prepared workspace's instruction files differ from the reviewed commit at {JsonSerializer.Serialize(name)}. "
            + "Rename or remove the conflicting file and commit the fix. Correct any setup command that creates the conflicting name.";
    }

    internal static string DirectoryIdentity(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using SafeFileHandle handle = CreateFileW(ExtendedWindowsPath(Path.GetFullPath(path)), 0, 7, 0, 3, 0x02200000, 0); // BACKUP_SEMANTICS | OPEN_REPARSE_POINT
            byte[] identity = new byte[24]; // FILE_ID_INFO: volume serial number and 128-bit file id.
            if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out FileTag tag, 8)
                || (tag.Attributes & (0x400u | 0x10u)) != 0x10u
                || !GetFileIdentity(handle, 18, identity, identity.Length))
            {
                throw new IOException("The physical workspace identity is unavailable.");
            }

            return Hash(identity);
        }

        // On x64 macOS the plain lstat symbol is the legacy 32-bit-inode call, whose layout differs; take the 64-bit-inode one there,
        // as RegularFileHandle does for its stat calls, so the offsets below hold on every supported platform.
        byte[] stat = new byte[256];
        int status = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64 ? LstatMac(path, stat) : lstat(path, stat);
        if (status != 0 || (BitConverter.ToUInt16(stat, ModeOffset()) & 0xf000) != 0x4000)
        {
            throw new IOException("The physical workspace is not an ordinary directory.");
        }

        // Darwin's device is 32 bits; Linux's is 64. The inode starts at offset eight on supported 64-bit platforms.
        return Hash(stat.Take(OperatingSystem.IsMacOS() ? 4 : 8).Concat(stat.Skip(8).Take(8)).ToArray());
    }

    private static int ModeOffset()
    {
        if (OperatingSystem.IsMacOS())
        {
            return 4;
        }

        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => 16,
            Architecture.X64 => 24,
            _ => throw new IOException("The scope observer cannot classify files on this architecture."),
        };
    }

    internal static string ExtendedWindowsPath(string full) => RegularFileHandle.ExtendedWindowsPath(full);

#pragma warning disable SYSLIB1054
#pragma warning disable CA2101
    [DllImport("libc", SetLastError = true)] private static extern int lstat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] stat);
    [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)] private static extern int LstatMac([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] stat);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileTag info, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileIdentity(SafeFileHandle handle, int kind, [Out] byte[] info, int size);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054
    [StructLayout(LayoutKind.Sequential)] private struct FileTag { public uint Attributes, Tag; }

    public static RunScope Compare(WorkspaceSnapshot before, WorkspaceSnapshot after, IReadOnlyList<string> permitted, TimeSpan? deadline = null) =>
        Compare(before, after, permitted, [], deadline);

    /// <summary>
    /// Compares the workspace before and after with the permitted patterns less the brief's exclusions (from 0.9.4, CODE-73): a changed path
    /// that matches an exclusion is outside, whatever pattern also matches it.
    /// </summary>
    public static RunScope Compare(WorkspaceSnapshot before, WorkspaceSnapshot after, IReadOnlyList<string> permitted, IReadOnlyList<string> excluded, TimeSpan? deadline = null)
    {
        var watch = Stopwatch.StartNew();
        string[] changes = before.Files.Keys.Union(after.Files.Keys, StringComparer.Ordinal)
            .Where(path => before.Files.GetValueOrDefault(path) != after.Files.GetValueOrDefault(path))
            .Union(after.CommittedPaths ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string[] patterns = permitted.Select(PermittedPaths.Pattern).OfType<string>().ToArray();
        string[] exclusions = excluded.Select(PermittedPaths.Pattern).OfType<string>().ToArray();
        // A change to the rules that decide what settlement skips is never authorized by the brief's patterns.
        var outside = new List<string>(after.IgnoreChanges ?? []);
        changes = changes.Union(after.IgnoreChanges ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string? problem = before.Problem ?? after.Problem;
        if (before.Identity != after.Identity)
        {
            problem ??= "The physical workspace identity changed after launch; assignment scope is unverified.";
        }
        if (patterns.Length == 0)
        {
            problem ??= "The assignment declares no interpretable repository-relative permitted paths; no changed path is authorized by this audit.";
        }

        try
        {
            foreach (string path in changes.Except(after.IgnoreChanges ?? [], StringComparer.Ordinal))
            {
                CheckDeadline();
                bool allowed = false;
                foreach (string pattern in patterns)
                {
                    CheckDeadline();
                    if (Matches(path, pattern))
                    {
                        allowed = true;
                        break;
                    }
                }

                foreach (string exclusion in allowed ? exclusions : [])
                {
                    CheckDeadline();
                    if (Matches(path, exclusion))
                    {
                        allowed = false;
                        break;
                    }
                }

                if (!allowed)
                {
                    outside.Add(path);
                }
            }
        }
        catch (Exception exception) when (exception is TimeoutException or NotSupportedException)
        {
            problem ??= "The scope comparison reached its time or pattern-complexity limit; assignment scope is incomplete.";
        }

        return new RunScope(changes.Length, outside.Count, outside.Take(1000).Select(Display).ToArray(), problem);

        void CheckDeadline()
        {
            if (watch.Elapsed >= (deadline ?? Deadline))
            {
                throw new TimeoutException("The scope comparison reached its deadline.");
            }
        }
    }

    private static bool Matches(string path, string pattern) => PermittedPaths.Matches(path, pattern);

    internal static bool Relative(string path) => PermittedPaths.Relative(path);

    private static string Display(string path) => path.Length <= 500 && Regex.IsMatch(path, @"\A[A-Za-z0-9_./ @()+,=\-]+\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
        && !EstateChecks.Content("scope.txt", Encoding.UTF8.GetBytes(path)).HasErrors
        ? path : "path with unportable name, sha256:" + Hash(Encoding.UTF8.GetBytes(path));

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
