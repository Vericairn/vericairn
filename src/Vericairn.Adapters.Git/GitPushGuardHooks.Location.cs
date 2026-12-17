// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    internal sealed record Location(string Root, string CheckoutIdentity, string AdministrationIdentity, bool Shadowed)
    {
        internal string Administration => Path.Combine(Root, ".git");
        internal string Hooks => Path.Combine(Administration, "hooks");
        internal string Identity => CheckoutIdentity + ":" + AdministrationIdentity;
        internal LegacyDirectory? LegacyRegistration { get; init; }
    }

    internal sealed record LegacyDirectory(string Path, string Identity);

    internal static Location Locate(string path)
    {
        return LocateSelected(() => CheckoutContaining(WorkspacePaths.Canonical(path)));
    }

    // Inventory callers select a spelling before they consult Git. Opening a parent checkout
    // or resolving an arbitrary link here would invalidate that selection.
    internal static Location LocateExact(string root) => LocateSelected(() => root);

    // Older source registrations could name a directory inside a checkout. Only a selected,
    // unbound registration can use this walk. Every component still has to open without links.
    internal static Location LocateLegacyRegistration(string path)
        => LocateSelected(() => CheckoutContaining(path, refuseBare: true), path);

    private static Location LocateSelected(Func<string> select, string? legacyPath = null)
    {
        try
        {
            using OpenedDirectory? legacy = legacyPath is null ? null : OpenUnredirectedRoot(legacyPath, windowsRelativeEntries: true);
            string root = select();
            using OpenedDirectory checkout = OpenUnredirectedRoot(root, windowsRelativeEntries: true);
            using OpenedDirectory administration = checkout.OpenDirectory(".git");
            using GitHardening isolated = GitHardening.Create();
            if (administration.HasEntry("commondir")
                || !SameDirectory(checkout, GitPath(root, isolated, "--show-toplevel"))
                || !SameDirectory(administration, GitPath(root, isolated, "--absolute-git-dir"))
                || !SameDirectory(administration, GitPath(root, isolated, "--git-common-dir")))
                throw new ProviderRefusedException("guard.unavailable: the clone does not own its Git administration directory.");
            using OpenedDirectory? hooks = OpenDefaultHooks(administration);
            return new(root, checkout.Identity, administration.Identity, !EffectiveHooks(root, administration, hooks))
            {
                LegacyRegistration = legacy is not null && legacyPath != root ? new(legacyPath!, legacy.Identity) : null,
            };
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("guard.unavailable: the checkout and its own Git administration could not be verified.", exception);
        }
    }

    private const string SharedUnixCheckout = "guard.unavailable: this Unix checkout shares its Git administration with other accounts or lets them replace its directory entry. Use a private checkout for the pre-push guard.";

    [UnsupportedOSPlatform("windows")]
    private static bool IsSharedUnixCheckout(string root, OpenedDirectory administration, OpenedDirectory? hooks, GitHardening isolated)
    {
        const UnixFileMode otherAccess = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        uint account = UnixEffectiveUser();
        using OpenedDirectory checkout = OpenUnredirectedRoot(root);
        using OpenedDirectory currentAdministration = checkout.OpenDirectory(".git");
        if (currentAdministration.Identity != administration.Identity
            || administration.UnixPermissions().Owner != account
            || (hooks is not null && hooks.UnixPermissions().Owner != account))
            return true;
        // Keep refusing explicitly shared or writable administration even in a private checkout.
        if (administration.UnixGrantsOtherAccountsAccess(UnixFileMode.OtherWrite)
            || (hooks is not null && hooks.UnixGrantsOtherAccountsAccess(UnixFileMode.OtherWrite)))
            return true;
        uint checkoutOwner = checkout.UnixPermissions().Owner;
        if (checkoutOwner != account && checkoutOwner != 0) return true;
        bool checkoutSearchable = checkout.UnixGrantsOtherAccountsAccess(UnixFileMode.OtherExecute);
        // Private permissions within .git do not protect its entry in a searchable parent.
        if (checkoutSearchable && !checkout.UnixProtectsName(account)) return true;
        // A searchable administration already grants access, and a private administration
        // prevents access to the hooks beneath it.
        if ((checkoutOwner != account || checkoutSearchable) && administration.UnixGrantsOtherAccountsAccess(otherAccess))
            return true;

        ProcessStartInfo start = GitPushAdapter.Local(root, isolated,
            ["config", "--local", "--includes", "--get", "core.sharedRepository"]);
        foreach (string name in start.Environment.Keys.Where(name => !name.StartsWith("GIT_", StringComparison.Ordinal)
            && name is not ("PATH" or "HOME" or "TMPDIR" or "LANG" or "LC_ALL" or "XDG_CONFIG_HOME")).ToArray())
            start.Environment.Remove(name);
        ProcessResult result = BoundedProcess.Run(start, TimeSpan.FromSeconds(10), HookLimit);
        if (result is { Outcome: ProcessOutcome.Exited, ExitCode: 1, StandardOutput.Length: 0 }) return false;
        if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
            throw new ProviderRefusedException("guard.unavailable: Git could not establish whether this Unix checkout is shared.");
        string setting = result.StandardOutput.Trim();
        if (setting == "umask" || setting.ToLowerInvariant() is "false" or "no" or "off") return false;
        // Git recognizes 0 as umask and 1 and 2 as group and all. Explicit octal modes
        // ignore execute bits, and must give the owner both read and write access.
        string octal = setting.TrimStart('+').TrimStart('0');
        if (octal.Length == 0 && setting.Contains('0')) return false;
        return octal is not [ '6' or '7', '0' or '1', '0' or '1' ];
    }

    internal static void RequirePrivateWorkspace(string root, OpenedDirectory administration, OpenedDirectory? hooks)
    {
        if (OperatingSystem.IsWindows()) return;
        using GitHardening isolated = GitHardening.Create();
        if (IsSharedUnixCheckout(root, administration, hooks, isolated)) throw new ProviderRefusedException(SharedUnixCheckout);
    }

    private static bool IsSharedClone(Location location, OpenedDirectory? hooks)
    {
        if (OperatingSystem.IsWindows()) return false;
        using OpenedDirectory administration = OpenAdministration(location);
        using GitHardening isolated = GitHardening.Create();
        return IsSharedUnixCheckout(location.Root, administration, hooks, isolated);
    }

    private static void RequirePrivateClone(Location location, OpenedDirectory? hooks)
    {
        if (IsSharedClone(location, hooks)) throw new ProviderRefusedException(SharedUnixCheckout);
    }

    private static string CheckoutContaining(string path, bool refuseBare = false)
    {
        // Find the nearest physical marker first. Git configuration or a pointer in a nested checkout
        // must not make management select a different root.
        for (string? candidate = path; candidate is not null; candidate = Path.GetDirectoryName(candidate))
        {
            using OpenedDirectory directory = OpenUnredirectedRoot(candidate, windowsRelativeEntries: true);
            if (directory.HasEntry(".git")) return candidate;
            if (refuseBare && directory.HasEntry("HEAD") && directory.HasEntry("objects"))
                throw new ProviderRefusedException("guard.unavailable: the legacy path reaches a bare repository or Git administration before the working tree.");
        }
        throw new ProviderRefusedException("guard.unavailable: the selected path is not inside a checked-out clone.");
    }

    private static string GitPath(string directory, GitHardening isolated, string option)
        => Read(GitPushAdapter.Local(directory, isolated, ["rev-parse", "--path-format=absolute", option]));

    private static void VerifyCheckout(string path, Location parent)
    {
        string checkout = Path.GetFullPath(path);
        using OpenedDirectory root = OpenUnredirectedRoot(checkout, windowsRelativeEntries: true);
        if (root.Identity == parent.CheckoutIdentity) return;

        using OpenedDirectory administration = OpenAdministration(parent);
        using GitHardening isolated = GitHardening.Create();
        if (!SameDirectory(root, GitPath(checkout, isolated, "--show-toplevel"))
            || !SameDirectory(administration, GitPath(checkout, isolated, "--git-common-dir")))
            throw new ProviderRefusedException("guard.unavailable: the worktree does not share the registered clone's Git administration.");

        // Git's two pointers must identify one another, and the worktree administration must be an ordinary
        // directory directly under the registered parent's own worktrees directory.
        string adminPath = Path.GetFullPath(GitPath(checkout, isolated, "--absolute-git-dir"));
        string leaf = Path.GetFileName(adminPath);
        using OpenedDirectory worktrees = administration.OpenDirectory("worktrees");
        if (!SafeName(leaf) || !SameDirectory(worktrees, Path.GetDirectoryName(adminPath)!))
            throw new ProviderRefusedException("guard.unavailable: the worktree's administration is outside the registered clone.");

        using OpenedDirectory linked = worktrees.OpenDirectory(leaf);
        string pointer = ReadPointer(root, ".git");
        const string prefix = "gitdir: ";
        if (!SameDirectory(linked, adminPath) || !pointer.StartsWith(prefix, StringComparison.Ordinal)
            || !SameDirectory(linked, Path.GetFullPath(pointer[prefix.Length..], checkout))
            || !SamePointer(root, ".git", Path.GetFullPath(ReadPointer(linked, "gitdir"), adminPath))
            || !SameDirectory(administration, Path.GetFullPath(ReadPointer(linked, "commondir"), adminPath)))
            throw new ProviderRefusedException("guard.unavailable: the worktree and the registered clone do not identify each other.");
    }

    private static bool SameDirectory(OpenedDirectory verified, string reported)
    {
        using OpenedDirectory directory = OpenUnredirectedRoot(reported, windowsRelativeEntries: true);
        return verified.Identity == directory.Identity;
    }

    private static bool SamePointer(OpenedDirectory verified, string name, string reported)
    {
        using OpenedDirectory directory = OpenUnredirectedRoot(Path.GetDirectoryName(reported)!, windowsRelativeEntries: true);
        if (verified.Identity != directory.Identity) return false;
        string leaf = Path.GetFileName(reported);
        using var expected = verified.OpenFile(name, verified.Classify(name), out _);
        using var actual = directory.OpenFile(leaf, directory.Classify(leaf), out _);
        return SameFile(expected, actual);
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

    private static bool EffectiveHooks(string checkout, Location location, OpenedDirectory? hooks)
    {
        using OpenedDirectory administration = OpenAdministration(location);
        return EffectiveHooks(checkout, administration, hooks);
    }

    private static bool EffectiveHooks(string checkout, OpenedDirectory administration, OpenedDirectory? hooks)
    {
        // Only this probe reads effective configuration. Git evaluates its scopes and include conditions as data.
        var info = new ProcessStartInfo("git") { WorkingDirectory = checkout, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false };
        foreach (string name in GitRouting.Names.Where(n => !n.StartsWith("GIT_CONFIG", StringComparison.Ordinal)))
            info.Environment.Remove(name);
        foreach (string argument in new[] { "--no-pager", "rev-parse", "--path-format=absolute", "--git-path", "hooks" })
            info.ArgumentList.Add(argument);
        string effective = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Read(info)));
        try
        {
            if (hooks is not null) return SameDirectory(hooks, effective);
            // There is no identity to compare on first install. Only an absent entry with the exact
            // default name under the verified administrative directory can be created.
            return Path.GetFileName(effective) == "hooks"
                && Path.GetDirectoryName(effective) is string parent && SameDirectory(administration, parent)
                && !administration.HasEntry("hooks");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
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
        try
        {
            if (location.LegacyRegistration is { } legacy)
            {
                using OpenedDirectory selected = OpenUnredirectedRoot(legacy.Path, windowsRelativeEntries: true);
                if (selected.Identity != legacy.Identity || CheckoutContaining(legacy.Path, refuseBare: true) != location.Root)
                    throw ChangedCheckout();
            }
            return OpenAdministration(location);
        }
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

    private static OpenedDirectory? OpenDefaultHooks(OpenedDirectory administration)
        => administration.HasEntry("hooks") ? administration.OpenDirectory("hooks") : null;

    private static ProviderRefusedException ChangedCheckout()
        => new("guard.unavailable: the recorded checkout or its Git administration has changed.");

    private static bool SameEstateRoot(string recorded, string selected)
    {
        if (!Path.IsPathFullyQualified(recorded) || !Path.IsPathFullyQualified(selected)) return false;
        try
        {
            using OpenedDirectory expected = OpenRoot(recorded);
            using OpenedDirectory actual = OpenRoot(selected);
            return expected.Identity == actual.Identity;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
