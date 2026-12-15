// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal sealed record Location(string Root, string CheckoutIdentity, string AdministrationIdentity, bool Shadowed)
    {
        internal string Administration => Path.Combine(Root, ".git");
        internal string Hooks => Path.Combine(Administration, "hooks");
        internal string Identity => CheckoutIdentity + ":" + AdministrationIdentity;
    }

    internal static Location Locate(string path)
    {
        return LocateSelected(() => CheckoutContaining(WorkspacePaths.Canonical(path)));
    }

    // Inventory callers select a spelling before they consult Git. Opening a parent checkout
    // or resolving an arbitrary link here would invalidate that selection.
    internal static Location LocateExact(string root) => LocateSelected(() => root);

    private static Location LocateSelected(Func<string> select)
    {
        try
        {
            string root = select();
            using OpenedDirectory checkout = OpenUnredirectedRoot(root, windowsRelativeEntries: true);
            using OpenedDirectory administration = checkout.OpenDirectory(".git");
            using GitHardening isolated = GitHardening.Create();
            string expected = Path.Combine(root, ".git");
            if (administration.HasEntry("commondir")
                || !SamePath(root, GitPath(root, isolated, "--show-toplevel"))
                || !SamePath(expected, GitPath(root, isolated, "--absolute-git-dir"))
                || !SamePath(expected, GitPath(root, isolated, "--git-common-dir")))
                throw new ProviderRefusedException("guard.unavailable: the clone does not own its Git administration directory.");
            return new(root, checkout.Identity, administration.Identity, !EffectiveHooks(root, Path.Combine(expected, "hooks")));
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("guard.unavailable: the checkout and its own Git administration could not be verified.", exception);
        }
    }

    private static string CheckoutContaining(string path)
    {
        // Find the nearest physical marker first. Git configuration or a pointer in a nested checkout
        // must not make management select a different root.
        for (string? candidate = path; candidate is not null; candidate = Path.GetDirectoryName(candidate))
        {
            using OpenedDirectory directory = OpenUnredirectedRoot(candidate, windowsRelativeEntries: true);
            if (directory.HasEntry(".git")) return candidate;
        }
        throw new ProviderRefusedException("guard.unavailable: the selected path is not inside a checked-out clone.");
    }

    private static string GitPath(string directory, GitHardening isolated, string option)
        => Read(GitPushAdapter.Local(directory, isolated, ["rev-parse", "--path-format=absolute", option]));

    private static void VerifyCheckout(string path, Location parent)
    {
        string checkout = WorkspacePaths.Canonical(path);
        if (SamePath(checkout, parent.Root)) return;

        using GitHardening isolated = GitHardening.Create();
        if (!SamePath(checkout, GitPath(checkout, isolated, "--show-toplevel"))
            || !SamePath(parent.Administration, GitPath(checkout, isolated, "--git-common-dir")))
            throw new ProviderRefusedException("guard.unavailable: the worktree does not share the registered clone's Git administration.");

        // Git's two pointers must identify one another, and the worktree administration must be an ordinary
        // directory directly under the registered parent's own worktrees directory.
        string adminPath = Path.GetFullPath(GitPath(checkout, isolated, "--absolute-git-dir"));
        string worktreesPath = Path.Combine(parent.Administration, "worktrees");
        string leaf = Path.GetFileName(adminPath);
        if (!SafeName(leaf) || !SamePath(Path.GetDirectoryName(adminPath)!, worktreesPath))
            throw new ProviderRefusedException("guard.unavailable: the worktree's administration is outside the registered clone.");

        using OpenedDirectory root = OpenUnredirectedRoot(checkout, windowsRelativeEntries: true);
        using OpenedDirectory administration = OpenAdministration(parent);
        using OpenedDirectory worktrees = administration.OpenDirectory("worktrees");
        using OpenedDirectory linked = worktrees.OpenDirectory(leaf);
        string pointer = ReadPointer(root, ".git");
        const string prefix = "gitdir: ";
        if (!pointer.StartsWith(prefix, StringComparison.Ordinal)
            || !SamePath(adminPath, Path.GetFullPath(pointer[prefix.Length..], checkout))
            || !SamePath(Path.Combine(checkout, ".git"), Path.GetFullPath(ReadPointer(linked, "gitdir"), adminPath))
            || !SamePath(parent.Administration, Path.GetFullPath(ReadPointer(linked, "commondir"), adminPath)))
            throw new ProviderRefusedException("guard.unavailable: the worktree and the registered clone do not identify each other.");
    }

    private static string ReadPointer(OpenedDirectory directory, string name)
    {
        using var stream = new FileStream(directory.OpenFile(name, directory.Classify(name), out _), FileAccess.Read);
        byte[] bytes = new byte[HookLimit + 1];
        int count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        string value = Encoding.UTF8.GetString(bytes, 0, count).TrimEnd('\r', '\n');
        if (count > HookLimit || value.Length == 0 || value.Any(char.IsControl) || value.Contains('\ufffd', StringComparison.Ordinal))
            throw new IOException("The Git administration pointer could not be read.");
        return value;
    }

    private static bool EffectiveHooks(string checkout, string expected)
    {
        // Only this probe reads effective configuration. Git evaluates its scopes and include conditions as data.
        var info = new ProcessStartInfo("git") { WorkingDirectory = checkout, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false };
        foreach (string name in GitRouting.Names.Where(n => !n.StartsWith("GIT_CONFIG", StringComparison.Ordinal)))
            info.Environment.Remove(name);
        foreach (string argument in new[] { "--no-pager", "rev-parse", "--path-format=absolute", "--git-path", "hooks" })
            info.ArgumentList.Add(argument);
        return SamePath(Read(info), expected);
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

    // Enrollment holds both directories across provenance inspection and rechecks their names at publication.
    internal static IDisposable PinCheckout(Location location)
    {
        try { return OpenAdministration(location); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException(ChangedCheckout().Message, exception);
        }
    }

    private static OpenedDirectory OpenAdministration(Location location)
    {
        OpenedDirectory root = OpenUnredirectedRoot(location.Root, windowsRelativeEntries: true);
        try
        {
            if (root.Identity != location.CheckoutIdentity) throw ChangedCheckout();
            OpenedDirectory administration = root.OpenDirectory(".git", retainParent: true);
            try
            {
                if (administration.Identity != location.AdministrationIdentity || administration.HasEntry("commondir"))
                    throw ChangedCheckout();
                return administration;
            }
            catch { administration.Dispose(); throw; }
        }
        catch { root.Dispose(); throw; }
    }

    private static OpenedDirectory? OpenHooks(Location location, bool create = false)
    {
        OpenedDirectory administration = OpenAdministration(location);
        try
        {
            if (!administration.HasEntry("hooks"))
            {
                if (!create) { administration.Dispose(); return null; }
                using OpenedDirectory created = administration.OpenOrCreateDirectory("hooks");
            }
            return administration.OpenDirectory("hooks", retainParent: true);
        }
        catch { administration.Dispose(); throw; }
    }

    private static ProviderRefusedException ChangedCheckout()
        => new("guard.unavailable: the recorded checkout or its Git administration has changed.");

    private static bool SamePath(string first, string second)
        => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), PathComparison);
}
