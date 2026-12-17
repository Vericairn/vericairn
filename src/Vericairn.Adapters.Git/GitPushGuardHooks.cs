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
        RequirePrivateClone(location, hooks);
        RequireUnshadowed(location, hooks);
        if (hooks is not null)
        {
            if (RecoverReplacement(hooks, location, estate, repository, installing: true, registration,
                keepExisting: keepExisting, verifyOnly: true)) return;
            HookFile? current = InstallationIncumbent(hooks, out bool suffixed);
            _ = InstallationPrevious(hooks, location, estate, repository, keepExisting, current, suffixed);
        }
    });

    internal static void Install(Location location, string estate, string repository, IReadOnlyList<string> commandLine,
        bool keepExisting, Action? publish = null, Action<string>? checkpoint = null, string? registration = null) => Manage(location, () =>
    {
        if (registration is not null && publish is null) throw new ArgumentNullException(nameof(publish));
        using (OpenedDirectory? existing = OpenHooks(location))
        {
            RequirePrivateClone(location, existing);
            RequireUnshadowed(location, existing);
        }
        using OpenedDirectory hooks = OpenHooks(location, create: true)!;
        RequireUnshadowed(location, hooks);
        bool retrying = hooks.HasEntry(StagingName) || hooks.HasEntry(IntentName);
        if (RecoverReplacement(hooks, location, estate, repository, installing: true, registration,
            commandLine, keepExisting, publish, checkpoint))
        {
            // Recovery published this registration with its verified shim. The installer may
            // have moved since then, so still verify or replace the shim for this command.
            publish = null;
            registration = null;
        }
        if (retrying && !RunnableCommand(commandLine))
            throw new ProviderRefusedException("guard.unavailable: the current command line cannot install or run the guard.");
        HookFile? current = InstallationIncumbent(hooks, out bool suffixed);
        (string? previous, bool previousWasSuffixed) = InstallationPrevious(hooks, location, estate, repository, keepExisting,
            current, suffixed);
        byte[] shim = CreateClone(commandLine, estate, repository, location.Identity, previous, previousWasSuffixed);
        if (current is { Executable: true } && current.Bytes.AsSpan().SequenceEqual(shim))
        {
            RequirePublished(location, current.Identity, shim);
            if (registration is not null) RegisterExisting(hooks, location, current, registration, publish!, checkpoint);
            else PublishRegistration(publish, checkpoint);
            return;
        }

        Replace(hooks, location, current, shim, publish, checkpoint, registration, suffixed);
    });

    // Git for Windows checks the extensionless entry first, then falls back to the executable suffix.
    internal static string? IncumbentName(OpenedDirectory hooks)
    {
        if (hooks.HasEntry(Hook)) return Hook;
        if (OperatingSystem.IsWindows() && hooks.HasEntry(HookWithExecutableSuffix)) return HookWithExecutableSuffix;
        return null;
    }

    private static HookFile? InstallationIncumbent(OpenedDirectory hooks, out bool suffixed)
    {
        string? leaf = IncumbentName(hooks);
        suffixed = leaf == HookWithExecutableSuffix;
        HookFile? incumbent = leaf is null ? null : ReadHook(hooks, leaf);
        return suffixed && incumbent is not null ? incumbent with { Binding = null } : incumbent;
    }

    private static (string? Identity, bool Suffixed) InstallationPrevious(OpenedDirectory hooks, Location location,
        string estate, string repository, bool keepExisting, HookFile? current, bool suffixed)
    {
        if (current?.Binding is { } ours)
        {
            RequireBinding(ours, location, estate, repository);
            HookFile? previous = PreviousHook(hooks, ours);
            if (previous is not null) RequireChainable(hooks, Previous, previous.Identity);
            return (previous?.Identity, ours.SavedHookWasSuffixed);
        }
        if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
        if (current is null) return (null, false);
        string leaf = suffixed ? HookWithExecutableSuffix : Hook;
        if (OlderContract(current.Bytes))
            throw new ProviderRefusedException($"guard.unavailable: the {leaf} hook uses an older guard contract. Recover that hook before installing the current guard.");
        if (!keepExisting) throw KeepHookConsent(leaf);
        if (!current.Executable)
            throw new ProviderRefusedException($"guard.unavailable: the existing {leaf} hook is not executable. Make it executable before saving it.");
        RequireChainable(hooks, leaf, current.Identity);
        return (current.Identity, suffixed);
    }

    private static ProviderRefusedException KeepHookConsent(string leaf)
        => new($"guard.unavailable: a {leaf} hook already exists. Use --keep-existing to run it after the guard.");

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
                if (IsSharedClone(location, hooks)) return new("missing", SharedUnixCheckout);
                if (!EffectiveHooks(location.Root, location, hooks)) return new("missing", Shadowed);
                RequirePrePushEnabled(location.Root);
                if (hooks is not null) RecoverReplacement(hooks, location, estate, repository, installing: false, commandLine: commandLine);
                HookFile? current = hooks is null ? null : ReadHook(hooks, Hook);
                if (hooks is null || current is null)
                {
                    if (hooks?.HasEntry(Previous) == true) return new("missing", RecoverOriginal);
                    if (OperatingSystem.IsWindows() && hooks?.HasEntry(HookWithExecutableSuffix) == true)
                        return new("missing", "the pre-push.exe hook belongs to another program or estate");
                    return new("missing", "no pre-push hook");
                }
                if (current.Binding is not { } binding)
                    return new("missing", OlderContract(current.Bytes) ? "the pre-push hook uses an older guard contract"
                        : "the pre-push hook belongs to another program or estate");
                if (!Matches(binding, location, estate, repository))
                    return new("missing", "the pre-push hook belongs to another checkout, repository, or estate");
                if (!RunnableCommand(commandLine)) return new("missing", "the current command line cannot run or reinstall the guard");
                byte[] expected = ExpectedHook(hooks, location, estate, repository, binding, commandLine);
                string? cleanup = !OperatingSystem.IsWindows() && binding.SavedHookIdentity is not null
                    ? CheckUnixSnapshot(location, hooks) : null;
                string suffix = cleanup is null ? string.Empty : ". " + cleanup;
                if (CurrentHookDetail(current, expected) is not { } detail)
                    return new("present", $"pre-push guard contract {Contract}" + suffix);
                if (!repair) return new("missing", detail);

                Replace(hooks, location, current, expected, publish: null, checkpoint);
                return new("present", $"repaired pre-push guard contract {Contract}" + suffix);
            }

            return Manage(location, Inspect);
        }
        catch (ProviderRefusedException exception) when (exception.Message == EnrollmentPending)
        {
            return new("missing", "source enrollment was interrupted. If the original reservation is unavailable, have the operator "
                + "verify the checkout and Git administration, the hook journal, the resource provenance, and the original consent before recovery.");
        }
        catch (ProviderRefusedException exception) when (exception.Message.StartsWith(SnapshotUnavailable, StringComparison.Ordinal)
            || IsPrePushEventRefusal(exception))
        {
            return new("missing", exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException or ArgumentException)
        {
            return new("missing", "the pre-push guard or its saved hook could not be verified or repaired");
        }
    }

    internal static void RequirePresent(string directory, string registeredDirectory, string? registeredIdentity, string estate,
        string repository, IReadOnlyList<string> commandLine)
    {
        try
        {
            Location parent = Locate(registeredDirectory);
            if (parent.Identity != registeredIdentity) throw ChangedCheckout();
            VerifyCheckout(directory, parent);
            using OpenedDirectory? hooks = OpenHooks(parent);
            RequirePrivateClone(parent, hooks);
            if (!EffectiveHooks(directory, parent, hooks)) throw new ProviderRefusedException(Shadowed);
            RequirePrePushEnabled(directory);
            if (hooks is not null && ReadHook(hooks, Hook) is { Binding: { } binding } current
                && Matches(binding, parent, estate, repository))
            {
                if (!RunnableCommand(commandLine)) throw new ProviderRefusedException("The current command line cannot run the guard.");
                byte[] expected = ExpectedHook(hooks, parent, estate, repository, binding, commandLine);
                if (!OperatingSystem.IsWindows() && binding.SavedHookIdentity is not null)
                    _ = CheckUnixSnapshot(parent, hooks);
                if (CurrentHookDetail(current, expected) is not { } detail) return;
                throw new ProviderRefusedException(detail);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or ProviderRefusedException)
        {
            throw new ProviderRefusedException("The worktree's pre-push guard could not be verified. Run vericairn doctor.", exception);
        }
        throw new ProviderRefusedException("The worktree must share the registered clone's current executable pre-push guard. Run vericairn doctor.");
    }

    private static bool RunnableCommand(IReadOnlyList<string> commandLine)
        => commandLine.Count is 1 or 2 && CanExecutePath(commandLine[0])
            && (commandLine.Count == 1 || CanReadPath(commandLine[1]));

    private static byte[] ExpectedHook(OpenedDirectory hooks, Location location, string estate, string repository, Binding binding,
        IReadOnlyList<string> commandLine)
    {
        string? previous = PreviousHook(hooks, binding)?.Identity;
        if (previous is not null) RequireChainable(hooks, Previous, previous);
        return CreateClone(commandLine, estate, repository, location.Identity, previous, binding.SavedHookWasSuffixed);
    }

    private static string? CurrentHookDetail(HookFile current, byte[] expected)
        => OlderContract(current.Bytes) ? "the pre-push guard uses a prior contract"
            : !current.Bytes.AsSpan().SequenceEqual(expected) ? "the pre-push guard launcher path is stale"
            : !current.Executable ? "the pre-push guard is not executable" : null;

    private static void RequireUnshadowed(Location location, OpenedDirectory? hooks)
    {
        if (location.Shadowed || !EffectiveHooks(location.Root, location, hooks))
            throw new ProviderRefusedException("guard.unavailable: " + Shadowed + ".");
        RequirePrePushEnabled(location.Root);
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
        if (binding.SavedHookWasSuffixed && hooks.HasEntry(HookWithExecutableSuffix))
            throw new ProviderRefusedException(RecoverOriginal);
        if (binding.SavedHookIdentity is null)
        {
            if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
            return null;
        }
        return ReadHook(hooks, Previous) is { Executable: true } previous && previous.Identity == binding.SavedHookIdentity
            ? previous : throw new ProviderRefusedException(RecoverOriginal);
    }

    private static bool Matches(Binding binding, Location location, string estate, string repository)
        => binding.CloneIdentity == location.Identity && binding.Estate is not null && SameEstateRoot(binding.Estate, estate)
            && binding.Repository == repository;

    private static void RequireBinding(Binding binding, Location location, string estate, string repository)
    {
        if (!Matches(binding, location, estate, repository))
            throw new ProviderRefusedException("guard.unavailable: the pre-push guard belongs to another checkout, repository, or estate.");
    }

    private static void Manage(Location location, Action action) => Manage(location, () => { action(); return true; });

    private static T Manage<T>(Location location, Func<T> action)
    {
        using OpenedDirectory administration = OpenAdministration(location);
        return WithAdministrationLock(administration, action);
    }

    // The caller owns the verified directory handle for the duration of the action.
    internal static T WithAdministrationLock<T>(OpenedDirectory administration, Func<T> action)
    {
        const string busy = "guard.unavailable: another operation is managing this clone's pre-push guard.";
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        if (!OperatingSystem.IsWindows())
        {
            // Serialize on the administration itself, independent of runtime directories and aliases.
            if (!administration.TryLockUnixExclusive(timeout)) throw new ProviderRefusedException(busy);
            return action();
        }

        string name = "vericairn-guard-" + administration.Identity;
        using var held = new Mutex(false, @"Global\" + name);
        try
        {
            if (!held.WaitOne(timeout)) throw new ProviderRefusedException(busy);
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
