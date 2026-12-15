// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Runtime.Providers;
using static Vericairn.Adapters.Git.GitPushGuardShim;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    private sealed record Removal(string Checkout, string Estate, string Repository, string Shim, string ShimDigest,
        string? Restored, string? RestoredDigest);

    internal static void Remove(Location location, string estate, string repository, string? evidence = null,
        Action<string>? begin = null, Action? publish = null) => Manage(location, () =>
    {
        using OpenedDirectory? hooks = OpenHooks(location);
        if (hooks is null)
        {
            if (evidence is not null) throw new ProviderRefusedException(RecoverOriginal);
            publish?.Invoke();
            return;
        }
        RecoverReplacement(hooks, location, estate, repository, installing: false);
        HookFile? current = ReadHook(hooks, Hook);
        if (evidence is null && current is null)
        {
            if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
            publish?.Invoke();
            return;
        }

        Removal removal = evidence is null ? PlanRemoval() : ReadRemoval(evidence, location, estate, repository);
        if (current?.Identity == removal.Shim)
        {
            Binding binding = current.Binding ?? throw new ProviderRefusedException(RecoverOriginal);
            RequireBinding(binding, location, estate, repository);
            if (Digest(current.Bytes) != removal.ShimDigest || PreviousHook(hooks, binding)?.Identity != removal.Restored)
                throw new ProviderRefusedException(RecoverOriginal);
            if (removal.Restored is { } saved)
            {
                using (VerifiedRestored(hooks, Previous, saved, removal.RestoredDigest)) { }
                hooks.Move(Previous, hooks, Hook, overwrite: true, sourceIdentity: saved, targetIdentity: current.Identity);
            }
            else hooks.Remove(Hook, current.Identity);
        }

        if (hooks.HasEntry(Previous)) throw new ProviderRefusedException(RecoverOriginal);
        if (removal.Restored is { } restored)
        {
            using FileStream pinned = VerifiedRestored(hooks, Hook, restored, removal.RestoredDigest);
            publish?.Invoke();
        }
        else
        {
            if (hooks.HasEntry(Hook)) throw new ProviderRefusedException(RecoverOriginal);
            publish?.Invoke();
        }

        Removal PlanRemoval()
        {
            Binding binding = current?.Binding ?? throw new ProviderRefusedException(
                "guard.unavailable: the pre-push hook belongs to another program or an older guard contract.");
            RequireBinding(binding, location, estate, repository);
            HookFile? previous = PreviousHook(hooks, binding);
            string? digest = null;
            if (previous is not null)
            {
                using var file = new FileStream(hooks.OpenPinnedRead(Previous), FileAccess.Read);
                if (Identity(file.SafeFileHandle) != previous.Identity) throw new ProviderRefusedException(RecoverOriginal);
                digest = Convert.ToHexStringLower(SHA256.HashData(file));
                RequireEntry(hooks, Previous, previous.Identity);
            }
            var planned = new Removal(location.Identity, Path.GetFullPath(estate), repository, current!.Identity,
                Digest(current.Bytes), previous?.Identity, digest);
            begin?.Invoke(JsonSerializer.Serialize(planned));
            return planned;
        }
    });

    private static FileStream VerifiedRestored(OpenedDirectory hooks, string leaf, string identity, string? digest)
    {
        var file = new FileStream(hooks.OpenPinnedRead(leaf), FileAccess.Read);
        try
        {
            if (Identity(file.SafeFileHandle) != identity || !hooks.CanExecute(leaf)
                || Convert.ToHexStringLower(SHA256.HashData(file)) != digest)
                throw new ProviderRefusedException(RecoverOriginal);
            RequireEntry(hooks, leaf, identity);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static Removal ReadRemoval(string evidence, Location location, string estate, string repository)
    {
        Removal? removal;
        try { removal = JsonSerializer.Deserialize<Removal>(evidence); }
        catch (JsonException exception) { throw new ProviderRefusedException(RecoverOriginal, exception); }
        if (removal is null || removal.Checkout != location.Identity || removal.Repository != repository
            || string.IsNullOrEmpty(removal.Estate) || !SamePath(removal.Estate, estate)
            || string.IsNullOrEmpty(removal.Shim) || string.IsNullOrEmpty(removal.ShimDigest)
            || (removal.Restored is null) != (removal.RestoredDigest is null))
            throw new ProviderRefusedException(RecoverOriginal);
        return removal;
    }
}
