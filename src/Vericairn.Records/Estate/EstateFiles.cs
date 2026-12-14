// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.ExceptionServices;
using System.Text.Json;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Records.Estate;

/// <summary>A refusal identifies the entry in the clone, without describing its target.</summary>
internal sealed class EstatePathRefusedException(string path, string? reason = null)
    : IOException($"Refusing estate path {JsonSerializer.Serialize(path)}: {reason ?? "symbolic links and reparse points are not permitted."}")
{
    internal string Path { get; } = path;
    internal bool IsLink { get; } = reason is null;
}

/// <summary>Reads repository-relative files through pinned directories, without traversing links.</summary>
internal static partial class EstateFiles
{
    private static readonly string[] ProtectedTrees = ["estate", EstateLayout.ObjectsDirectory, EstateLayout.RecordsDirectory];

    private static readonly AsyncLocal<ReadScope?> Current = new();

    /// <summary>Holds the resolved directory for one operation, including any nested reads of the same root.</summary>
    internal static IDisposable Pin(string root)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return new ReadScope(KeepRoot(full) ?? new ReadRoot(full));
    }

    private static ReadRoot? KeepRoot(string full)
    {
        for (ReadScope? scope = Current.Value; scope is not null; scope = scope.Previous)
        {
            if (scope.Root.Path == full && scope.Root.TryKeep()) return scope.Root;
        }

        return null;
    }

    private sealed class ReadScope : IDisposable
    {
        internal ReadScope(ReadRoot root)
        {
            Root = root;
            Previous = Current.Value;
            Current.Value = this;
        }

        internal ReadRoot Root { get; }
        internal ReadScope? Previous { get; }

        public void Dispose()
        {
            Current.Value = Previous;
            Root.Release();
        }
    }

    // An embedded command can wait on an operation running on another thread. Its deadline can end the outer scope
    // first, so a nested operation keeps its own share of the handle until it actually finishes.
    private sealed class ReadRoot
    {
        private int users = 1;

        internal ReadRoot(string path)
        {
            Path = path;
            try { Directory = OpenRoot(path); }
            catch (Exception error) when (IsMissing(error)) { Missing = error; }
        }

        internal string Path { get; }
        internal OpenedDirectory? Directory { get; }
        internal Exception? Missing { get; }

        internal bool TryKeep()
        {
            int count = Volatile.Read(ref users);
            while (count > 0)
            {
                int previous = Interlocked.CompareExchange(ref users, count + 1, count);
                if (previous == count) return true;
                count = previous;
            }

            return false;
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref users) == 0) Directory?.Dispose();
        }
    }

    private static T AtRoot<T>(string root, Func<OpenedDirectory, T> read)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        ReadRoot? pinned = KeepRoot(full);
        if (pinned is null)
        {
            using OpenedDirectory directory = OpenRoot(full);
            return read(directory);
        }

        try { return pinned.Directory is { } held ? read(held) : throw pinned.Missing!; }
        finally { pinned.Release(); }
    }

    internal static bool IsProtected(string path) => ProtectedTrees.Contains(path.Split('/')[0], StringComparer.OrdinalIgnoreCase);

    internal static bool IsSafeRelativePath(string path) => path.Split('/').All(SafeEstateName);

    internal static IReadOnlyList<string> RootNames(string root)
    {
        try
        {
            return AtRoot(root, directory => directory.Names().Order(StringComparer.Ordinal).ToArray());
        }
        catch (LinkRefusedException) { throw new EstatePathRefusedException("."); }
    }

    internal static void ValidateTree(string root)
    {
        using IDisposable pin = Pin(root);
        foreach (string path in ProtectedTrees) Walk(root, path, recursive: true, static (_, _, _) => { });
    }

    internal static IReadOnlyList<string> EnumerateFiles(string root, string path, bool recursive = true, bool exactCase = false,
        Func<EstatePathRefusedException, bool>? reportLink = null)
    {
        var result = new List<string>();
        Walk(root, path, recursive, (relative, _, _) => result.Add(relative), exactCase, reportLink: reportLink);
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    // Callers that opt in to parallel traversal must be able to receive concurrent callbacks.
    internal static bool VisitFiles(string root, string path, Action<string, FileStream> read, Func<string, long, bool>? select = null,
        Predicate<string>? skipEntry = null, Func<EstatePathRefusedException, bool>? reportLink = null, bool parallel = false)
    {
        return Walk(root, path, recursive: true, (relative, parent, entry) =>
        {
            if (select is not null && !select(relative, entry.Length)) return;
            using FileStream stream = parent.OpenSharedRead(Path.GetFileName(relative), entry, out _);
            read(relative, stream);
        }, skipEntry: skipEntry, reportLink: reportLink, parallel: parallel);
    }

    // Each entry is classified in the pinned directory without following links. Open a data handle only when its bytes are needed.
    internal static void VisitFileMetadata(string root, string path, Action<string, long, long> visit) =>
        Walk(root, path, recursive: true, (relative, _, entry) => visit(relative, entry.Length, entry.LastWriteTicks));

    internal static void ReadChangedFiles(string root, string path, Func<string, long, long, bool> changed, Action<string, FileStream> read) =>
        Walk(root, path, recursive: true, (relative, parent, entry) =>
        {
            if (!changed(relative, entry.Length, entry.LastWriteTicks)) return;
            using FileStream stream = parent.OpenSharedRead(Path.GetFileName(relative), entry, out _);
            read(relative, stream);
        });

    internal static FileStream? TryOpen(string root, string path, bool exactCase = false, bool missingForDirectory = false, bool singleLink = false) =>
        Visit(root, path, (parent, leaf, entry) => missingForDirectory && entry.Type == DirectoryMode
            ? null : parent.OpenSharedRead(leaf, entry, out _, singleLink), exactCase);

    internal static bool Exists(string root, string path) => Visit(root, path, static (_, _, entry) => entry.Type == RegularMode);

    internal static bool EntryExists(string root, string path) => Visit(root, path, static (_, _, _) => true);

    internal static int? EntryType(string root, string path, bool exactCase = false) =>
        Visit<int?>(root, path, (_, _, entry) => entry.Type is RegularMode or DirectoryMode
            ? entry.Type : throw RefuseType(path), exactCase);

    internal static byte[]? TryReadAllBytes(string root, string path, bool exactCase = false, bool missingForDirectory = false)
    {
        using FileStream? file = TryOpen(root, path, exactCase, missingForDirectory);
        return file is null ? null : ReadAllBytes(file);
    }

    internal static byte[] ReadAllBytes(string root, string path) => ReadAllBytes(root, path, out _);

    internal static byte[] ReadAllBytes(string root, string path, out int unixMode)
    {
        int mode = 0;
        using FileStream? file = Visit(root, path, (parent, leaf, entry) => parent.OpenSharedRead(leaf, entry, out mode));
        unixMode = mode;
        return file is not null ? ReadAllBytes(file) : throw new FileNotFoundException($"The estate file {JsonSerializer.Serialize(path)} is absent.");
    }

    internal static byte[] ReadAllBytes(FileStream file)
    {
        long length = file.Length;
        if (length > Array.MaxLength) throw new IOException("The estate file is too large to read into memory.");
        byte[] bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static bool Walk(string root, string path, bool recursive, Action<string, OpenedDirectory, Entry> file, bool exactCase = false,
        Predicate<string>? skipEntry = null, Func<EstatePathRefusedException, bool>? reportLink = null, bool parallel = false)
    {
        return Visit(root, path, (parent, leaf, entry) =>
        {
            Descend(parent, leaf, entry, path, 0);
            return true;
        }, exactCase, reportLink: reportLink);

        void Descend(OpenedDirectory parent, string leaf, Entry entry, string relative, int depth, Func<bool>? stop = null)
        {
            if (stop?.Invoke() == true) return;
            try
            {
                if (entry.Type != DirectoryMode)
                {
                    if (entry.Type == RegularMode) file(relative, parent, entry);
                    else throw RefuseType(relative);
                    return;
                }

                if (depth == 128) throw new IOException($"The estate path {JsonSerializer.Serialize(relative)} exceeds the directory depth limit.");
                using OpenedDirectory child = parent.OpenDirectory(leaf);
                IEnumerable<string> names = child.Names().Order(StringComparer.Ordinal);
                if (parallel && depth == 0) VisitBranches(names.ToArray(), VisitChild);
                else
                {
                    foreach (string name in names)
                    {
                        if (stop?.Invoke() == true) break;
                        VisitChild(name, stop);
                    }
                }

                void VisitChild(string name, Func<bool>? stopBranch)
                {
                    string next = relative + "/" + name;
                    if (skipEntry?.Invoke(next) == true) return;
                    if (!SafeEstateName(name)) throw new IOException($"The estate path {JsonSerializer.Serialize(next)} has an unsafe name.");
                    try
                    {
                        Entry found = child.Classify(name);
                        if (recursive || found.Type != DirectoryMode) Descend(child, name, found, next, depth + 1, stopBranch);
                    }
                    catch (LinkRefusedException)
                    {
                        var refused = new EstatePathRefusedException(next);
                        if (reportLink?.Invoke(refused) != true) throw refused;
                    }
                    catch (Exception error) when (IsMissing(error)) { } // The child was removed after enumeration.
                }
            }
            catch (LinkRefusedException)
            {
                EstatePathRefusedException refused = RefuseLink(parent, leaf, relative);
                if (reportLink?.Invoke(refused) != true) throw refused;
            }
            catch (NonRegularFileException) { throw RefuseType(relative); }
        }
    }

    private static void VisitBranches(string[] names, Action<string, Func<bool>> visit)
    {
        // The caller keeps the directory handle alive until every worker has released its descendants.
        var failures = new ExceptionDispatchInfo?[names.Length];
        Parallel.For(0, names.Length, new ParallelOptions { MaxDegreeOfParallelism = 4, TaskScheduler = TaskScheduler.Default }, (index, loop) =>
        {
            try
            {
                // A later branch stops between entries after an earlier branch fails.
                visit(names[index], () => loop.LowestBreakIteration is long earlier && earlier < index);
            }
            catch (Exception error)
            {
                failures[index] = ExceptionDispatchInfo.Capture(error);
                loop.Break();
            }
        });
        // Report the same first failure as the serial walk, retaining its type and path.
        Array.Find(failures, static failure => failure is not null)?.Throw();
    }

    private static T? Visit<T>(string root, string path, Func<OpenedDirectory, string, Entry, T> read, bool exactCase = false,
        Func<OpenedDirectory, string, T>? readLink = null, Func<EstatePathRefusedException, bool>? reportLink = null)
    {
        string[] names = path.Split('/');
        if (!names.All(SafeEstateName)) throw new IOException($"The estate path {JsonSerializer.Serialize(path)} has an unsafe name.");
        try
        {
            return AtRoot(root, directory => Descend(directory, 0, string.Empty));
        }
        catch (LinkRefusedException) { throw new EstatePathRefusedException("."); }
        catch (Exception error) when (IsMissing(error)) { return default; }

        T? Descend(OpenedDirectory parent, int index, string prefix)
        {
            string name = names[index];
            string relative = prefix + name;
            try
            {
                if (exactCase && parent.Names().Any(alias => alias != name && string.Equals(alias, name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("A destination has a case alias.");
                Entry entry = parent.Classify(name);
                if (index == names.Length - 1) return read(parent, name, entry);
                if (entry.Type == RegularMode) throw new DirectoryNotFoundException();
                if (entry.Type != DirectoryMode) throw RefuseType(relative);
                using OpenedDirectory child = parent.OpenDirectory(name);
                return Descend(child, index + 1, relative + "/");
            }
            catch (LinkRefusedException)
            {
                if (index == names.Length - 1 && readLink is not null) return readLink(parent, name);
                EstatePathRefusedException refused = RefuseLink(parent, name, relative);
                if (reportLink?.Invoke(refused) == true) return default;
                throw refused;
            }
            catch (NonRegularFileException) { throw RefuseType(relative); }
        }
    }

    private static EstatePathRefusedException RefuseLink(OpenedDirectory parent, string leaf, string relative)
    {
        // A lookup on a case-insensitive volume may have matched another spelling. Report the entry as enumerated.
        try
        {
            string[] matches = parent.Names().Where(name => string.Equals(name, leaf, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 1) relative = relative[..^leaf.Length] + matches[0];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A failed listing does not change the refusal of the requested path.
        }
        return new EstatePathRefusedException(relative);
    }

    private static EstatePathRefusedException RefuseType(string path) => new(path, "not a regular file or directory.");

    // Estate paths are split on '/'. On Unix a colon or backslash in a component is a literal filename character.
    internal static bool SafeEstateName(string name) => OperatingSystem.IsWindows() ? SafeName(name)
        : name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\0', '\ufffd']) < 0;

    private static bool IsMissing(Exception error) => error is FileNotFoundException or DirectoryNotFoundException;
}
