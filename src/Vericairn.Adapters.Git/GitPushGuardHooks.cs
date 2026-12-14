// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Hashing;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Adapters.Git.GitPushGuardShim;

namespace Vericairn.Adapters.Git;

/// <summary>Manages pre-push in the clone's own hooks directory without executing repository programs.</summary>
internal static class GitPushGuardHooks
{
    private const int HookLimit = 64 * 1024;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal sealed record Location(string Root, string Hooks, bool Shadowed);
    internal sealed record Finding(string State, string Detail);

    internal static Location Locate(string path)
    {
        try
        {
            using GitHardening isolated = GitHardening.Create();
            string root = WorkspacePaths.Canonical(Read(GitPushAdapter.Local(path, isolated, ["rev-parse", "--show-toplevel"])));
            string common = WorkspacePaths.Canonical(Read(GitPushAdapter.Local(root, isolated, ["rev-parse", "--path-format=absolute", "--git-common-dir"])));
            string hooks = Path.Combine(common, "hooks");

            // Only this probe reads effective configuration. Git evaluates all scopes and include conditions as data.
            // Git's other reads use the isolated view. This command cannot invoke a hook, filter, pager or transport.
            var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string name in GitRouting.Names.Where(n => !n.StartsWith("GIT_CONFIG", StringComparison.Ordinal)))
                info.Environment.Remove(name);
            foreach (string argument in new[] { "--no-pager", "rev-parse", "--path-format=absolute", "--git-path", "hooks" })
                info.ArgumentList.Add(argument);
            string effective = Path.GetFullPath(Read(info), root);
            return new(root, hooks, !SamePath(effective, hooks));
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("guard.unavailable: the path's Git working tree and effective hooks could not be read.", exception);
        }
    }

    private static string Read(ProcessStartInfo info)
    {
        ProcessResult result = BoundedProcess.Run(info, TimeSpan.FromSeconds(10), HookLimit);
        if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
            throw new ProviderRefusedException("guard.unavailable: Git could not establish the working tree and its effective hooks directory.");
        string path = result.StandardOutput.TrimEnd('\r', '\n');
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl))
            throw new ProviderRefusedException("guard.unavailable: Git did not report an absolute working tree or hooks directory.");
        return path;
    }

    internal static void CheckInstall(Location location, string estate, string repository, bool keepExisting)
    {
        RequireUnshadowed(location);
        if (!Directory.Exists(location.Hooks)) return;
        using var hooks = Open(location);
        _ = InstallationPrevious(hooks, location, estate, repository, keepExisting, ReadHook(hooks, Hook));
    }

    internal static void Install(Location location, string estate, string repository, IReadOnlyList<string> commandLine, bool keepExisting)
    {
        RequireUnshadowed(location);
        AcquisitionWorkingTree.CreateDirectories(Path.GetDirectoryName(location.Hooks)!, location.Hooks);
        using var hooks = Open(location);
        HookFile? current = ReadHook(hooks, Hook);
        string? chained = InstallationPrevious(hooks, location, estate, repository, keepExisting, current);
        byte[] shim = CreateClone(commandLine, estate, repository, chained);
        if (current is null || current.Binding is not null)
        {
            Publish(hooks, Hook, shim, overwrite: current is not null);
            return;
        }

        hooks.Move(Hook, hooks, Previous, overwrite: false);
        try { Publish(hooks, Hook, shim, overwrite: false); }
        catch
        {
            if (!hooks.HasEntry(Hook)) hooks.Move(Previous, hooks, Hook, overwrite: false);
            throw;
        }
    }

    private static string? InstallationPrevious(RegularFileHandle.OpenedDirectory hooks, Location location, string estate,
        string repository, bool keepExisting, HookFile? current)
    {
        if (current?.Binding is { } ours)
        {
            RequireBinding(ours, estate, repository);
            return PreviousHook(hooks, location, ours);
        }
        if (hooks.HasEntry(Previous))
            throw new ProviderRefusedException($"guard.unavailable: {Previous} already exists. Resolve the saved hook before installing the guard.");
        if (current is null) return null;
        if (!keepExisting)
            throw new ProviderRefusedException("guard.unavailable: a pre-push hook already exists. Use --keep-existing to run it after the guard.");
        if (!current.Executable)
            throw new ProviderRefusedException("guard.unavailable: the existing pre-push hook is not executable. Make it executable before saving it.");
        return Path.Combine(location.Hooks, Previous);
    }

    internal static void Remove(Location location, string estate, string repository)
    {
        if (!Directory.Exists(location.Hooks)) return;
        using var hooks = Open(location);
        HookFile? current = ReadHook(hooks, Hook);
        if (current is null) return;
        Binding binding = current.Binding ?? throw new ProviderRefusedException("guard.unavailable: the pre-push hook belongs to another program.");
        RequireBinding(binding, estate, repository);
        if (PreviousHook(hooks, location, binding) is not null)
            hooks.Move(Previous, hooks, Hook, overwrite: true);
        else
            hooks.Remove(Hook);
    }

    internal static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair)
    {
        Location location;
        try { location = Locate(path); }
        catch (ProviderRefusedException exception) { return new("unavailable", exception.Message); }
        if (location.Shadowed) return new("missing", Shadowed);
        if (!Directory.Exists(location.Hooks)) return new("missing", "no pre-push hook");
        try
        {
            using var hooks = Open(location);
            HookFile? current = ReadHook(hooks, Hook);
            if (current is null) return new("missing", "no pre-push hook");
            if (current.Binding is not { } binding || !Matches(binding, estate, repository))
                return new("missing", "the pre-push hook belongs to another program or estate");
            string? previous = PreviousHook(hooks, location, binding);
            byte[] expected = CreateClone(commandLine, estate, repository, previous);
            bool stale = ContentHash.Sha256(current.Bytes) != ContentHash.Sha256(expected);
            if (!stale && commandLine.Any(p => !File.Exists(p)))
                return new("missing", "the installed command line is missing");
            if (!stale && current.Executable) return new("present", $"pre-push guard contract {Contract}");
            if (!repair) return new("missing", stale ? "the pre-push guard is stale" : "the pre-push guard is not executable");
            if (commandLine.Any(p => !File.Exists(p))) return new("missing", "the current command line cannot reinstall the guard");
            Publish(hooks, Hook, expected, overwrite: true);
            return new("present", $"repaired pre-push guard contract {Contract}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException or ArgumentException)
        {
            return new("missing", "the pre-push guard or its saved hook could not be verified or repaired");
        }
    }

    internal static void RequirePresent(string directory, string estate, string repository)
    {
        try
        {
            Location location = Locate(directory);
            RequireUnshadowed(location);
            if (Directory.Exists(location.Hooks))
            {
                using var hooks = Open(location);
                HookFile? hook = ReadHook(hooks, Hook);
                if (hook is { Executable: true, Binding: { } binding } && Matches(binding, estate, repository) && binding.Command.All(File.Exists))
                {
                    string? prior = PreviousHook(hooks, location, binding);
                    if (prior is null || SamePath(prior, binding.ChainedHook!)) return;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or ProviderRefusedException)
        {
            throw new ProviderRefusedException("guard.unavailable: the worktree's pre-push guard could not be verified. Run vericairn doctor.", exception);
        }
        throw new ProviderRefusedException("guard.unavailable: the worktree must share the registered clone's current executable pre-push guard. Run vericairn doctor.");
    }

    private const string Shadowed = "core.hooksPath sets an effective hooks directory outside the clone's own hooks directory";

    private static void RequireUnshadowed(Location location)
    {
        if (location.Shadowed) throw new ProviderRefusedException("guard.unavailable: " + Shadowed + ".");
    }

    private static RegularFileHandle.OpenedDirectory Open(Location location)
        => RegularFileHandle.OpenUnredirectedRoot(location.Hooks, windowsRelativeEntries: OperatingSystem.IsWindows());

    private static string? PreviousHook(RegularFileHandle.OpenedDirectory hooks, Location location, Binding binding)
    {
        if (binding.ChainedHook is null) return null;
        string expected = Path.Combine(location.Hooks, Previous);
        // A clone can move on the same machine. The saved hook must still be the one next to the shim.
        if (!string.Equals(Path.GetFileName(binding.ChainedHook), Previous, PathComparison)
            || ReadHook(hooks, Previous) is not { Executable: true })
            throw new ProviderRefusedException("guard.unavailable: the saved pre-push hook is missing or is not executable.");
        return expected;
    }

    private static bool Matches(Binding binding, string estate, string repository)
        => binding.Estate is not null && SamePath(binding.Estate, estate) && binding.Repository == repository;

    private static void RequireBinding(Binding binding, string estate, string repository)
    {
        if (!Matches(binding, estate, repository))
            throw new ProviderRefusedException("guard.unavailable: the pre-push guard belongs to another estate or repository.");
    }

    private static bool SamePath(string first, string second)
        => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), PathComparison);

    private sealed record HookFile(byte[] Bytes, bool Executable, Binding? Binding);

    private static HookFile? ReadHook(RegularFileHandle.OpenedDirectory hooks, string leaf)
    {
        if (!hooks.HasEntry(leaf)) return null;
        RegularFileHandle.Entry entry = hooks.Classify(leaf);
        using var stream = new FileStream(hooks.OpenFile(leaf, entry, out int mode), FileAccess.Read);
        bool executable = OperatingSystem.IsWindows() || (mode & (int)(UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        var bytes = new byte[HookLimit + 1];
        int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > HookLimit) return new([], executable, null);
        Array.Resize(ref bytes, length);
        return new(bytes, executable, ReadBinding(bytes));
    }
}
