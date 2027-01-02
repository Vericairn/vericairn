// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitCommandAdapter : ISourceHeadFiles
{
    /// <inheritdoc />
    public IReadOnlySet<string>? IgnoredEstateEntries(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        // Do not discover an enclosing repository for a non-Git estate. A gitfile also admits linked worktrees.
        string git = Path.Combine(root, ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) return null;
        string[] candidates = Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).OfType<string>()
            .Where(name => !EstateLayout.AllowedTopLevel.Contains(name)).Order(StringComparer.Ordinal).ToArray();
        var ignored = new HashSet<string>(StringComparer.Ordinal);
        if (candidates.Length == 0) return ignored;

        if (Observe(root, git, "ls-files", "--cached", "-z") is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } tracked
            || tracked.StandardOutput.Length > 0 && !tracked.StandardOutput.EndsWith('\0')) return null;
        ProcessResult caseSetting = Observe(root, git, "config", "--bool", "--get", "core.ignorecase");
        if (caseSetting is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 or 1 }
            || caseSetting.ExitCode == 0 && caseSetting.StandardOutput.Trim() is not ("true" or "false")) return null;
        StringComparer comparer = caseSetting.StandardOutput.Trim() == "true" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var trackedRoots = tracked.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(path => path.Split('/')[0]).ToHashSet(comparer);
        foreach (string name in candidates)
        {
            // check-ignore can match a directory even when some of its children are tracked.
            if (trackedRoots.Contains(name)) continue;
            ProcessResult result = Observe(root, git, "check-ignore", "--quiet", "--", "./" + name);
            if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 or 1 }) return null;
            if (result.ExitCode == 0) ignored.Add(name);
        }
        return ignored;
    }

    /// <inheritdoc />
    public RecordDeletions? DeletedRecordFiles(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        string git = Path.Combine(root, ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) return null;
        if (Observe(root, git, "rev-parse", "--is-shallow-repository") is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } shallow) return null;
        if (shallow.StandardOutput.Trim() == "true") return new RecordDeletions(true, []);
        // Merges are compared with each parent, so a deletion made while resolving a merge is listed too; the log runs newest first.
        if (Observe(root, git, "-c", "core.quotePath=false", "log", "-m", "--no-renames", "--diff-filter=D", "--name-only", "--format=commit %H", "--", EstateLayout.RecordsDirectory + "/")
            is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } log) return null;
        var deleted = new Dictionary<string, string>(StringComparer.Ordinal);
        string? commit = null;
        foreach (string line in log.StandardOutput.Split('\n'))
        {
            string text = line.TrimEnd('\r');
            if (text.StartsWith("commit ", StringComparison.Ordinal)) commit = text["commit ".Length..].Trim();
            else if (commit is not null && text.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal)) deleted.TryAdd(text, commit);
        }

        return new RecordDeletions(false, [.. deleted.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new RecordDeletion(d.Key, d.Value))]);
    }

    /// <inheritdoc />
    public RecordOrigins? RecordFileOrigins(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        string git = Path.Combine(root, ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) return null;
        if (Observe(root, git, "rev-parse", "--is-shallow-repository") is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } shallow) return null;
        if (shallow.StandardOutput.Trim() == "true") return new RecordOrigins(true, new Dictionary<string, string>(StringComparer.Ordinal));
        // The log runs newest first, so the last commit seen adding a path is the oldest that did.
        if (Observe(root, git, "-c", "core.quotePath=false", "log", "--no-renames", "--diff-filter=A", "--name-only", "--format=commit %H %cI", "--", EstateLayout.RecordsDirectory + "/")
            is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 } log) return null;
        var added = new Dictionary<string, string>(StringComparer.Ordinal);
        var addedAt = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        string? commit = null;
        DateTimeOffset? committed = null;
        foreach (string line in log.StandardOutput.Split('\n'))
        {
            string text = line.TrimEnd('\r');
            if (text.StartsWith("commit ", StringComparison.Ordinal))
            {
                string[] parts = text["commit ".Length..].Trim().Split(' ', 2);
                commit = parts[0];
                committed = parts.Length == 2 && DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at.ToUniversalTime() : null;
            }
            else if (commit is not null && text.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal))
            {
                added[text] = commit;
                if (committed is { } at) addedAt[text] = at;
                else addedAt.Remove(text);
            }
        }

        return new RecordOrigins(false, added) { AddedAt = addedAt };
    }

    /// <inheritdoc />
    public EstateMainLine? MainLine(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        string git = Path.Combine(root, ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) return null;
        const string remote = "refs/remotes/origin/";
        var candidates = new List<string>();
        if (Observe(root, git, "symbolic-ref", "--quiet", remote + "HEAD") is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } origin &&
            origin.StandardOutput.Trim() is { } named && named.StartsWith(remote, StringComparison.Ordinal) && named.Length > remote.Length && named != remote + "HEAD")
            candidates.Add(named[remote.Length..]);
        candidates.Add("main");
        candidates.Add("master");
        foreach (string branch in candidates.Distinct(StringComparer.Ordinal))
        {
            if (Observe(root, git, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch + "^{commit}") is { Outcome: ProcessOutcome.Exited, ExitCode: 0 } tip &&
                tip.StandardOutput.Trim() is { Length: 40 or 64 } commit && commit.All(char.IsAsciiHexDigitLower))
                return new EstateMainLine(branch, commit);
        }

        return null;
    }

    /// <inheritdoc />
    public byte[]? FileAtCommit(string root, string commit, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(commit);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (commit.Length is not (40 or 64) || !commit.All(char.IsAsciiHexDigitLower) || !CommitFilePath(path)) return null;
        try
        {
            using GitHardening? hardening = GitFileSource.OpenView(root, out _);
            if (hardening is null) return null;
            string prefix = CommitPathPrefix(hardening, hardening.Acquire(root).Root, root);
            return GitFileSource.RunIsolated(hardening, root, out byte[] bytes, "cat-file", "blob", commit + ":" + prefix + path) == 0 ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException) { return null; }
    }

    SourceHeadFiles? ISourceHeadFiles.ReadFilesAtHead(string root, IReadOnlyList<string> paths)
    {
        if (AcquisitionGitView.FindRoot(root) is not { } repository) return null;

        using GitHardening hardening = Harden();
        // In a linked worktree, a submodule or beside a separate Git folder, .git is a file. Git says which folders it stands for.
        // Only this read follows them outside the operator boundary.
        (string Administration, string Common)? folders = null;
        if (new FileInfo(Path.Combine(repository, ".git")) is { Exists: true, LinkTarget: null })
            folders = Locate(hardening, repository, root, "--git-dir", "--git-common-dir") is [{ Length: > 0 } administration, { Length: > 0 } common]
                ? (administration, common)
                : throw new ProviderRefusedException("Git could not find the folders that the repository's .git file names.");
        AcquisitionGitView view = hardening.Acquire(root, folders);
        string prefix = CommitPathPrefix(hardening, view.Root, root);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (Git(hardening, view.Directory, out string head, "rev-parse", "--verify", "--quiet", "HEAD^{commit}") != 0)
        {
            // show-ref also returns 1 for a malformed loose ref. Only an absent branch can be unborn.
            if (Git(hardening, view.Directory, out string branch, "symbolic-ref", "--quiet", "--no-recurse", "HEAD") == 0
                && branch.Trim() is string reference && reference.StartsWith("refs/heads/", StringComparison.Ordinal)
                && Git(hardening, view.Directory, out _, "check-ref-format", reference) == 0
                && !Path.Exists(Path.Combine(view.Directory, reference))
                && Git(hardening, view.Directory, out _, "show-ref", "--verify", "--quiet", reference) == 1)
                return new SourceHeadFiles(null, files);

            throw new ProviderRefusedException("Git could not read the checked-out commit.");
        }

        string commit = head.Trim();
        if (!WorkspaceGitScope.ObjectId(commit))
            throw new ProviderRefusedException("Git did not return an exact id for the checked-out commit.");

        foreach (string path in paths)
        {
            if (!CommitFilePath(path)) throw new ProviderRefusedException($"The pin path {path} cannot be read as a repository-relative file.");
            string name = prefix + path;
            if (Git(hardening, view.Directory, out string entry, "ls-tree", "-z", "--full-tree", commit, "--", ":(literal)" + name) != 0)
                throw new ProviderRefusedException($"Git could not read the committed tree entry for {path}.");
            if (entry.Length == 0) continue;

            int tab = entry.IndexOf('\t');
            if (tab < 0 || entry[(tab + 1)..] != name + "\0"
                || !(entry.StartsWith("100644 blob ", StringComparison.Ordinal) || entry.StartsWith("100755 blob ", StringComparison.Ordinal)))
                throw new ProviderRefusedException($"The committed path {path} is not a regular file.");

            if (GitFileSource.RunIsolated(hardening, root, out byte[] bytes, "cat-file", "blob", commit + ":" + name) != 0)
                throw new ProviderRefusedException($"Git could not read the committed blob for {path}.");

            files.Add(path, bytes);
        }

        return new SourceHeadFiles(commit, files);
    }

    private static bool CommitFilePath(string path) => !path.StartsWith('-') && !path.Contains(':', StringComparison.Ordinal)
        && !path.Contains('\\', StringComparison.Ordinal) && path.Split('/').All(part => part is not ("" or "." or ".."));

    // Git's own spelling of the estate's place, as its trees hold it. The file system can keep an accent in another form.
    private string CommitPathPrefix(GitHardening hardening, string repository, string root) =>
        WorkspacePaths.Canonical(root) == repository ? string.Empty
        : Locate(hardening, repository, root, "--show-prefix") is [{ Length: > 1 } prefix] && prefix.EndsWith('/') ? prefix
        : throw new ProviderRefusedException("Git could not place the estate in the repository's working tree.");

    // rev-parse names places alone. It opens no object, starts no program that the repository names, and writes nothing.
    private string[]? Locate(GitHardening hardening, string repository, string root, params string[] questions)
    {
        string top = WorkspacePaths.Canonical(repository);
        string marker = Path.Combine(top, ".git");
        var info = new ProcessStartInfo("git")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WorkingDirectory = WorkspacePaths.Canonical(root),
        };
        hardening.Apply(info, ["--git-dir=" + (Path.Exists(marker) ? marker : top), "--work-tree=" + top, "rev-parse", "--path-format=absolute", .. questions]);
        ProcessResult result = run(info);
        if (result.Outcome != ProcessOutcome.Exited)
            throw new ProviderRefusedException($"Git could not say where the repository keeps its data: git {result.Description}.");
        if (result.ExitCode != 0) return null;
        string[] answers = result.StandardOutput.TrimEnd('\n').Split('\n');
        return answers.Length == questions.Length ? answers : null;
    }

    /// <summary>Runs git against the estate's own repository with both directories pinned, ambient overrides, alternate indexes and configuration discarded, and no fsmonitor or signature program.</summary>
    private ProcessResult Observe(string root, string git, params string[] arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WorkingDirectory = root,
        };
        foreach (string name in info.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(name);
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = string.Empty;
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["GIT_NO_LAZY_FETCH"] = "1";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (string argument in new[]
        {
            "--no-pager", "--no-replace-objects",
            "--git-dir=" + Path.GetFullPath(git), "--work-tree=" + Path.GetFullPath(root),
            "-c", "core.excludesFile=", "-c", "core.fsmonitor=false",
            "-c", "core.untrackedCache=false", "-c", "protocol.allow=never", "-c", "log.showSignature=false",
        }) info.ArgumentList.Add(argument);
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return run(info);
    }
}
