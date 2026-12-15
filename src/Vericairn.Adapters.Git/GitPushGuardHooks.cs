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

    internal static void CheckInstall(Location location, string estate, string repository, bool keepExisting,
        string? registration = null) => Manage(location, () =>
    {
        using OpenedDirectory? hooks = OpenHooks(location);
        RequireUnshadowed(location, hooks);
        if (hooks is not null)
        {
            if (RecoverReplacement(hooks, location, estate, repository, installing: true, registration,
                keepExisting: keepExisting, verifyOnly: true)) return;
            _ = InstallationPrevious(hooks, location, estate, repository, keepExisting, ReadHook(hooks, Hook));
        }
    });

    internal static void Install(Location location, string estate, string repository, IReadOnlyList<string> commandLine,
        bool keepExisting, Action? publish = null, Action<string>? checkpoint = null, string? registration = null) => Manage(location, () =>
    {
        if (registration is not null && publish is null) throw new ArgumentNullException(nameof(publish));
        using (OpenedDirectory? existing = OpenHooks(location)) RequireUnshadowed(location, existing);
        using OpenedDirectory hooks = OpenHooks(location, create: true)!;
        RequireUnshadowed(location, hooks);
        if (RecoverReplacement(hooks, location, estate, repository, installing: true, registration,
            commandLine, keepExisting, publish, checkpoint)) return;
        HookFile? current = ReadHook(hooks, Hook);
        string? previous = InstallationPrevious(hooks, location, estate, repository, keepExisting, current);
        byte[] shim = CreateClone(commandLine, estate, repository, location.Identity, previous);
        if (current is { Executable: true } && current.Bytes.AsSpan().SequenceEqual(shim))
        {
            RequirePublished(location, current.Identity, shim);
            if (registration is not null) RegisterExisting(hooks, location, current, registration, publish!, checkpoint);
            else PublishRegistration(publish, checkpoint);
            return;
        }

        Replace(hooks, location, current, shim, publish, checkpoint, registration);
    });

    private static string? InstallationPrevious(OpenedDirectory hooks, Location location, string estate, string repository,
        bool keepExisting, HookFile? current)
    {
        if (current?.Binding is { } ours)
        {
            RequireBinding(ours, location, estate, repository);
            HookFile? previous = PreviousHook(hooks, ours);
            if (previous is not null) RequireChainable(hooks, Previous, previous.Identity);
            return previous?.Identity;
        }
        if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
        if (current is null) return null;
        if (OlderContract(current.Bytes))
            throw new ProviderRefusedException("guard.unavailable: the pre-push hook uses an older guard contract. Recover that hook before installing the current guard.");
        if (!keepExisting)
            throw new ProviderRefusedException("guard.unavailable: a pre-push hook already exists. Use --keep-existing to run it after the guard.");
        if (!current.Executable)
            throw new ProviderRefusedException("guard.unavailable: the existing pre-push hook is not executable. Make it executable before saving it.");
        RequireChainable(hooks, Hook, current.Identity);
        return current.Identity;
    }

    internal static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair,
        Action<string>? checkpoint = null)
        => Probe(path, estate, repository, commandLine, repair, expectedIdentity: null, requireIdentity: false, checkpoint);

    internal static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair,
        string? expectedIdentity)
        => Probe(path, estate, repository, commandLine, repair, expectedIdentity, requireIdentity: true, checkpoint: null);

    private static Finding Probe(string path, string estate, string repository, IReadOnlyList<string> commandLine, bool repair,
        string? expectedIdentity, bool requireIdentity, Action<string>? checkpoint)
    {
        Location location;
        try
        {
            location = requireIdentity ? LocateExact(path) : Locate(path);
            if (requireIdentity && location.Identity != expectedIdentity)
                return new("unavailable", "the recorded checkout or its Git administration could not be verified");
        }
        catch (ProviderRefusedException exception) { return new("unavailable", exception.Message); }
        if (location.Shadowed) return new("missing", Shadowed);
        try
        {
            Finding Inspect()
            {
                using OpenedDirectory? hooks = OpenHooks(location);
                if (!EffectiveHooks(location.Root, location, hooks)) return new("missing", Shadowed);
                if (hooks is not null) RecoverReplacement(hooks, location, estate, repository, installing: false, commandLine: commandLine);
                HookFile? current = hooks is null ? null : ReadHook(hooks, Hook);
                if (hooks is null || current is null)
                    return new("missing", hooks?.HasEntry(Previous) == true ? RecoverOriginal : "no pre-push hook");
                if (current.Binding is not { } binding)
                    return new("missing", OlderContract(current.Bytes) ? "the pre-push hook uses an older guard contract"
                        : "the pre-push hook belongs to another program or estate");
                if (!Matches(binding, location, estate, repository))
                    return new("missing", "the pre-push hook belongs to another checkout, repository, or estate");
                string? previous = PreviousHook(hooks, binding)?.Identity;
                if (previous is not null) RequireChainable(hooks, Previous, previous);
                byte[] expected = CreateClone(commandLine, estate, repository, location.Identity, previous);
                bool stale = !current.Bytes.AsSpan().SequenceEqual(expected);
                if (commandLine.Any(path => !File.Exists(path)))
                    return new("missing", "the current command line cannot run or reinstall the guard");
                if (!stale && current.Executable) return new("present", $"pre-push guard contract {Contract}");
                if (!repair)
                {
                    string detail = OlderContract(current.Bytes) ? "the pre-push guard uses a prior contract"
                        : stale ? "the pre-push guard launcher path is stale" : "the pre-push guard is not executable";
                    return new("missing", detail);
                }

                Replace(hooks, location, current, expected, publish: null, checkpoint);
                return new("present", $"repaired pre-push guard contract {Contract}");
            }

            return Manage(location, Inspect);
        }
        catch (ProviderRefusedException exception) when (exception.Message == EnrollmentPending)
        {
            return new("missing", exception.Message);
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
            using OpenedDirectory? hooks = OpenHooks(parent);
            if (!EffectiveHooks(directory, parent, hooks)) throw new ProviderRefusedException(Shadowed);
            if (hooks is not null && ReadHook(hooks, Hook) is { Executable: true, Binding: { } binding }
                && Matches(binding, parent, estate, repository) && binding.Command.All(File.Exists))
            {
                if (PreviousHook(hooks, binding) is { } previous) RequireChainable(hooks, Previous, previous.Identity);
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or ProviderRefusedException)
        {
            throw new ProviderRefusedException("The worktree's pre-push guard could not be verified. Run vericairn doctor.", exception);
        }
        throw new ProviderRefusedException("The worktree must share the registered clone's current executable pre-push guard. Run vericairn doctor.");
    }

    private static void RequireUnshadowed(Location location, OpenedDirectory? hooks)
    {
        if (location.Shadowed || !EffectiveHooks(location.Root, location, hooks))
            throw new ProviderRefusedException("guard.unavailable: " + Shadowed + ".");
    }

    private static void RequirePublished(Location location, string identity, byte[] expected)
    {
        using OpenedDirectory? hooks = OpenHooks(location);
        RequireUnshadowed(location, hooks);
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

    private static void RequireEntry(OpenedDirectory hooks, string leaf, string expectedIdentity, bool allowPair = false)
    {
        var entry = hooks.Classify(leaf);
        if (allowPair && entry.Links is not (1 or 2)) throw new IOException("The parked hook has an unexpected link count.");
        using var file = hooks.OpenFile(leaf, entry, out _, singleLink: !allowPair);
        if (Identity(file) != expectedIdentity)
            throw new IOException("The inspected hook changed before it could be replaced.");
    }

    private sealed record HookFile(byte[] Bytes, bool Executable, string Identity, Binding? Binding, bool Truncated = false);

    private static HookFile? ReadHook(OpenedDirectory hooks, string leaf, bool allowPair = false)
    {
        if (!hooks.HasEntry(leaf)) return null;
        var entry = hooks.Classify(leaf);
        if (allowPair && entry.Links is not (1 or 2)) throw new IOException("The parked hook has an unexpected link count.");
        using var stream = new FileStream(hooks.OpenFile(leaf, entry, out _, singleLink: !allowPair), FileAccess.Read);
        bool executable = hooks.CanExecute(leaf);
        string identity = Identity(stream.SafeFileHandle);
        var bytes = new byte[HookLimit + 1];
        int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        RequireEntry(hooks, leaf, identity, allowPair);
        if (length > HookLimit) return new([], executable, identity, null, Truncated: true);
        Array.Resize(ref bytes, length);
        return new(bytes, executable, identity, ReadBinding(bytes));
    }
}
