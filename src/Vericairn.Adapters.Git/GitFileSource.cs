// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Hashing;
using Vericairn.Records.Processes;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>A pack selects its exact retained inputs through a read-only, candidate-commit file reader.</summary>
public delegate DocumentSourceSelection GitDocumentSelection(RecordEnvelope declaration, DocumentGeneratorDescriptor generator,
    string commit, Func<string, DocumentSourceSnapshot?> read);

/// <summary>
/// The software pack's source vericairn.software/git-file: a living document of another repository read at a commit from the
/// clone of that repository registered on this machine (vericairn sources clone), with the covered paths' identity taken from
/// git's own object ids at that commit. Every call is a read-only git command; nothing is fetched or changed.
/// </summary>
public sealed partial class GitFileSource : IDocumentSource
{
    private readonly GitDocumentSelection? select;
    private readonly Func<EstateModel, RecordEnvelope, string?> clone;

    /// <summary>Installs an optional pack-owned immutable input selector; no clone is discovered during rendering.</summary>
    public GitFileSource(GitDocumentSelection? selection = null) { select = selection; clone = Clone; }

    internal GitFileSource(string directory, GitDocumentSelection selection) { select = selection; clone = (_, _) => directory; }

    /// <summary>The source's name, as declarations name it.</summary>
    public const string Name = "vericairn.software/git-file";

    /// <inheritdoc />
    public string Id => Name;

    /// <inheritdoc />
    public int SnapshotVersion => DocumentGeneration.InterfaceVersion;

    /// <inheritdoc />
    public DocumentSourceSelection ReadSelection(EstateModel model, RecordEnvelope declaration, string commit, DocumentGeneratorDescriptor generator)
    {
        if (select is null || clone(model, declaration) is not { } directory)
            return new(DocumentGenerationStatus.Unavailable, [], commit, "The exact commit or installed source selector is unavailable.");
        using ViewLease lease = Lease(directory);
        if (lease.View is null || Tree(lease, directory, commit) is not { } tree)
            return new(DocumentGenerationStatus.Unavailable, [], commit, lease.Problem ?? "The exact commit or installed source selector is unavailable.");
        long total = 0;
        return select(declaration, generator, commit, path =>
        {
            if (!DocumentPatterns.IsSafeSourcePath(path) || !tree.TryGetValue(path, out (string Mode, string Id) entry) || entry.Mode is not ("100644" or "100755")
                || Blob(lease, directory, commit, path, entry.Id) is not { } bytes || (total += bytes.Length) > 64L * 1024 * 1024) return null;
            return DocumentSourceSnapshot.Content("file", path, EstateModel.BodyString(declaration, "repository") ?? "repository", path, ContentHash.Sha256(bytes), bytes);
        });
    }

    /// <inheritdoc />
    public DocumentFileInventory ReadInventory(EstateModel model, RecordEnvelope declaration, string commit)
    {
        if (clone(model, declaration) is not { } directory)
            return new(DocumentGenerationStatus.Unavailable, [], commit, "The complete candidate tree is unavailable.");
        using ViewLease lease = Lease(directory);
        if (lease.View is null || Tree(lease, directory, commit) is not { } tree)
            return new(DocumentGenerationStatus.Unavailable, [], commit, lease.Problem ?? "The complete candidate tree is unavailable.");
        var files = ImmutableArray.CreateBuilder<DocumentFile>();
        long total = 0;
        foreach ((string path, (string mode, string id)) in tree.Where(p => GeneratedDocumentContract.Owns(declaration, p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (mode is not ("100644" or "100755") || !DocumentPatterns.IsSafePath(path)
                || Blob(lease, directory, commit, path, id) is not { } bytes || bytes.Length > 1048576 || (total += bytes.Length) > 64L * 1024 * 1024)
                return new(DocumentGenerationStatus.Unavailable, [], commit, "A candidate member cannot be read as a bounded regular file.");
            files.Add(new(path, [.. bytes]));
        }
        return new(DocumentGenerationStatus.Success, files.ToImmutable(), commit, null);
    }

    // Each path's mode and object id at the exact commit, from its complete recursive listing; read once in an operation.
    private static Dictionary<string, (string Mode, string Id)>? Tree(ViewLease lease, string directory, string commit)
    {
        if (!Patterns.Commit.IsMatch(commit) || lease.View is not { } hardening) return null;
        byte[] bytes;
        if (lease.Reads is { } reads)
        {
            if (reads.Tree(directory, commit) is not { } listed) return null;
            bytes = listed;
        }
        else if (Text(hardening, directory, "rev-parse", "--verify", "--quiet", commit + "^{commit}") != commit
            || RunIsolated(hardening, directory, out bytes, "ls-tree", "-r", "-z", "--full-tree", commit) != 0) return null;
        var tree = new Dictionary<string, (string Mode, string Id)>(StringComparer.Ordinal);
        var portable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in new UTF8Encoding(false, true).GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = entry.IndexOf('\t');
            if (tab < 0 || tree.Count >= 100000) return null;
            string[] metadata = entry[..tab].Split(' ');
            string path = entry[(tab + 1)..];
            if (metadata.Length != 3 || !tree.TryAdd(path, (metadata[0], metadata[2])) || !portable.Add(path)) return null;
        }
        return tree;
    }

    // A regular member's bytes: within an operation by its object id, read once through the clone's batch; otherwise by path.
    private static byte[]? Blob(ViewLease lease, string directory, string commit, string path, string id)
    {
        if (lease.Reads is { } reads) return GitBlobBatch.IsObjectId(id) ? reads.Blob(directory, id) : null;
        return lease.View is { } hardening && RunIsolated(hardening, directory, out byte[] bytes, "cat-file", "blob", commit + ":" + path) == 0 ? bytes : null;
    }

    /// <inheritdoc />
    public string? Head(EstateModel model, RecordEnvelope declaration) => clone(model, declaration) is string directory ? Shared(directory, "head", "", () => Text(directory, "rev-parse", "--verify", "HEAD"),
        view => Text(view, directory, "rev-parse", "--verify", "HEAD")) : null;

    /// <inheritdoc />
    public string? Resolve(EstateModel model, RecordEnvelope declaration, string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        string[] arguments = ["rev-parse", "--verify", "--quiet", "--end-of-options", reference + "^{commit}"];
        return clone(model, declaration) is string directory ? Shared(directory, "resolve", reference, () => Text(directory, arguments), view => Text(view, directory, arguments)) : null;
    }

    /// <inheritdoc />
    public bool IsAncestor(EstateModel model, RecordEnvelope declaration, string ancestor, string descendant) =>
        this.clone(model, declaration) is string clone && Shared(clone, "ancestor", ancestor + "\0" + descendant,
            () => Ancestry(RunIsolated(clone, out _, "merge-base", "--is-ancestor", ancestor, descendant)),
            view => Ancestry(RunIsolated(view, clone, out _, "merge-base", "--is-ancestor", ancestor, descendant))) == "yes";

    // git answers 0 for an ancestor and 1 for none; anything else is unknown, which is never kept and reads as not an ancestor.
    private static string? Ancestry(int exit) => exit switch { 0 => "yes", 1 => "no", _ => null };

    /// <inheritdoc />
    public byte[]? Read(EstateModel model, RecordEnvelope declaration, string commit)
    {
        string? path = EstateModel.BodyString(declaration, "path");
        // A kept answer is copied for each caller, so no caller can change what the operation keeps.
        return this.clone(model, declaration) is string clone && path is not null && Shared(clone, "read", commit + ":" + path,
            () => RunIsolated(clone, out byte[] bytes, "cat-file", "blob", $"{commit}:{path}") == 0 ? bytes : null,
            view => RunIsolated(view, clone, out byte[] bytes, "cat-file", "blob", $"{commit}:{path}") == 0 ? bytes : null) is { } read ? [.. read] : null;
    }

    /// <inheritdoc />
    public string? Covered(EstateModel model, RecordEnvelope declaration, IReadOnlyList<string> paths, string commit)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (this.clone(model, declaration) is not string clone) return null;
        string key = commit + "\0" + string.Join('\0', paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        if (GitCommitReads.Current is { } reads) return Shared(reads, clone, "covered", key, view => Covered(view, clone, paths, commit));
        using GitHardening? own = OpenView(clone, out _);
        return Covered(own, clone, paths, commit);
    }

    private static string? Covered(GitHardening? hardening, string clone, IReadOnlyList<string> paths, string commit)
    {
        if (hardening is null || Text(hardening, clone, "rev-parse", "--verify", "--quiet", commit + "^{commit}") is null)
        {
            return null;
        }

        // Each path's object at the commit (a tree for a directory, a blob for a file), or absent; hashed in path order.
        var lines = new StringBuilder();
        foreach (string path in paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            lines.Append(path).Append('\t').Append(Text(hardening, clone, "rev-parse", "--verify", "--quiet", $"{commit}:{path}") ?? "absent").Append('\n');
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lines.ToString())));
    }

    /// <inheritdoc />
    public bool Exists(EstateModel model, RecordEnvelope declaration, string commit, string path) =>
        this.clone(model, declaration) is string clone && Shared(clone, "exists", commit + ":" + path,
            () => RunIsolated(clone, out _, "cat-file", "-e", $"{commit}:{path}") == 0 ? "yes" : null,
            view => RunIsolated(view, clone, out _, "cat-file", "-e", $"{commit}:{path}") == 0 ? "yes" : null) is not null;

    // A read outside an operation runs as before, in a view of its own. Within one it runs in the operation's view of the clone,
    // and its answer is kept for that view: the view is replaced once the clone's references move, so a kept answer about a
    // reference never outlives the references it read. An unavailable answer is never kept.
    private static T? Shared<T>(string clone, string kind, string key, Func<T?> alone, Func<GitHardening, T?> shared) where T : class =>
        GitCommitReads.Current is { } reads ? Shared(reads, clone, kind, key, shared) : alone();

    // Under the operation's lock, so the view cannot be retired while the read runs in it.
    private static T? Shared<T>(GitCommitReads reads, string clone, string kind, string key, Func<GitHardening, T?> shared) where T : class =>
        reads.Locked(() => reads.View(clone, out _) is { } view ? reads.Result((kind, view, key), () => shared(view), value => value is not null) : null);

    // The view a read runs in: the operation's, which it never disposes, or one of its own outside an operation.
    private readonly struct ViewLease(GitHardening? view, GitCommitReads? reads, string? problem) : IDisposable
    {
        internal GitHardening? View { get; } = view;

        internal GitCommitReads? Reads { get; } = reads;

        internal string? Problem { get; } = problem;

        public void Dispose()
        {
            if (Reads is null) View?.Dispose();
        }
    }

    private static ViewLease Lease(string clone)
    {
        if (GitCommitReads.Current is { } reads) return new(reads.View(clone, out string? problem), reads, problem);
        return new(OpenView(clone, out string? own), null, own);
    }

    private static string? Clone(EstateModel model, RecordEnvelope declaration)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(declaration);
        // A clone is registered under any revision of the repository's resource record.
        if (EstateModel.BodyString(declaration, "repository") is not string resource || model.Manifest?.Estate is not string estate || !model.ById.TryGetValue(resource, out RecordEnvelope? record))
        {
            return null;
        }

        return model.Chain(model.Latest(record)).Reverse().Select(id => RepositoryClones.Find(estate, id)).FirstOrDefault(c => c is not null && Directory.Exists(c));
    }

    private static string? Text(string clone, params string[] arguments) =>
        RunIsolated(clone, out byte[] output, arguments) == 0 && Encoding.UTF8.GetString(output).Trim() is { Length: > 0 } text ? text : null;

    private static string? Text(GitHardening hardening, string clone, params string[] arguments) =>
        RunIsolated(hardening, clone, out byte[] output, arguments) == 0 && Encoding.UTF8.GetString(output).Trim() is { Length: > 0 } text ? text : null;

    internal static GitHardening? OpenView(string clone, out string? problem)
    {
        GitHardening? hardening = null;
        try
        {
            hardening = GitHardening.Create();
            _ = hardening.Acquire(clone);
            problem = null;
            return hardening;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            hardening?.Dispose();
            problem = error is ProviderRefusedException ? error.Message : "The temporary Git view could not be opened.";
            return null;
        }
    }

    /// <summary>Runs one hardened git process in the clone with its own <see cref="GitHardening"/>; -1 when git could not run.</summary>
    internal static int RunIsolated(string clone, out byte[] output, params string[] arguments)
    {
        GitHardening hardening;
        try { hardening = GitHardening.Create(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            output = [];
            return -1;
        }

        using (hardening) return RunIsolated(hardening, clone, out output, arguments);
    }

    /// <summary>Runs one hardened git process in the clone under the caller's <see cref="GitHardening"/>; -1 when git could not run.</summary>
    internal static int RunIsolated(GitHardening hardening, string clone, out byte[] output, params string[] arguments)
    {
        try
        {
            ProcessStartInfo info = arguments[0] == "ls-files"
                ? WorkingStartInfo(clone, hardening, arguments)
                : StartInfo(clone, hardening, arguments);
            return Run(info, out output);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            output = [];
            return -1;
        }
    }

    /// <summary>
    /// Runs git as <see cref="StartInfo"/> prepared it, with the caller's additions, and reads its bounded output; -1 when git could not
    /// run. The hardening the start was prepared with must outlive this call.
    /// </summary>
    internal static int Run(ProcessStartInfo info, out byte[] output, Stream? input = null) => Run(info, out output, input, out _);

    /// <summary>Runs git with the same output and input bounds, distinguishing a timeout from another failure. Canceling stops git.</summary>
    internal static int Run(ProcessStartInfo info, out byte[] output, Stream? input, out bool timedOut, CancellationToken cancellationToken = default)
    {
        timedOut = false;
        try
        {
            if (input is not null)
            {
                info.RedirectStandardInput = true;
                info.StandardInputEncoding = new UTF8Encoding(false);
            }

            using Process process = Start(info);
            using CancellationTokenRegistration stop = cancellationToken.Register(() => GitChildren.End(process, TimeSpan.Zero));
            using var buffer = new MemoryStream();
            Task copy = CopyBounded(process.StandardOutput.BaseStream, buffer);
            Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            Task feed = input is null ? Task.CompletedTask : FeedInput(input, process.StandardInput);
            if (!process.WaitForExit(30_000))
            {
                timedOut = true;
                // Gone before the caller removes the view it read (FIX-212).
                GitChildren.End(process, TimeSpan.FromSeconds(5));
                output = [];
                return -1;
            }

            try { Task.WhenAll(copy, feed).GetAwaiter().GetResult(); }
            catch (IOException) { output = []; return -1; }
            _ = error.Result;
            output = buffer.ToArray();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            output = [];
            return -1;
        }
    }

    private static async Task FeedInput(Stream source, StreamWriter destination)
    {
        using (destination) await source.CopyToAsync(destination.BaseStream).ConfigureAwait(false);
    }

    // Every git process of this adapter starts from these exact arguments and environment: no shell, no replacement objects, no
    // lazy fetch, no optional locks, no ambient routing, no system, global or inherited command-line configuration, no transport,
    // and the repository's own program, pager and hooks settings overridden (GitHardening). The hardening's directory must outlive
    // the process.
    internal static ProcessStartInfo StartInfo(string clone, GitHardening hardening, IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(hardening);
        AcquisitionGitView view = hardening.Acquire(clone);
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = view.Directory };
        hardening.Apply(info, ["--git-dir=" + view.Directory, "--no-replace-objects", "-c", "core.quotepath=off", .. arguments]);
        return info;
    }

    internal static ProcessStartInfo WorkingStartInfo(string clone, GitHardening hardening, IEnumerable<string> arguments)
    {
        GitWorkingTree tree = hardening.AcquireWorkingTree(clone);
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        hardening.Apply(info, tree, ["--no-replace-objects", "-c", "core.quotepath=off", .. arguments]);
        return info;
    }

    /// <summary>Counts the git processes started in the current asynchronous flow while a test observes it; null otherwise.</summary>
    internal static readonly AsyncLocal<StrongBox<int>?> StartedProcesses = new();

    internal static Process Start(ProcessStartInfo info)
    {
        Process process = ProgramPath.Start(info) ?? throw new InvalidOperationException("git did not start.");
        // From 0.9.6 (FIX-212) no git process outlives this one.
        GitChildren.Contain(process);
        if (StartedProcesses.Value is { } started) Interlocked.Increment(ref started.Value);
        GitReadCounts.Started(info.ArgumentList, process);
        return process;
    }

    private static async Task CopyBounded(Stream input, Stream output)
    {
        byte[] buffer = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > 64L * 1024 * 1024) throw new IOException("The candidate input byte bound was exhausted.");
            await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
        }
    }
}
