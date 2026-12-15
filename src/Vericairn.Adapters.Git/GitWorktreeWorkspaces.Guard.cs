// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

public sealed partial class GitWorktreeWorkspaces
{
    private const string WorkspaceHooksPath = ".git/hooks";
    private const string WorkspacePrePush = WorkspaceHooksPath + "/pre-push";

    private IReadOnlyList<string> GuardCommand()
    {
        IReadOnlyList<string> command = guardCommand?.Invoke() ?? auditCommand ?? WorkerOptions.Default.VericairnCommand();
        if (Path.IsPathFullyQualified(command[0])) return command;
        string path = ProgramPath.TryResolve(command[0])
            ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn");
        return [path, .. command.Skip(1)];
    }

    private static void InstallWorkspaceGuard(string directory, byte[] guard)
    {
        Directory.CreateDirectory(Path.Combine(directory, WorkspaceHooksPath));
        GitPushGuardShim.Write(Path.Combine(directory, WorkspacePrePush), guard);

        // A local value takes precedence over the user's global hooks directory. Git evaluates this path
        // from the worktree where pre-push runs, so it also works after the staged checkout is published.
        WorkspaceGitCommand.Require(directory, "config", "--local", "core.hooksPath", WorkspaceHooksPath);
    }

    private static void GuardReusedWorkspace(string workspace, AcquisitionGitView view, AcquisitionConfiguration settings, byte[] guard)
    {
        // A workspace prepared before the guard has no local hooks setting. Preserve its worktree
        // and Git history. An altered configuration or a foreign hook needs a clean preparation.
        if (settings.HooksPaths.Count > 0 || settings.NonWorkingLayout || view.WorktreeConfig is not null || settings.Findings.Any(IsRedirect))
            throw StaleWorkspaceGuard();
        using OpenedDirectory root = OpenUnredirectedRoot(workspace, windowsRelativeEntries: OperatingSystem.IsWindows());
        using OpenedDirectory git = root.OpenDirectory(".git");
        using OpenedDirectory hooks = git.OpenOrCreateDirectory("hooks", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (hooks.HasEntry(GitPushGuardShim.Hook) && !MatchesGuard(hooks, guard))
            throw StaleWorkspaceGuard();

        // Edit only the worker's isolated copy through Git's configuration parser.
        string scratchConfig = Path.Combine(view.Directory, "workspace-guard-config");
        File.WriteAllBytes(scratchConfig, view.Config);
        WorkspaceGitCommand.Require(view.Directory, "config", "--file", scratchConfig, "--no-includes", "core.hooksPath", WorkspaceHooksPath);
        byte[] updated = File.ReadAllBytes(scratchConfig);

        const string config = "config";
        const string locked = "config.lock";
        bool ownsLock = false;
        try
        {
            using (var next = new FileStream(git.CreateFile(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite, exactMode: true), FileAccess.Write))
            {
                ownsLock = true;
                using (var current = new FileStream(git.OpenFile(config, git.Classify(config), out _), FileAccess.Read))
                {
                    if (!MatchesBytes(current, view.Config))
                        throw new ProviderRefusedException("The workspace Git configuration changed during guard installation. Retry the preparation.");
                }
                next.Write(updated);
                next.Flush(flushToDisk: true);
            }

            if (!hooks.HasEntry(GitPushGuardShim.Hook))
                GitPushGuardShim.Publish(hooks, GitPushGuardShim.Hook, guard, overwrite: false);
            else if (!MatchesGuard(hooks, guard))
                throw StaleWorkspaceGuard();
            git.Move(locked, git, config, overwrite: true);
            ownsLock = false;
        }
        finally
        {
            if (ownsLock) git.Remove(locked);
        }

        static bool IsRedirect(string key) => key is "core.worktree" or "extensions.worktreeconfig"
            || key.StartsWith("include.", StringComparison.Ordinal) || key.StartsWith("includeif.", StringComparison.Ordinal);

        static bool MatchesGuard(OpenedDirectory hooks, byte[] expected)
        {
            using var current = new FileStream(hooks.OpenFile(GitPushGuardShim.Hook, hooks.Classify(GitPushGuardShim.Hook), out _), FileAccess.Read);
            return hooks.CanExecute(GitPushGuardShim.Hook) && MatchesBytes(current, expected);
        }

        static bool MatchesBytes(Stream current, byte[] expected)
        {
            byte[] observed = new byte[expected.Length];
            int count = current.ReadAtLeast(observed, observed.Length, throwOnEndOfStream: false);
            return count == expected.Length && current.ReadByte() == -1 && observed.AsSpan().SequenceEqual(expected);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunSignal> SettlementSignals(PreparedWorkspace workspace, DateTimeOffset observedAt) =>
        reviews.TryGetValue(workspace, out Review? review) && review.GuardChanged
            ? [new("workspace.guard-changed", "warning", RecordParser.FormatTimestamp(observedAt),
                "The workspace push guard or its hooks path changed or could not be verified at settlement.")]
            : [];

    private static ProviderRefusedException StaleWorkspaceGuard() =>
        new("The workspace's push guard is missing or stale. Preserve its uncommitted files before a clean preparation.");

    private sealed record WorkspaceGuardState(string Content, string Administration)
    {
        internal string Fingerprint => Content + ":" + Administration;
    }

    internal static string? WorkspaceGuardFingerprint(string workspace, TimeSpan deadline) =>
        ObserveWorkspaceGuard(workspace, deadline)?.Fingerprint;

    private static WorkspaceGuardState? ObserveWorkspaceGuard(string workspace, TimeSpan deadline)
    {
        try
        {
            var watch = Stopwatch.StartNew();
            using OpenedDirectory root = OpenUnredirectedRoot(workspace, windowsRelativeEntries: true);
            using OpenedDirectory administration = WorkspaceGitScope.OpenAdministration(root);
            using OpenedDirectory hooks = administration.OpenDirectory("hooks");
            using SafeFileHandle? hook = WorkspaceGitScope.TryOpenFile(hooks, GitPushGuardShim.Hook, out _);
            if (hook is null || !hooks.CanExecute(GitPushGuardShim.Hook)) return null;
            using var stream = new FileStream(hook, FileAccess.Read);
            byte[] bytes = new byte[32 * 1024 + 1];
            int read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (read == bytes.Length) return null;

            // Parse copies with includes disabled. A local include could shadow the guard, so we mark
            // that configuration unverified without opening any included file or loading Git settings.
            using GitHardening control = GitHardening.Create();
            string copy = Path.Combine(control.Control, "workspace-config");
            string[] local = Configuration("config");
            if (!local.Where(HooksPath).SequenceEqual(["core.hookspath\n" + WorkspaceHooksPath]) || local.Any(CheckoutOverride))
                return null;
            if (local.Any(WorktreeConfig) && ReadConfig("--type=bool", "--get", "extensions.worktreeConfig").TrimEnd('\r', '\n') == "true")
            {
                string[] worktree = Configuration("config.worktree");
                if (worktree.Any(entry => HooksPath(entry) || CheckoutOverride(entry))) return null;
            }

            using OpenedDirectory currentRoot = OpenUnredirectedRoot(workspace, windowsRelativeEntries: true);
            using OpenedDirectory currentAdministration = WorkspaceGitScope.OpenAdministration(currentRoot);
            if (root.Identity != currentRoot.Identity || administration.Identity != currentAdministration.Identity)
                return null;
            return new(Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, read))), administration.Identity);

            string[] Configuration(string entry)
            {
                string? contents = WorkspaceGitScope.TryRead(administration, entry, 64 * 1024);
                if (contents is null) return [];
                File.WriteAllText(copy, contents);
                return ReadConfig("--null", "--list").Split('\0', StringSplitOptions.RemoveEmptyEntries);
            }

            string ReadConfig(params string[] arguments) =>
                WorkspaceGitCommand.Run(control.Control, out string output, deadline - watch.Elapsed,
                    ["config", "--file", copy, "--no-includes", .. arguments]) == 0
                    ? output : throw new IOException("The workspace configuration cannot be checked safely.");

            static bool WorktreeConfig(string entry) => HasKey(entry, "extensions.worktreeconfig");
            static bool HooksPath(string entry) => HasKey(entry, "core.hookspath");
            static bool CheckoutOverride(string entry) => HasKey(entry, "core.worktree") || entry == "core.bare"
                || entry.StartsWith("core.bare\n", StringComparison.Ordinal) && !AcquisitionConfiguration.PlainWorkingLayout(entry["core.bare\n".Length..])
                || entry.StartsWith("include.", StringComparison.Ordinal) || entry.StartsWith("includeif.", StringComparison.Ordinal);
            static bool HasKey(string entry, string key) => entry == key || entry.StartsWith(key + "\n", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            return null;
        }
    }
}
