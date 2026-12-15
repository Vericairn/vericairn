// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Adapters.Git.GitPushGuardShim;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

/// <summary>Manages pre-push in the clone's own hooks directory without executing repository programs.</summary>
internal static partial class GitPushGuardHooks
{
    private const int HookLimit = 64 * 1024;
    private const string Shadowed = "core.hooksPath sets an effective hooks directory outside the clone's own hooks directory";
    private const string RecoverOriginal = "guard.unavailable: the saved pre-push hook needs recovery. Restore it in the verified clone before removing its inventory entry.";

    internal sealed record Finding(string State, string Detail);

    internal static void CheckInstall(Location location, string estate, string repository, bool keepExisting)
    {
        RequireUnshadowed(location);
        using OpenedDirectory? hooks = OpenHooks(location);
        if (hooks is not null)
            _ = InstallationPrevious(hooks, location, estate, repository, keepExisting, ReadHook(hooks, Hook));
    }

    internal static void Install(Location location, string estate, string repository, IReadOnlyList<string> commandLine,
        bool keepExisting, Action? publish = null) => Manage(location, () =>
    {
        RequireUnshadowed(location);
        using OpenedDirectory hooks = OpenHooks(location, create: true)!;
        HookFile? current = ReadHook(hooks, Hook);
        string? previous = InstallationPrevious(hooks, location, estate, repository, keepExisting, current);
        byte[] shim = CreateClone(commandLine, estate, repository, location.Identity, previous);
        if (current is { Executable: true } && current.Bytes.AsSpan().SequenceEqual(shim))
        {
            RequirePublished(location, current.Identity, shim);
            publish?.Invoke();
            return;
        }

        string? parked = current is null ? null : current.Binding is null ? Previous : TemporaryName();
        if (current is not null) Park(hooks, Hook, parked!, current.Identity);
        string? installed = null;
        bool committed = false;
        try
        {
            installed = Publish(hooks, Hook, shim, overwrite: false);
            RequirePublished(location, installed, shim);
            publish?.Invoke();
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                if (installed is not null) RemoveInspected(hooks, Hook, installed);
                if (parked is not null) Restore(hooks, parked);
            }
            else if (parked is not null && parked != Previous)
            {
                hooks.Remove(parked);
            }
        }
    });

    private static string? InstallationPrevious(OpenedDirectory hooks, Location location, string estate, string repository,
        bool keepExisting, HookFile? current)
    {
        if (current?.Binding is { } ours)
        {
            RequireBinding(ours, location, estate, repository);
            return PreviousHook(hooks, ours)?.Identity;
        }
        if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
        if (current is null) return null;
        if (OlderContract(current.Bytes))
            throw new ProviderRefusedException("guard.unavailable: the pre-push hook uses an older guard contract. Recover that hook before installing the current guard.");
        if (!keepExisting)
            throw new ProviderRefusedException("guard.unavailable: a pre-push hook already exists. Use --keep-existing to run it after the guard.");
        if (!current.Executable)
            throw new ProviderRefusedException("guard.unavailable: the existing pre-push hook is not executable. Make it executable before saving it.");
        return current.Identity;
    }

    internal static void Remove(Location location, string estate, string repository) => Manage(location, () =>
    {
        using OpenedDirectory? hooks = OpenHooks(location);
        if (hooks is null) return;
        HookFile? current = ReadHook(hooks, Hook);
        if (current is null)
        {
            if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
            return;
        }
        Binding binding = current.Binding ?? throw new ProviderRefusedException("guard.unavailable: the pre-push hook belongs to another program or an older guard contract.");
        RequireBinding(binding, location, estate, repository);
        HookFile? previous = PreviousHook(hooks, binding);
        string parked = TemporaryName();
        Park(hooks, Hook, parked, current.Identity);
        try
        {
            if (previous is not null) Park(hooks, Previous, Hook, previous.Identity);
        }
        catch
        {
            Restore(hooks, parked);
            throw;
        }
        hooks.Remove(parked);
    });

    internal static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair)
        => Probe(path, estate, repository, commandLine, repair, expectedIdentity: null, requireIdentity: false);

    internal static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair,
        string? expectedIdentity)
        => Probe(path, estate, repository, commandLine, repair, expectedIdentity, requireIdentity: true);

    private static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair,
        string? expectedIdentity, bool requireIdentity)
    {
        Location location;
        try
        {
            location = Locate(path);
            if (requireIdentity && (!SamePath(path, location.Root) || location.Identity != expectedIdentity))
                return new("unavailable", "the recorded checkout or its Git administration could not be verified");
        }
        catch (ProviderRefusedException exception) { return new("unavailable", exception.Message); }
        if (location.Shadowed) return new("missing", Shadowed);
        try
        {
            Finding Inspect()
            {
                if (!EffectiveHooks(location.Root, location.Hooks)) return new("missing", Shadowed);
                using OpenedDirectory? hooks = OpenHooks(location);
                HookFile? current = hooks is null ? null : ReadHook(hooks, Hook);
                if (hooks is null || current is null)
                    return new("missing", hooks?.HasEntry(Previous) == true ? RecoverOriginal : "no pre-push hook");
                if (current.Binding is not { } binding)
                    return new("missing", OlderContract(current.Bytes) ? "the pre-push hook uses an older guard contract"
                        : "the pre-push hook belongs to another program or estate");
                if (!Matches(binding, location, estate, repository))
                    return new("missing", "the pre-push hook belongs to another checkout, repository, or estate");
                string? previous = PreviousHook(hooks, binding)?.Identity;
                byte[] expected = CreateClone(commandLine, estate, repository, location.Identity, previous);
                bool stale = !current.Bytes.AsSpan().SequenceEqual(expected);
                if (commandLine.Any(path => !File.Exists(path)))
                    return new("missing", "the current command line cannot run or reinstall the guard");
                if (!stale && current.Executable) return new("present", $"pre-push guard contract {Contract}");
                if (!repair) return new("missing", stale ? "the pre-push guard launcher path is stale" : "the pre-push guard is not executable");

                string parked = TemporaryName();
                Park(hooks, Hook, parked, current.Identity);
                string? repaired = null;
                try
                {
                    repaired = Publish(hooks, Hook, expected, overwrite: false);
                    RequirePublished(location, repaired, expected);
                }
                catch
                {
                    if (repaired is not null) RemoveInspected(hooks, Hook, repaired);
                    Restore(hooks, parked);
                    throw;
                }
                hooks.Remove(parked);
                return new("present", $"repaired pre-push guard contract {Contract}");
            }

            return repair ? Manage(location, Inspect) : Inspect();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException or ArgumentException)
        {
            return new("missing", "the pre-push guard or its saved hook could not be verified or repaired");
        }
    }

    internal static void RequirePresent(string directory, string registeredDirectory, string? registeredIdentity, string estate, string repository)
    {
        try
        {
            Location parent = Locate(registeredDirectory);
            if (parent.Identity != registeredIdentity) throw ChangedCheckout();
            VerifyCheckout(directory, parent);
            if (!EffectiveHooks(directory, parent.Hooks)) throw new ProviderRefusedException(Shadowed);
            using OpenedDirectory? hooks = OpenHooks(parent);
            if (hooks is not null && ReadHook(hooks, Hook) is { Executable: true, Binding: { } binding }
                && Matches(binding, parent, estate, repository) && binding.Command.All(File.Exists))
            {
                _ = PreviousHook(hooks, binding);
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or ProviderRefusedException)
        {
            throw new ProviderRefusedException("The worktree's pre-push guard could not be verified. Run vericairn doctor.", exception);
        }
        throw new ProviderRefusedException("The worktree must share the registered clone's current executable pre-push guard. Run vericairn doctor.");
    }

    internal static ProcessResult RunSavedHook(string directory, string shim, string input, string estate, string repository,
        string remoteName, string remoteAddress, CancellationToken cancellationToken)
    {
        try
        {
            string path = Path.GetFullPath(shim, directory);
            string hooksPath = Path.GetDirectoryName(path)!;
            string administration = Path.GetDirectoryName(hooksPath)!;
            if (Path.GetDirectoryName(administration) is not string root) throw ChangedCheckout();
            Location parent = Locate(root);
            if (!SamePath(path, Path.Combine(parent.Hooks, Hook))) throw ChangedCheckout();
            return Manage(parent, () =>
            {
                VerifyCheckout(directory, parent);
                if (!EffectiveHooks(directory, parent.Hooks)) throw new ProviderRefusedException(Shadowed);
                using OpenedDirectory? hooks = OpenHooks(parent);
                if (hooks is null || ReadHook(hooks, Hook) is not { Executable: true, Binding: { } binding }
                    || !Matches(binding, parent, estate, repository) || PreviousHook(hooks, binding) is not { } previous)
                    throw new ProviderRefusedException(RecoverOriginal);

                var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                // Use the installed Git's shell on every platform, passing paths and remote arguments separately.
                const string alias = "alias.vericairn-saved-hook=!f() { input=$1; shift; exec \"$@\" < \"$input\"; }; f";
                foreach (string argument in new[] { "--no-pager", "-c", alias, "vericairn-saved-hook",
                    ShellPath(Path.GetFullPath(input, directory)), ShellPath(Path.Combine(parent.Hooks, Previous)), remoteName, remoteAddress })
                    start.ArgumentList.Add(argument);
                using var saved = hooks.OpenPinnedRead(Previous);
                if (Identity(saved) != previous.Identity || !hooks.CanExecute(Previous))
                    throw new ProviderRefusedException(RecoverOriginal);
                return BoundedProcess.Run(start, TimeSpan.FromMinutes(5), cancellationToken: cancellationToken);
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ProviderRefusedException("guard.unavailable: the saved pre-push hook's identity or location could not be verified.", exception);
        }
    }

    private static void RequireUnshadowed(Location location)
    {
        if (location.Shadowed || !EffectiveHooks(location.Root, location.Hooks))
            throw new ProviderRefusedException("guard.unavailable: " + Shadowed + ".");
    }

    private static void RequirePublished(Location location, string identity, byte[] expected)
    {
        RequireUnshadowed(location);
        using OpenedDirectory? hooks = OpenHooks(location);
        if (hooks is null || ReadHook(hooks, Hook) is not { Executable: true } installed || installed.Identity != identity
            || !installed.Bytes.AsSpan().SequenceEqual(expected))
            throw new ProviderRefusedException("guard.unavailable: the installed shim is unavailable or its execution is denied.");
    }

    private static HookFile? PreviousHook(OpenedDirectory hooks, Binding binding)
    {
        if (binding.SavedHookIdentity is null)
        {
            if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
            return null;
        }
        return ReadHook(hooks, Previous) is { Executable: true } previous && previous.Identity == binding.SavedHookIdentity
            ? previous : throw new ProviderRefusedException(RecoverOriginal);
    }

    private static bool Matches(Binding binding, Location location, string estate, string repository)
        => binding.CloneIdentity == location.Identity && binding.Estate is not null && SamePath(binding.Estate, estate)
            && binding.Repository == repository;

    private static void RequireBinding(Binding binding, Location location, string estate, string repository)
    {
        if (!Matches(binding, location, estate, repository))
            throw new ProviderRefusedException("guard.unavailable: the pre-push guard belongs to another checkout, repository, or estate.");
    }

    private static string ShellPath(string path) => OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    private static void Manage(Location location, Action action) => Manage(location, () => { action(); return true; });

    private static T Manage<T>(Location location, Func<T> action)
    {
        using var held = new Mutex(false, "vericairn-guard-" + location.AdministrationIdentity);
        try
        {
            if (!held.WaitOne(TimeSpan.FromSeconds(10)))
                throw new ProviderRefusedException("guard.unavailable: another operation is managing this clone's pre-push guard.");
        }
        catch (AbandonedMutexException) { /* The OS granted the lock after the preceding process exited. */ }
        try { return action(); }
        finally { held.ReleaseMutex(); }
    }

    // Preserve the inspected entry, then verify what the rename actually moved. All publications use
    // no-replace, so even a competing tool outside the guard lock cannot have its new file overwritten.
    private static void Park(OpenedDirectory hooks, string name, string destination, string expectedIdentity)
    {
        RequireEntry(hooks, name, expectedIdentity);
        hooks.Move(name, hooks, destination, overwrite: false);
        try { RequireEntry(hooks, destination, expectedIdentity); }
        catch
        {
            Restore(hooks, destination, name);
            throw;
        }
    }

    private static void Restore(OpenedDirectory hooks, string parked, string name = Hook)
    {
        try { hooks.Move(parked, hooks, name, overwrite: false); }
        catch (IOException exception)
        {
            throw new ProviderRefusedException($"guard.unavailable: the hook could not be restored. Recover {parked} in the verified clone.", exception);
        }
    }

    private static void RemoveInspected(OpenedDirectory hooks, string leaf, string identity)
    {
        string parked = TemporaryName();
        Park(hooks, leaf, parked, identity);
        hooks.Remove(parked);
    }

    private static void RequireEntry(OpenedDirectory hooks, string leaf, string expectedIdentity)
    {
        using var file = hooks.OpenFile(leaf, hooks.Classify(leaf), out _);
        if (Identity(file) != expectedIdentity)
            throw new IOException("The inspected hook changed before it could be replaced.");
    }

    private sealed record HookFile(byte[] Bytes, bool Executable, string Identity, Binding? Binding);

    private static HookFile? ReadHook(OpenedDirectory hooks, string leaf)
    {
        if (!hooks.HasEntry(leaf)) return null;
        using var stream = new FileStream(hooks.OpenFile(leaf, hooks.Classify(leaf), out _), FileAccess.Read);
        bool executable = hooks.CanExecute(leaf);
        string identity = Identity(stream.SafeFileHandle);
        var bytes = new byte[HookLimit + 1];
        int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        RequireEntry(hooks, leaf, identity);
        if (length > HookLimit) return new([], executable, identity, null);
        Array.Resize(ref bytes, length);
        return new(bytes, executable, identity, ReadBinding(bytes));
    }
}
