// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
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
        GitPushGuardHooks.RequirePrePushEnabled(directory, workspace: true);
        Directory.CreateDirectory(Path.Combine(directory, WorkspaceHooksPath));
        if (!OperatingSystem.IsWindows())
        {
            using OpenedDirectory workspace = OpenUnredirectedRoot(directory);
            using OpenedDirectory administration = WorkspaceGitScope.OpenAdministration(workspace);
            using OpenedDirectory hooks = administration.OpenDirectory("hooks");
            GitPushGuardHooks.RequirePrivateWorkspace(directory, administration, hooks);
        }
        GitPushGuardShim.Write(Path.Combine(directory, WorkspacePrePush), guard);

        // A local value takes precedence over the user's global hooks directory. Git evaluates this path
        // from the worktree where pre-push runs, so it also works after the staged checkout is published.
        WorkspaceGitCommand.Require(directory, "config", "--local", "core.hooksPath", WorkspaceHooksPath);
    }

    private const string WorkspaceConfig = "config";
    private const string WorkspaceConfigLock = "config.lock";
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private WorkspaceGuardState? GuardReusedWorkspace(string workspace, AcquisitionGitView view,
        AcquisitionConfiguration settings, byte[] guard, string guardHash)
    {
        using OpenedDirectory root = OpenUnredirectedRoot(workspace, windowsRelativeEntries: true);
        using OpenedDirectory git = WorkspaceGitScope.OpenAdministration(root);
        return GitPushGuardHooks.WithAdministrationLock(git, () =>
        {
            if (!OperatingSystem.IsWindows())
            {
                using OpenedDirectory? existingHooks = git.HasEntry("hooks") ? git.OpenDirectory("hooks") : null;
                GitPushGuardHooks.RequirePrivateWorkspace(workspace, git, existingHooks);
            }
            RecoverGuardLock(git);
            WorkspaceGuardState? installed = ObserveWorkspaceGuard(workspace, WorkspaceScopeAudit.Deadline, preparing: true);
            if (installed?.Content == guardHash && installed.Administration == git.Identity) return installed;

            // Preserve the legacy workspace and its history. Configuration redirects or a foreign hook require a clean preparation.
            if (settings.HooksPaths.Count > 0 || settings.NonWorkingLayout || view.WorktreeConfig is not null || settings.Findings.Any(IsRedirect))
                throw StaleWorkspaceGuard();
            GitPushGuardHooks.RequirePrePushEnabled(workspace, workspace: true);
            using OpenedDirectory hooks = git.OpenOrCreateDirectory("hooks", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _ = NeedsWorkspaceHook(hooks, guard);
            if (git.HasEntry(WorkspaceConfigLock))
                throw new ProviderRefusedException("The workspace Git configuration is locked. Finish the other Git operation before retrying preparation.");

            // Edit only the worker's isolated copy through Git's configuration parser.
            string copy = Path.Combine(view.Directory, "workspace-guard-config");
            File.WriteAllBytes(copy, view.Config);
            WorkspaceGitCommand.Require(view.Directory, "config", "--file", copy, "--no-includes", "core.hooksPath", WorkspaceHooksPath);
            byte[] updated = File.ReadAllBytes(copy);

            // Reserve Git's normal lock with an atomic move. Its ownership marker is complete
            // before the fixed name exists. All worker processes serialize on the same administration lock.
            string lockIdentity = PublishWorkspaceFile(git, WorkspaceConfigLock, GuardLockBytes);
            try
            {
                string configIdentity;
                using (var current = new FileStream(git.OpenFile(WorkspaceConfig, git.Classify(WorkspaceConfig), out _), FileAccess.Read))
                {
                    if (!MatchesBytes(current, view.Config))
                        throw new ProviderRefusedException("The workspace Git configuration changed during guard installation. Retry the preparation.");
                    configIdentity = Identity(current.SafeFileHandle);
                }

                if (NeedsWorkspaceHook(hooks, guard))
                    GitPushGuardShim.Publish(hooks, GitPushGuardShim.Hook, guard, overwrite: false);
                guardCheckpoint?.Invoke("hook-published");
                PublishWorkspaceFile(git, WorkspaceConfig, _ => updated, configIdentity);
                guardCheckpoint?.Invoke("config-published");
            }
            finally { git.Remove(WorkspaceConfigLock, lockIdentity); }
            return ObserveWorkspaceGuard(workspace, WorkspaceScopeAudit.Deadline, preparing: true);
        });

        static bool IsRedirect(string key) => key is "core.worktree" or "extensions.worktreeconfig"
            || key.StartsWith("include.", StringComparison.Ordinal) || key.StartsWith("includeif.", StringComparison.Ordinal);
    }

    private static bool NeedsWorkspaceHook(OpenedDirectory hooks, byte[] guard)
    {
        string? incumbent = GitPushGuardHooks.IncumbentName(hooks);
        if (incumbent is null) return true;
        if (incumbent == GitPushGuardShim.HookWithExecutableSuffix)
            throw new ProviderRefusedException("The workspace has a pre-push.exe hook. Preserve the hook and the workspace's files before a clean preparation.");
        using var current = new FileStream(hooks.OpenFile(incumbent, hooks.Classify(incumbent), out _), FileAccess.Read);
        if (!hooks.CanExecute(incumbent) || !MatchesBytes(current, guard))
            throw StaleWorkspaceGuard();
        return false;
    }

    private static void RecoverGuardLock(OpenedDirectory git)
    {
        if (!git.HasEntry(WorkspaceConfigLock)) return;
        Entry entry = git.Classify(WorkspaceConfigLock);
        if (entry is not { Type: RegularMode, Links: 1 }) return;
        string identity;
        using (var locked = new FileStream(git.OpenFile(WorkspaceConfigLock, entry, out _), FileAccess.Read))
        {
            identity = Identity(locked.SafeFileHandle);
            if (!MatchesBytes(locked, GuardLockBytes(identity))) return;
        }
        git.Remove(WorkspaceConfigLock, identity);
    }

    // Git writes config text into its lock. A worker lock carries a distinct marker bound to the actual file.
    private static byte[] GuardLockBytes(string identity) =>
        Encoding.UTF8.GetBytes("\0vericairn-workspace-guard\0" + identity);

    private static string PublishWorkspaceFile(OpenedDirectory git, string leaf, Func<string, byte[]> data, string? previous = null)
    {
        string temporary = GitPushGuardShim.TemporaryName();
        string? identity = null;
        try
        {
            using (var next = new FileStream(git.CreateFile(temporary, PrivateFile, exactMode: true), FileAccess.Write))
            {
                identity = Identity(next.SafeFileHandle);
                next.Write(data(identity));
                next.Flush(flushToDisk: true);
            }
            git.Move(temporary, git, leaf, overwrite: previous is not null, sourceIdentity: identity, targetIdentity: previous);
            string published = identity;
            identity = null;
            return published;
        }
        finally
        {
            if (identity is not null) git.Remove(temporary, identity);
        }
    }

    private static bool MatchesBytes(Stream current, byte[] expected)
    {
        byte[] observed = new byte[expected.Length];
        int count = current.ReadAtLeast(observed, observed.Length, throwOnEndOfStream: false);
        return count == expected.Length && current.ReadByte() == -1 && observed.AsSpan().SequenceEqual(expected);
    }

    /// <inheritdoc />
    public IReadOnlyList<RunSignal> SettlementSignals(PreparedWorkspace workspace, DateTimeOffset observedAt) =>
        reviews.TryGetValue(workspace, out Review? review) && review.GuardChanged
            ? [new("workspace.guard-changed", "warning", RecordParser.FormatTimestamp(observedAt),
                "The workspace push guard, its hooks path, or its pre-push event could not be verified at settlement.")]
            : [];

    private static ProviderRefusedException StaleWorkspaceGuard() =>
        new("The workspace's push guard is missing or stale. Preserve its uncommitted files before a clean preparation.");

    private sealed record WorkspaceGuardState(string Content, string Administration)
    {
        internal string Fingerprint => Content + ":" + Administration;
    }

    internal static string? WorkspaceGuardFingerprint(string workspace, TimeSpan deadline) =>
        ObserveWorkspaceGuard(workspace, deadline)?.Fingerprint;

    private static WorkspaceGuardState? ObserveWorkspaceGuard(string workspace, TimeSpan deadline, bool preparing = false)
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

            GitPushGuardHooks.RequirePrePushEnabled(workspace, deadline - watch.Elapsed, workspace: true);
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            || exception is ProviderRefusedException refusal && !(preparing && GitPushGuardHooks.IsPrePushEventRefusal(refusal)))
        {
            return null;
        }
    }
}
