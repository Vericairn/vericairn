// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Workers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

/// <summary>Reads committed paths in an isolated observer, without loading the workspace's Git configuration or replacement refs.</summary>
internal static class WorkspaceGitScope
{
    internal const int OutputLimit = 32 * 1024 * 1024;

    internal static string DirectoryOf(string workspace)
    {
        try
        {
            using OpenedDirectory root = OpenUnredirectedRoot(workspace, windowsRelativeEntries: true);
            using OpenedDirectory git = OpenAdministration(root);
            return Path.Combine(workspace, ".git");
        }
        catch (LinkRefusedException error)
        {
            throw new IOException("Linked Git administration is not a scope baseline.", error);
        }
    }

    internal static OpenedDirectory OpenAdministration(OpenedDirectory root)
    {
        if (root.Classify(".git").Type != DirectoryMode)
            throw new IOException("Linked Git administration is not a scope baseline.");
        OpenedDirectory git = root.OpenDirectory(".git");
        try
        {
            if (git.HasEntry("commondir"))
                throw new IOException("Linked Git administration is not a scope baseline.");
            return git;
        }
        catch
        {
            git.Dispose();
            throw;
        }
    }

    internal static string Changes(string? directory, string branch, string? baseline, TimeSpan deadline, HashSet<string> changed)
    {
        if (string.IsNullOrEmpty(directory) || !WorkspaceScopeAudit.Relative(branch) || !ObjectId(baseline) || deadline <= TimeSpan.Zero)
        {
            throw new IOException("The committed scope baseline is unavailable.");
        }

        var watch = Stopwatch.StartNew();
        using GitHardening hardening = GitHardening.Create();
        AcquisitionGitView view = hardening.Acquire(directory);
        string isolated = view.Directory;
        string head = Head(isolated, "refs/heads/" + branch);
        string[] commits = Git(["rev-list", "--max-count=10001", head, "^" + baseline, "--"]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (commits.Length > 10000 || commits.Any(c => !ObjectId(c)))
        {
            throw new IOException("The committed scope inventory exceeded its limit.");
        }

        // Compare the head even when it is an ancestor of the baseline, and every reachable new commit, including side
        // branches of merges. An intermediate outside change remains visible when a later commit restores the baseline.
        string comparisons = string.Concat(commits.Prepend(head).Distinct(StringComparer.Ordinal).Select(c => baseline + " " + c + "\n"));
        string paths = Git(["diff-tree", "--stdin", "--no-commit-id", "--name-only", "-r", "-z", "--no-renames", "--no-ext-diff", "--no-textconv"], comparisons);
        foreach (string path in paths.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!WorkspaceScopeAudit.Relative(path) || path.Contains('\ufffd', StringComparison.Ordinal) || changed.Count >= 100_000)
            {
                throw new IOException("The committed scope inventory contains an unreadable name or exceeded its limit.");
            }

            changed.Add(path);
        }
        return head;

        string Git(string[] arguments, string input = "")
        {
            var info = new ProcessStartInfo("git")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = isolated,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false, true),
            };
            info.ArgumentList.Add("--git-dir=" + isolated);
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("core.longpaths=true");
            foreach (string argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            info.Environment.Clear();
            foreach ((string name, string value) in WorkerEnvironment.Build(WorkerEnvironment.Current(), []))
            {
                if (!name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase))
                {
                    info.Environment[name] = value;
                }
            }

            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(hardening.Control, "config");
            info.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            try
            {
                using Process process = ProgramPath.Start(info) ?? throw new IOException("Git could not inspect the committed scope.");
                Task<string> output = ReadAsync(process.StandardOutput);
                Task<string> error = ReadAsync(process.StandardError);
                Task writing = WriteAsync(process.StandardInput, input);
                TimeSpan left = deadline - watch.Elapsed;
                if (left <= TimeSpan.Zero || !process.WaitForExit(left))
                {
                    process.Kill(entireProcessTree: true);
                    _ = process.WaitForExit(1000);
                    throw new IOException("The committed scope inventory reached its deadline.");
                }

                Task.WhenAll(output, error, writing).WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
                return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : throw new IOException("Git could not inspect the committed scope.");
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or TimeoutException or DecoderFallbackException)
            {
                throw new IOException("The committed scope inventory is unavailable.", exception);
            }
        }
    }

    internal static string Head(string directory, string reference)
    {
        using OpenedDirectory root = OpenUnredirectedRoot(directory, windowsRelativeEntries: true);
        string? head = TryRead(root, reference, 4096)?.Trim();
        if (head is null)
        {
            string? packed = TryRead(root, "packed-refs", 16 * 1024 * 1024);
            head = packed?.Split('\n').FirstOrDefault(line => line.EndsWith(" " + reference, StringComparison.Ordinal))?.Split(' ')[0];
        }

        return ObjectId(head) ? head! : throw new IOException("The run branch's head is unavailable.");
    }

    internal static bool ObjectId(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);

    internal static string? TryRead(string directory, string path, int limit)
    {
        OpenedDirectory root;
        try { root = OpenUnredirectedRoot(directory, windowsRelativeEntries: true); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        using (root) return TryRead(root, path, limit);
    }

    internal static string? TryRead(OpenedDirectory root, string path, int limit)
    {
        using SafeFileHandle? handle = TryOpenFile(root, path, out _);
        if (handle is null) return null;
        using var stream = new FileStream(handle, FileAccess.Read);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        var buffer = new char[limit + 1];
        try
        {
            int count = reader.ReadBlock(buffer, 0, buffer.Length);
            return count <= limit ? new string(buffer, 0, count) : throw new IOException("Git metadata exceeded the scope limit.");
        }
        catch (DecoderFallbackException error)
        {
            throw new IOException("Git metadata could not be read as text.", error);
        }
    }

    internal static SafeFileHandle? TryOpenFile(OpenedDirectory root, string path, out int mode)
    {
        string[] names = path.Split('/');
        if (!WorkspaceScopeAudit.Relative(path) || !names.All(SafeName))
            throw new IOException("The scope entry has an unsafe name.");
        return Open(root, 0, out mode);

        SafeFileHandle? Open(OpenedDirectory parent, int index, out int mode)
        {
            string name = names[index];
            Entry entry;
            mode = 0;
            try { entry = parent.Classify(name); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
            if (index == names.Length - 1) return parent.OpenFile(name, entry, out mode);
            if (entry.Type != DirectoryMode) throw new IOException("The scope entry's parent is not an ordinary directory.");
            using OpenedDirectory child = parent.OpenDirectory(name);
            return Open(child, index + 1, out mode);
        }
    }

    internal static async Task<string> ReadAsync(StreamReader reader)
    {
        var output = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > OutputLimit)
            {
                throw new IOException("Git output exceeded the scope limit.");
            }

            output.Append(buffer, 0, read);
        }

        return output.ToString();
    }

    private static async Task WriteAsync(StreamWriter writer, string input)
    {
        await writer.WriteAsync(input).ConfigureAwait(false);
        writer.Close();
    }
}
