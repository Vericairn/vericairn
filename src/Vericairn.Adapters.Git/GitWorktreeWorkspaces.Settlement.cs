// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

public sealed partial class GitWorktreeWorkspaces
{
    /// <inheritdoc />
    public string? CommitCleanChanges(PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted, IReadOnlyList<string> excluded)
    {
        if (!reviews.TryGetValue(workspace, out Review? review) || !review.Isolated || review.Head != workspace.Commit)
            return null;
        try
        {
            using OpenedDirectory boundary = OpenUnredirectedRoot(workspace.Path, windowsRelativeEntries: true);
            CheckPreparedHistory(workspace);
            WorkspaceSnapshot after = WorkspaceScopeProbe.Capture(workspace.Path, WorkspaceScopeAudit.Deadline, auditCommand,
                workspace.Branch, workspace.Commit, baseline.GitDirectory, startExclude: baseline.ExcludeHash);
            var scope = WorkspaceScopeAudit.Compare(baseline, after, permitted, excluded);
            if (scope.Problem is not null || scope.OutsideCount != 0 || after.Head != workspace.Commit || after.Identity != baseline.Identity
                || after.IgnoreChanges is { Count: > 0 })
                return null;

            string[] changed = [.. baseline.Files.Keys.Union(after.Files.Keys, StringComparer.Ordinal)
                .Where(path => baseline.Files.GetValueOrDefault(path) != after.Files.GetValueOrDefault(path))];
            if (changed.Length == 0) return null;
            string objects = Path.Combine(review.GitDirectory, "objects");
            using var view = new WorkspaceGitView(objects, workspace.Commit);
            _ = WorkspaceGitCommand.Require(view.Path, "read-tree", workspace.Commit);
            string originalTree = WorkspaceGitCommand.Require(view.Path, "write-tree");
            var index = new StringBuilder();
            var timer = Stopwatch.StartNew();
            string copy = Path.Combine(view.Path, "observed-file");
            foreach (string path in changed)
            {
                if (!WorkspaceScopeAudit.Relative(path) || timer.Elapsed > WorkspaceScopeAudit.Deadline)
                    return null;
                if (!after.Files.TryGetValue(path, out string? fingerprint))
                {
                    index.Append("0 ").Append('0', workspace.Commit.Length).Append('\t').Append(path).Append('\0');
                    continue;
                }

                if (fingerprint.StartsWith("link:", StringComparison.Ordinal)
                    || !CopyObservedFile(boundary, path, fingerprint, copy, timer))
                    return null;
                string blob = WorkspaceGitCommand.Require(view.Path, "hash-object", "-w", "--no-filters", "--", copy);
                if (!WorkspaceGitScope.ObjectId(blob)) return null;
                string mode = FileModeAt(view.Path, path, fingerprint);
                index.Append(mode).Append(' ').Append(blob).Append('\t').Append(path).Append('\0');
            }

            if (WorkspaceGitCommand.RunWithInput(view.Path, out _, WorkspaceScopeAudit.Deadline, index.ToString(), "update-index", "-z", "--index-info") != 0)
                return null;
            string tree = WorkspaceGitCommand.Require(view.Path, "write-tree");
            if (tree == originalTree || !WorkspaceGitScope.ObjectId(tree)) return null;
            string commit = WorkspaceGitCommand.Require(view.Path, "-c", "user.name=Vericairn worker", "-c", "user.email=worker@vericairn.invalid",
                "commit-tree", tree, "-p", workspace.Commit, "-m", "Record changes observed by the worker");
            if (!WorkspaceGitScope.ObjectId(commit)) return null;

            CheckPreparedHistory(workspace);
            if (!PublishObservedCommit(workspace, review, view, commit)) return null;
            review.Head = commit;
            return commit;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            return null;
        }
    }

    private static string FileModeAt(string view, string path, string fingerprint)
    {
        if (!OperatingSystem.IsWindows())
            return int.TryParse(fingerprint.AsSpan(0, fingerprint.IndexOf(':')), CultureInfo.InvariantCulture, out int mode)
                && ((UnixFileMode)mode & UnixFileMode.UserExecute) != 0 ? "100755" : "100644";
        string previous = WorkspaceGitCommand.Require(view, "--literal-pathspecs", "ls-files", "--stage", "--", path);
        return previous.StartsWith("100755 ", StringComparison.Ordinal) ? "100755" : "100644";
    }

    private static bool CopyObservedFile(OpenedDirectory boundary, string path, string fingerprint, string copy, Stopwatch timer)
    {
        using SafeFileHandle? file = WorkspaceGitScope.TryOpenFile(boundary, path, out int openedMode);
        if (file is null) return false;
        using var input = new FileStream(file, FileAccess.Read);
        using var output = new FileStream(copy, FileMode.Create, FileAccess.Write);
        using var observed = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        long bytes = 0;
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            bytes += read;
            if (bytes > 1024L * 1024 * 1024 || timer.Elapsed > WorkspaceScopeAudit.Deadline) return false;
            output.Write(buffer, 0, read);
            observed.AppendData(buffer, 0, read);
        }
        // The fingerprint records permissions, without the type bits returned by the native open.
        string mode = OperatingSystem.IsWindows() ? string.Empty : (openedMode & 0xfff).ToString(CultureInfo.InvariantCulture);
        return fingerprint == mode + ":" + Convert.ToHexString(observed.GetHashAndReset());
    }

    private static bool PublishObservedCommit(PreparedWorkspace workspace, Review review, WorkspaceGitView view, string commit)
    {
        string branch = "refs/heads/" + workspace.Branch;
        string reference = Path.Combine(review.GitDirectory, branch.Replace('/', Path.DirectorySeparatorChar));
        string lockPath = reference + ".lock";
        bool locked = false;
        try
        {
            using (var held = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                locked = true;
                if (WorkspaceGitScope.Head(review.GitDirectory, branch) != workspace.Commit) return false;
                string objects = Path.Combine(review.GitDirectory, "objects");
                RefuseLink(objects);
                foreach (string folder in Directory.EnumerateDirectories(Path.Combine(view.Path, "objects"))
                    .Where(path => Path.GetFileName(path) is { Length: 2 } prefix && prefix.All(char.IsAsciiHexDigitLower)))
                {
                    string target = Path.Combine(objects, Path.GetFileName(folder));
                    RefuseLink(target);
                    Directory.CreateDirectory(target);
                    foreach (string file in Directory.EnumerateFiles(folder))
                    {
                        string destination = Path.Combine(target, Path.GetFileName(file));
                        RefuseLink(destination);
                        if (!File.Exists(destination)) File.Copy(file, destination);
                    }
                }
                held.Write(Encoding.ASCII.GetBytes(commit + "\n"));
                held.Flush(flushToDisk: true);
            }
            File.Move(lockPath, reference, overwrite: true);
            locked = false;
            return true;
        }
        finally
        {
            if (locked) File.Delete(lockPath);
        }
    }
}
