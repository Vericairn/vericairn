// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>Creates a local branch and commits one verified record with its generated members. No remote, credential, hook or signing command is invoked.</summary>
public sealed class GitRecordCommitAdapter : IRecordCommitAdapter
{
    private const string RuntimeName = "Vericairn Runtime";
    private const string RuntimeAddress = "runtime@vericairn.invalid";
    private readonly Func<ProcessStartInfo, ProcessResult> run;

    /// <summary>Each local git process has bounded output and a thirty-second deadline.</summary>
    public GitRecordCommitAdapter() : this(info => BoundedProcess.Run(info, TimeSpan.FromSeconds(30))) { }

    internal GitRecordCommitAdapter(Func<ProcessStartInfo, ProcessResult> run) => this.run = run;

    /// <inheritdoc />
    public RecordCommitBasis Prepare(string directory) => Prepare(directory, new HashSet<string>(StringComparer.Ordinal));

    /// <inheritdoc />
    public RecordCommitBasis Prepare(string directory, IReadOnlySet<string> receipts)
    {
        ArgumentNullException.ThrowIfNull(receipts);
        // A relative prefix avoids confusing filesystem aliases with a directory inside the repository.
        if (Read(directory, "rev-parse", "--show-prefix").Trim().Length != 0)
            throw new ProviderRefusedException("The estate must be the repository root, not a directory inside another repository.");
        if (Read(directory, "rev-parse", "--is-shallow-repository").Trim() != "false")
            throw new ProviderRefusedException("The estate needs complete local history before recording an operator action.");
        string branch = Read(directory, "symbolic-ref", "--short", "HEAD").Trim();
        string head = Head(directory);
        Check(directory, branch, head, receipts);
        return new(branch, head);
    }

    /// <inheritdoc />
    public void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files) =>
        Branch(directory, basis, branch, files, new HashSet<string>(StringComparer.Ordinal));

    /// <inheritdoc />
    public void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(receipts);
        ValidateFiles(files);
        ValidBranch(directory, branch);
        string current = Read(directory, "symbolic-ref", "--short", "HEAD").Trim();
        if (current == branch) return; // Commit verifies the base, record bytes and every changed path on recovery.
        RequireBranch(directory, basis.Branch, basis.Head);
        RequireChanges(directory, receipts, files.Keys.ToHashSet(StringComparer.Ordinal));
        WithoutHooks(directory, "checkout", "-b", branch, basis.Head);
    }

    /// <inheritdoc />
    public string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts) =>
        Commit(directory, branch, basis, files, receipts, NoneCarried);

    /// <inheritdoc />
    public string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts, IReadOnlyDictionary<string, string> carried) =>
        Commit(directory, branch, basis, files, receipts, carried, []);

    /// <inheritdoc />
    public string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts,
        IReadOnlyDictionary<string, string> carried, IReadOnlyList<string> trailers)
    {
        ArgumentNullException.ThrowIfNull(trailers);
        if (trailers.Any(t => string.IsNullOrWhiteSpace(t) || t.Any(char.IsControl) || t != t.Trim()))
            throw new ProviderRefusedException("A required trailer is one line of text; nothing was committed.");
        ArgumentNullException.ThrowIfNull(receipts);
        string record = ValidateFiles(files);
        Dictionary<string, string> all = WithCarried(files, carried);
        string head = Head(directory);
        RequireBranch(directory, branch, head);
        RequireChanges(directory, receipts, head == basis ? all.Keys.ToHashSet(StringComparer.Ordinal) : null);
        if (head != basis)
        {
            Verify(directory, head, basis, files, carried);
            return head;
        }

        foreach ((string path, string byteHash) in all)
        {
            string file = Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar));
            for (FileSystemInfo? entry = new FileInfo(file); entry is not null && entry.FullName != Path.GetFullPath(directory); entry = new DirectoryInfo(Path.GetDirectoryName(entry.FullName)!))
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new ProviderRefusedException("The record and member paths must not traverse a symbolic link.");
            if (ContentHash.Sha256(File.ReadAllBytes(file)) != byteHash)
                throw new ProviderRefusedException("The signed record or generated member bytes changed before the commit.");
        }
        string[] paths = all.Keys.Order(StringComparer.Ordinal).ToArray();
        // --only names precisely the prepared record and members, and any carried trail records. Each record already carries its device signature.
        WithoutHooks(directory, ["add", "--intent-to-add", "--", .. paths]);
        string message = CommitMessage(record, carried.Count, trailers);
        WithoutHooks(directory, ["commit", "--only", "--no-gpg-sign", "--cleanup=verbatim", "-m", message, "--", .. paths]);
        head = Head(directory);
        Verify(directory, head, basis, files, carried);
        Check(directory, branch, head, receipts);
        return head;
    }

    /// <inheritdoc />
    public IReadOnlySet<string>? Untracked(string directory, IReadOnlySet<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var untracked = new HashSet<string>(StringComparer.Ordinal);
        if (paths.Count == 0) return untracked;
        string git = Path.Combine(directory, ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) return null;
        try
        {
            // The same reading of untracked files as the working-tree check: every untracked file under records/, ignored ones excepted.
            string status = Read(directory, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none", "--", EstateLayout.RecordsDirectory + "/");
            foreach (string entry in status.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (entry.Length > 3 && entry[..2] == "??" && paths.Contains(entry[3..])) untracked.Add(entry[3..]);
            return untracked;
        }
        catch (ProviderRefusedException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Check(string directory, string branch, string head, IReadOnlySet<string> receipts)
    {
        ArgumentNullException.ThrowIfNull(receipts);
        RequireBranch(directory, branch, head);
        RequireChanges(directory, receipts, null);
    }

    private void RequireBranch(string directory, string branch, string head)
    {
        ValidBranch(directory, branch);
        if (Head(directory) != head || Read(directory, "symbolic-ref", "--short", "HEAD").Trim() != branch
            || Read(directory, "rev-parse", "--verify", "refs/heads/" + branch).Trim() != head)
            throw new ProviderRefusedException("The operator action's branch or pinned head moved; restore that branch and head before resuming.");
        foreach (string state in new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "rebase-merge", "rebase-apply", "BISECT_LOG" })
        {
            string location = Read(directory, "rev-parse", "--git-path", state).Trim();
            string full = Path.IsPathRooted(location) ? location : Path.Combine(directory, location);
            if (File.Exists(full) || Directory.Exists(full))
                throw new ProviderRefusedException("Finish the repository's in-progress operation before recording an operator action.");
        }
    }

    private void RequireChanges(string directory, IReadOnlySet<string> receipts, HashSet<string>? files)
    {
        string status = Read(directory, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none");
        foreach (string entry in status.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Length < 4) throw new ProviderRefusedException("The working tree could not be inspected completely.");
            string path = entry[3..];
            if (entry[..2] == "??" && receipts.Contains(path)) continue;
            if (files?.Contains(path) == true && entry[..2] is "??" or " A" or "A " or "AM") continue;
            throw new ProviderRefusedException("The estate working tree holds other changes; settle them separately before resuming this action.");
        }
    }

    /// <inheritdoc />
    public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files) => Verify(directory, head, basis, files, NoneCarried);

    /// <inheritdoc />
    public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> carried)
    {
        ValidateFiles(files);
        Dictionary<string, string> all = WithCarried(files, carried);
        using GitHardening? view = GitFileSource.OpenView(directory, out _);
        if (view is null || !Patterns.Commit.IsMatch(head) || !Patterns.Commit.IsMatch(basis)
            || GitFileSource.RunIsolated(view, directory, out byte[] parents, "rev-list", "--parents", "-n", "1", head) != 0
            || Encoding.UTF8.GetString(parents).TrimEnd('\n') != head + " " + basis
            || GitFileSource.RunIsolated(view, directory, out byte[] paths, "diff-tree", "--no-commit-id", "--name-only", "--no-renames", "--ignore-submodules=none", "-r", "-z", basis, head) != 0
            || !MatchesPaths(paths, all.Keys)
            || all.Any(file => GitFileSource.RunIsolated(view, directory, out byte[] entry, "ls-tree", head, "--", file.Key) != 0
                || !entry.AsSpan().StartsWith("100644 blob "u8)
                || GitFileSource.RunIsolated(view, directory, out byte[] blob, "cat-file", "blob", head + ":" + file.Key) != 0
                || ContentHash.Sha256(blob) != file.Value))
            throw new ProviderRefusedException("The branch does not contain exactly the original signed record, its generated members and any carried trail records on its pinned base; inspect it before resuming.");
    }

    private static bool MatchesPaths(byte[] paths, IEnumerable<string> expected)
    {
        var names = new HashSet<string>(expected, StringComparer.Ordinal);
        try
        {
            return new UTF8Encoding(false, true).GetString(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries).All(names.Remove)
                && names.Count == 0;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool HasRuntimeCommitMetadata(string directory, string head, string recordPath, int carriedCount, IReadOnlyList<string> trailers)
    {
        if (!Patterns.Commit.IsMatch(head) || GitFileSource.RunIsolated(directory, out byte[] bytes, "cat-file", "-p", head) != 0)
            return false;
        try
        {
            string commit = new UTF8Encoding(false, true).GetString(bytes);
            int separator = commit.IndexOf("\n\n", StringComparison.Ordinal);
            if (separator < 0) return false;
            string[] headers = commit[..separator].Split('\n');
            string identity = RuntimeName + " <" + RuntimeAddress + ">";
            return headers.Length == 4 && headers[0].StartsWith("tree ", StringComparison.Ordinal)
                && headers[1].StartsWith("parent ", StringComparison.Ordinal)
                && IdentityMatches(headers[2], "author " + identity) && IdentityMatches(headers[3], "committer " + identity)
                && (commit[(separator + 2)..] == CommitMessage(recordPath, carriedCount, trailers) + "\n"
                    || commit[(separator + 2)..] == CommitMessage(recordPath, carriedCount, trailers, earlier: true) + "\n");
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        static bool IdentityMatches(string header, string expected) => header.StartsWith(expected, StringComparison.Ordinal)
            && Regex.IsMatch(header[expected.Length..], @"^ [0-9]+ [+-][0-9]{4}$");
    }

    /// <inheritdoc />
    string? IRecordCommitAdapter.PrepareCommitMessage(string recordPath, int carriedCount, IReadOnlyList<string> trailers) =>
        CommitMessage(recordPath, carriedCount, trailers);

    /// <inheritdoc />
    string? IRecordCommitAdapter.ReadCommitMessage(string directory, string head)
    {
        if (!Patterns.Commit.IsMatch(head) || GitFileSource.RunIsolated(directory, out byte[] bytes, "cat-file", "commit", head) != 0)
            return null;
        try
        {
            string commit = new UTF8Encoding(false, true).GetString(bytes);
            int separator = commit.IndexOf("\n\n", StringComparison.Ordinal);
            return separator >= 0 ? commit[(separator + 2)..] : null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // What it carries can be the trail of earlier actions or a scan of the history. Earlier versions, whose action can go on here, called each a trail record.
    private static string CommitMessage(string record, int carriedCount, IReadOnlyList<string> trailers, bool earlier = false) =>
        "Record operator action " + Path.GetFileNameWithoutExtension(record)
        + (carriedCount == 0 ? string.Empty : earlier ? $" and carry {carriedCount} trail {(carriedCount == 1 ? "record" : "records")} of earlier actions"
            : $" and carry {carriedCount} earlier {(carriedCount == 1 ? "record" : "records")}")
        + (trailers.Count == 0 ? string.Empty : "\n\n" + string.Join('\n', trailers));

    // No replacement objects, and reading the index never starts an fsmonitor hook program.
    private static readonly string[] Isolation = ["--no-replace-objects", "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false",
        "-c", "i18n.commitEncoding=UTF-8"];

    private static readonly IReadOnlyDictionary<string, string> NoneCarried = new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly string NoGrafts = Path.Combine(Path.GetTempPath(), "vericairn-no-grafts-" + Guid.NewGuid().ToString("N"), "grafts");

    // The action's own record and members with the carried trail records of earlier actions: each carried path a canonical record path
    // with its byte hash, none of them the action's own files.
    private static Dictionary<string, string> WithCarried(IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> carried)
    {
        ArgumentNullException.ThrowIfNull(carried);
        var all = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach ((string path, string byteHash) in carried)
        {
            if (!path.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal) || !path.EndsWith(".json", StringComparison.Ordinal)
                || !DocumentPatterns.IsSafePath(path) || !ContentHash.IsValid(byteHash)
                || all.Keys.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
                throw new ProviderRefusedException("Carried trail records are canonical record paths with byte hashes, apart from the action's own files.");
            all.Add(path, byteHash);
        }
        return all;
    }

    private static string ValidateFiles(IReadOnlyDictionary<string, string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        string[] records = files.Keys.Where(path => path.StartsWith("records/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal)).ToArray();
        if (records.Length != 1 || files.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count
            || files.Any(file => !DocumentPatterns.IsSafePath(file.Key) || !ContentHash.IsValid(file.Value)
                || file.Key != records[0] && !Patterns.DocumentPath.IsMatch(file.Key)))
            throw new ProviderRefusedException("The commit requires one canonical record and its exact generated document paths and byte hashes.");
        return records[0];
    }

    private string Head(string directory)
    {
        string head = Read(directory, "rev-parse", "--verify", "HEAD").Trim();
        return Patterns.Commit.IsMatch(head) ? head : throw new ProviderRefusedException("The repository needs an exact committed head.");
    }

    private void ValidBranch(string directory, string branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-')) throw new ProviderRefusedException("A named local branch is required.");
        Read(directory, "check-ref-format", "refs/heads/" + branch);
    }

    private void WithoutHooks(string directory, params string[] arguments)
    {
        // An empty temporary hooks directory also prevents checkout and index-change hooks, including on Windows.
        string hooks = Path.Combine(Path.GetTempPath(), "vericairn-record-hooks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hooks);
        try { Read(directory, arguments[0] == "commit", ["-c", "core.hooksPath=" + hooks, .. arguments]); }
        finally { Directory.Delete(hooks); }
    }

    private string Read(string directory, params string[] arguments) => Read(directory, false, arguments);

    private string Read(string directory, bool authorRecord, string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in Isolation.Concat(arguments)) info.ArgumentList.Add(argument);
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (authorRecord)
        {
            info.Environment["GIT_AUTHOR_NAME"] = RuntimeName;
            info.Environment["GIT_AUTHOR_EMAIL"] = RuntimeAddress;
            info.Environment["GIT_COMMITTER_NAME"] = RuntimeName;
            info.Environment["GIT_COMMITTER_EMAIL"] = RuntimeAddress;
        }
        // The clone's info/grafts would rewrite the parents the recovered-commit check reads, as replace objects would; grafts are read
        // from a file that never exists instead, as the checked push's reads do (FIX-137).
        info.Environment["GIT_GRAFT_FILE"] = NoGrafts;
        ProcessResult result = run(info);
        if (result.Outcome != ProcessOutcome.Exited || result.ExitCode != 0)
            throw new ProviderRefusedException("The local git step did not complete. Inspect the retained branch and rerun the same operator command; its existing commit will be verified before any retry.");
        return result.StandardOutput;
    }
}
