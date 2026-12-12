// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>
/// From 0.9.6 (FIX-212): one operation's reads of registered clones. Every temporary Git view copies the clone's object store, so an
/// operation that opened one, and listed the same tree again, for every account over a pinned commit spent most of its time there.
/// Within an operation (<see cref="OperationReads"/>) each clone gets one view, each exact commit is resolved and its recursive tree
/// listed once, and each blob is read once through one batch process; the results are keyed by clone and commit or object id, which
/// name immutable content. The clone's references are stamped before the view copies them: once they move (a commit, a checkout, a
/// fetch), even during the copy, the operation's next read opens a fresh view and removes the old one at once, so nothing answers
/// from before the change, a commit made during the operation is found, and at most one copy of each clone exists. Every read
/// through a view runs under the operation's lock. Outside an operation nothing is shared and each read opens its own view, as
/// before.
/// </summary>
internal sealed class GitCommitReads : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, GitHardening> views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> stamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GitBlobBatch?> batches = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Clone, string Commit), bool> resolved = [];
    private readonly HashSet<(GitHardening View, string Commit)> missing = [];
    private readonly Dictionary<(string Clone, string Commit), byte[]> trees = [];
    private readonly Dictionary<(string Clone, string Id), byte[]> blobs = [];
    private readonly Dictionary<object, object?> results = [];
    private bool disposed;

    /// <summary>The calling operation's reads, or null outside an operation.</summary>
    internal static GitCommitReads? Current => OperationReads.Open?.Shared(typeof(GitCommitReads), () => new GitCommitReads());

    /// <summary>
    /// The operation's view of the clone, acquired once; null when no view can be opened, with the reason in
    /// <paramref name="problem"/>. The view belongs to the operation: callers never dispose it.
    /// </summary>
    internal GitHardening? View(string clone, out string? problem)
    {
        lock (gate)
        {
            problem = null;
            if (views.TryGetValue(clone, out GitHardening? view))
            {
                // The view copied the clone's references when it was opened; once they move (a commit, a checkout, a fetch), the
                // operation's later reads go through a fresh view, so a reference never answers from before the change.
                AcquisitionGitView acquired = view.Acquire(clone);
                if (stamps.TryGetValue(clone, out string? stamp) && stamp is not null && References(acquired.Administration, acquired.Common) == stamp)
                    return view;
                Release(clone);
            }
            if (disposed) return null;
            // The stamp is taken before the copy: a reference that moves while the copy runs no longer matches it, so the next
            // read opens a fresh view.
            string? before = null;
            Action<string, string>? outer = AcquisitionGitView.BeforeCopy.Value;
            AcquisitionGitView.BeforeCopy.Value = (administration, common) => before = References(administration, common);
            try { view = GitFileSource.OpenView(clone, out problem); }
            finally { AcquisitionGitView.BeforeCopy.Value = outer; }
            if (view is null) return null;
            views[clone] = view;
            stamps[clone] = before;
            return view;
        }
    }

    /// <summary>Runs <paramref name="read"/> under the operation's lock, so no view it reads through is retired while it runs.</summary>
    internal T Locked<T>(Func<T> read)
    {
        lock (gate) return read();
    }

    /// <summary>
    /// The state of the clone's references as the file system shows it: HEAD's bytes, and the size and modification time of the
    /// packed references and of each loose reference. Null when it cannot be read, which never matches, so no view is reused.
    /// </summary>
    internal static string? References(string administration, string common)
    {
        try
        {
            var text = new StringBuilder();
            foreach (string directory in new[] { administration, common }.Distinct(StringComparer.Ordinal))
            {
                string head = Path.Combine(directory, "HEAD");
                text.Append(directory).Append('\0').Append(File.Exists(head) ? File.ReadAllText(head) : "-").Append('\0');
                Stamp(text, Path.Combine(directory, "packed-refs"));
                string refs = Path.Combine(directory, "refs");
                if (!Directory.Exists(refs)) continue;
                foreach (string file in Directory.EnumerateFiles(refs, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                    Stamp(text, file);
            }
            return ContentHash.Sha256(Encoding.UTF8.GetBytes(text.ToString()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }

        static void Stamp(StringBuilder text, string path)
        {
            var file = new FileInfo(path);
            text.Append(path).Append('\0');
            if (file.Exists) text.Append(file.Length).Append(' ').Append(file.LastWriteTimeUtc.Ticks);
            text.Append('\n');
        }
    }

    // Retires the clone's view and removes its copy at once: every read through a view runs under the operation's lock, so none is
    // in flight, and a long operation keeps at most one copy of each clone.
    private void Release(string clone)
    {
        if (batches.Remove(clone, out GitBlobBatch? batch)) batch?.Dispose();
        if (views.Remove(clone, out GitHardening? stale)) stale.Dispose();
        stamps.Remove(clone);
    }

    /// <summary>True when the exact commit resolves in the clone; asked of git once per operation.</summary>
    internal bool Resolves(string clone, string commit)
    {
        lock (gate)
        {
            if (resolved.TryGetValue((clone, commit), out bool known)) return known;
            if (View(clone, out _) is not { } view) return false;
            // A commit the view does not hold is missing for as long as the view serves: a commit made since moves the clone's
            // references, and the next read then opens a fresh view, which is asked again.
            if (missing.Contains((view, commit))) return false;
            bool found = Resolve(view, clone, commit);
            if (found) resolved[(clone, commit)] = true;
            else missing.Add((view, commit));
            return found;
        }
    }

    /// <summary>The commit's complete recursive tree listing (<c>ls-tree -r -z --full-tree</c>), read once; null when unavailable.</summary>
    internal byte[]? Tree(string clone, string commit)
    {
        lock (gate)
        {
            if (trees.TryGetValue((clone, commit), out byte[]? known)) return known;
            byte[]? tree = Resolves(clone, commit) && View(clone, out _) is { } view &&
                GitFileSource.RunIsolated(view, clone, out byte[] listing, "ls-tree", "-r", "-z", "--full-tree", commit) == 0 ? listing : null;
            if (tree is not null) trees[(clone, commit)] = tree;
            return tree;
        }
    }

    /// <summary>
    /// A copy of one blob's exact bytes, read once through the clone's batch process; null when it cannot be read as a bounded blob,
    /// in which case the batch process has ended and the next read starts another. An oversized blob is never kept.
    /// </summary>
    internal byte[]? Blob(string clone, string id, long maximumBytes = GitBlobBatch.MaximumBlobBytes)
    {
        lock (gate)
        {
            // Each caller gets its own copy, so no caller can change what the operation keeps.
            if (blobs.TryGetValue((clone, id), out byte[]? known)) return known.LongLength <= maximumBytes ? [.. known] : null;
            if (View(clone, out _) is not { } view) return null;
            if (!batches.TryGetValue(clone, out GitBlobBatch? batch) || batch is null) batches[clone] = batch = GitBlobBatch.Start(clone, view);
            byte[]? bytes = batch?.Read(id, maximumBytes);
            if (bytes is null)
            {
                batches.Remove(clone);
                batch?.Dispose();
                return null;
            }
            blobs[(clone, id)] = bytes;
            return [.. bytes];
        }
    }

    /// <summary>
    /// A derived result the operation keeps under <paramref name="key"/>, which must name every pinned input it depends on. Only a
    /// result <paramref name="keep"/> accepts is kept (an unavailable read is asked again), and every result is kept without it.
    /// </summary>
    internal T Result<T>(object key, Func<T> read, Func<T, bool>? keep = null)
    {
        lock (gate)
        {
            if (results.TryGetValue(key, out object? known) && known is T held) return held;
            T value = read();
            if (!disposed && (keep is null || keep(value))) results[key] = value;
            return value;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (GitBlobBatch? batch in batches.Values) batch?.Dispose();
            foreach (GitHardening view in views.Values) view.Dispose();
            batches.Clear();
            views.Clear();
            stamps.Clear();
            trees.Clear();
            resolved.Clear();
            missing.Clear();
            blobs.Clear();
            results.Clear();
        }
    }

    private static bool Resolve(GitHardening view, string clone, string commit) =>
        GitFileSource.RunIsolated(view, clone, out byte[] bytes, "rev-parse", "--verify", "--quiet", commit + "^{commit}") == 0
        && Encoding.UTF8.GetString(bytes).Trim() == commit;
}

/// <summary>What a test observes of the git reads made on its flow: temporary views opened and recursive tree listings by commit.</summary>
internal sealed class GitReadCounts
{
    /// <summary>The counts of the current asynchronous flow while a test observes it; null otherwise.</summary>
    internal static readonly AsyncLocal<GitReadCounts?> Observed = new();

    private int views;

    /// <summary>Temporary Git views (vericairn-git-&lt;id&gt; directories) opened.</summary>
    internal int Views => Volatile.Read(ref views);

    /// <summary>Recursive full-tree listings started, by the commit listed.</summary>
    internal ConcurrentDictionary<string, int> TreeReads { get; } = new(StringComparer.Ordinal);

    internal static void View()
    {
        if (Observed.Value is { } counts) Interlocked.Increment(ref counts.views);
    }

    /// <summary>Every git process started on the observed flow, so a test can check that each has exited.</summary>
    internal ConcurrentBag<int> Processes { get; } = [];

    internal static void Started(IList<string> arguments, Process process)
    {
        if (Observed.Value is not { } counts) return;
        counts.Processes.Add(process.Id);
        int command = arguments.IndexOf("ls-tree");
        if (command < 0 || !arguments.Skip(command).Contains("-r")) return;
        int full = arguments.IndexOf("--full-tree");
        if (full > command && full + 1 < arguments.Count) counts.TreeReads.AddOrUpdate(arguments[full + 1], 1, (_, count) => count + 1);
    }
}
