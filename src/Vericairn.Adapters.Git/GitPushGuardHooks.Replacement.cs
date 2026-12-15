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
    private const string IntentName = "pre-push.vericairn-intent";
    private const string ParkedName = "pre-push.vericairn-parked";

    private sealed record Replacement(string Checkout, string Stage, string Next, string Digest, string? Prior, string? Parked);

    private static void Replace(OpenedDirectory hooks, Location location, HookFile? current, byte[] shim,
        Action? publish, Action<string>? checkpoint)
    {
        string stage = TemporaryName();
        string next = Publish(hooks, stage, shim, overwrite: false);
        string? parked = current is null ? null : current.Binding is null ? Previous : ParkedName;
        var intent = new Replacement(location.Identity, stage, next, Digest(shim), current?.Identity, parked);
        string journal;
        try { journal = Publish(hooks, IntentName, JsonSerializer.SerializeToUtf8Bytes(intent), overwrite: false); }
        catch
        {
            hooks.Remove(stage, next);
            throw;
        }
        checkpoint?.Invoke("intent");
        PublishReplacement(hooks, location, intent, shim, checkpoint);
        try { publish?.Invoke(); }
        catch
        {
            if (intent.Parked is { } backup)
                hooks.Move(backup, hooks, Hook, overwrite: true, sourceIdentity: intent.Prior, targetIdentity: intent.Next);
            else
                hooks.Remove(Hook, intent.Next);
            hooks.Remove(IntentName, journal);
            throw;
        }
        FinishReplacement(hooks, intent, journal, checkpoint);
    }

    private static void PublishReplacement(OpenedDirectory hooks, Location location, Replacement intent, byte[] bytes, Action<string>? checkpoint)
    {
        RequireUnshadowed(location);
        if (intent.Parked is { } parked)
        {
            if (!hooks.HasEntry(parked)) hooks.LinkForReplacement(Hook, parked, intent.Prior!);
            RequireEntry(hooks, parked, intent.Prior!, allowPair: true);
            checkpoint?.Invoke("preserved");
            RequireEntry(hooks, parked, intent.Prior!, allowPair: true);
        }

        // Both names refer to the original until the staged shim is renamed over pre-push.
        hooks.Move(intent.Stage, hooks, Hook, overwrite: intent.Prior is not null, sourceIdentity: intent.Next,
            targetIdentity: intent.Prior, linkedTarget: intent.Prior is not null);
        checkpoint?.Invoke("published");
        RequirePublished(location, intent.Next, bytes);
        _ = PreviousHook(hooks, ReadBinding(bytes) ?? throw new ProviderRefusedException(RecoverOriginal));
    }

    private static void FinishReplacement(OpenedDirectory hooks, Replacement intent, string journal, Action<string>? checkpoint)
    {
        if (intent.Parked == ParkedName)
        {
            if (OperatingSystem.IsWindows())
            {
                if (hooks.HasEntry(ParkedName)) hooks.Remove(ParkedName, intent.Prior);
            }
            else
            {
                // Recheck the inode after taking the file out of the fixed parked name. A collision
                // leaves the names and the intent available for recovery.
                string discarded = intent.Stage + ".discard";
                if (hooks.HasEntry(ParkedName))
                    hooks.Move(ParkedName, hooks, discarded, overwrite: false, sourceIdentity: intent.Prior);
                if (hooks.HasEntry(discarded)) hooks.Remove(discarded, intent.Prior);
            }
        }
        checkpoint?.Invoke("cleaned");
        hooks.Remove(IntentName, journal);
    }

    private static void RecoverReplacement(OpenedDirectory hooks, Location location, string estate, string repository, bool installing)
    {
        HookFile? journal = ReadHook(hooks, IntentName);
        if (journal is null)
        {
            if (hooks.HasEntry(ParkedName)) throw new ProviderRefusedException(RecoverOriginal);
            return;
        }

        Replacement intent;
        try { intent = JsonSerializer.Deserialize<Replacement>(journal.Bytes) ?? throw new JsonException(); }
        catch (JsonException exception) { throw new ProviderRefusedException(RecoverOriginal, exception); }
        if (intent.Checkout != location.Identity || !IsStageName(intent.Stage) || string.IsNullOrEmpty(intent.Next)
            || (intent.Prior is null) != (intent.Parked is null) || intent.Parked is not (null or Previous or ParkedName))
            throw new ProviderRefusedException(RecoverOriginal);

        HookFile? active = ReadHook(hooks, Hook, allowPair: true);
        if (active?.Identity == intent.Next)
        {
            VerifyReplacement(active, intent, location, estate, repository);
            RequirePublished(location, intent.Next, active.Bytes);
            _ = PreviousHook(hooks, active.Binding!);
            FinishReplacement(hooks, intent, journal.Identity, checkpoint: null);
            return;
        }

        HookFile? stage = ReadHook(hooks, intent.Stage);
        if (stage is not null) VerifyReplacement(stage, intent, location, estate, repository);
        if (active is null && intent.Parked is { } parked)
        {
            HookFile backup = ReadHook(hooks, parked) ?? throw new ProviderRefusedException(RecoverOriginal);
            if (backup.Identity != intent.Prior) throw new ProviderRefusedException(RecoverOriginal);
            if (parked == ParkedName) RequireBinding(backup.Binding ?? throw new ProviderRefusedException(RecoverOriginal), location, estate, repository);
            hooks.Move(parked, hooks, Hook, overwrite: false, sourceIdentity: intent.Prior);
            active = ReadHook(hooks, Hook);
        }

        if (active?.Identity != intent.Prior) throw new ProviderRefusedException(RecoverOriginal);
        if (intent.Parked == ParkedName)
            RequireBinding(active?.Binding ?? throw new ProviderRefusedException(RecoverOriginal), location, estate, repository);

        // Doctor can settle a managed replacement. It leaves a foreign hook active unless the caller requested installation.
        if (stage is null || !installing && intent.Parked == Previous)
        {
            if (intent.Parked is { } backup && hooks.HasEntry(backup)) hooks.Remove(backup, intent.Prior, allowPair: true);
            if (stage is not null) hooks.Remove(intent.Stage, intent.Next);
            hooks.Remove(IntentName, journal.Identity);
            return;
        }

        PublishReplacement(hooks, location, intent, stage.Bytes, checkpoint: null);
        FinishReplacement(hooks, intent, journal.Identity, checkpoint: null);
    }

    private static void VerifyReplacement(HookFile hook, Replacement intent, Location location, string estate, string repository)
    {
        if (!hook.Executable || hook.Identity != intent.Next || Digest(hook.Bytes) != intent.Digest || hook.Binding is not { } binding
            || intent.Parked == Previous && binding.SavedHookIdentity != intent.Prior)
            throw new ProviderRefusedException(RecoverOriginal);
        RequireBinding(binding, location, estate, repository);
    }

    private static bool IsStageName(string? name) => name is { Length: 49 } && name.StartsWith(".vericairn-guard-", StringComparison.Ordinal)
        && Guid.TryParseExact(name.AsSpan(17), "N", out _);

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
