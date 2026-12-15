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
    private const string StagingName = "pre-push.vericairn-staging";
    private const string IntentName = "pre-push.vericairn-intent";
    private const string ParkedName = "pre-push.vericairn-parked";
    private const string EnrollmentPending = "guard.unavailable: source enrollment was interrupted. Rerun the same verified enrollment command at the recorded checkout.";

    private sealed record Replacement(string Checkout, string Stage, string? Next, string Digest, string? Prior,
        string? Parked, string? Estate = null, string? Repository = null, string? Registration = null);

    private static void Replace(OpenedDirectory hooks, Location location, HookFile? current, byte[] shim,
        Action? publish, Action<string>? checkpoint, string? registration = null)
    {
        Binding binding = ReadBinding(shim) ?? throw new ProviderRefusedException(RecoverOriginal);
        string? parked = current is null ? null : current.Binding is null ? Previous : ParkedName;
        var plan = new Replacement(location.Identity, TemporaryName(), null, Digest(shim), current?.Identity,
            parked, binding.Estate, binding.Repository, registration);
        string staging = Publish(hooks, StagingName, JsonSerializer.SerializeToUtf8Bytes(plan), overwrite: false);
        checkpoint?.Invoke("staging");

        (Replacement intent, string journal) = StageReplacement(hooks, plan, shim, checkpoint);
        PublishReplacement(hooks, location, intent, shim, checkpoint);
        // A registration failure leaves the verified shim and journals available to the same enrollment.
        PublishRegistration(publish, checkpoint);
        FinishReplacement(hooks, intent, journal, staging, checkpoint);
    }

    private static void RegisterExisting(OpenedDirectory hooks, Location location, HookFile current, string registration,
        Action publish, Action<string>? checkpoint)
    {
        // The active shim was verified and needs no replacement. Keep its exact identity through the inventory write.
        Binding binding = current.Binding ?? throw new ProviderRefusedException(RecoverOriginal);
        var intent = new Replacement(location.Identity, TemporaryName(), current.Identity, Digest(current.Bytes), null, null,
            binding.Estate, binding.Repository, registration);
        string journal = Publish(hooks, IntentName, JsonSerializer.SerializeToUtf8Bytes(intent), overwrite: false);
        PublishRegistration(publish, checkpoint);
        FinishReplacement(hooks, intent, journal, staging: null, checkpoint);
    }

    private static (Replacement Intent, string Journal) StageReplacement(OpenedDirectory hooks, Replacement plan,
        byte[] bytes, Action<string>? checkpoint)
    {
        if (Digest(bytes) != plan.Digest || hooks.HasEntry(plan.Stage))
            throw new ProviderRefusedException(RecoverOriginal);
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Replacement intent;
        string journal;
        using (var output = new FileStream(hooks.CreateFile(plan.Stage, mode, exactMode: true), FileAccess.Write))
        {
            checkpoint?.Invoke("stage-created");
            intent = plan with { Next = Identity(output.SafeFileHandle) };
            journal = Publish(hooks, IntentName, JsonSerializer.SerializeToUtf8Bytes(intent), overwrite: false);
            checkpoint?.Invoke("stage-opened");
            output.Write(bytes);
            output.Flush(flushToDisk: true);
        }
        checkpoint?.Invoke("staged");
        checkpoint?.Invoke("intent");
        return (intent, journal);
    }

    private static void PublishRegistration(Action? publish, Action<string>? checkpoint)
    {
        if (publish is null) return;
        checkpoint?.Invoke("registering");
        publish();
        checkpoint?.Invoke("registered");
    }

    private static void PublishReplacement(OpenedDirectory hooks, Location location, Replacement intent, byte[] bytes, Action<string>? checkpoint)
    {
        RequireUnshadowed(location, hooks);
        if (ReadHook(hooks, intent.Stage) is not { Executable: true } stage || stage.Identity != intent.Next
            || !stage.Bytes.AsSpan().SequenceEqual(bytes))
            throw new ProviderRefusedException(RecoverOriginal);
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
        RequirePublished(location, intent.Next!, bytes);
        _ = PreviousHook(hooks, ReadBinding(bytes) ?? throw new ProviderRefusedException(RecoverOriginal));
    }

    private static void FinishReplacement(OpenedDirectory hooks, Replacement intent, string journal, string? staging, Action<string>? checkpoint)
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
        if (staging is not null) hooks.Remove(StagingName, staging);
        hooks.Remove(IntentName, journal);
    }

    // Returns true when this transaction already published the requested registration.
    private static bool RecoverReplacement(OpenedDirectory hooks, Location location, string estate, string repository,
        bool installing, string? registration = null, IReadOnlyList<string>? commandLine = null, bool keepExisting = false,
        Action? publish = null, Action<string>? checkpoint = null, bool verifyOnly = false)
    {
        HookFile? stagedJournal = ReadHook(hooks, StagingName);
        HookFile? readyJournal = ReadHook(hooks, IntentName);
        if (stagedJournal is null && readyJournal is null)
        {
            if (hooks.HasEntry(ParkedName)) throw new ProviderRefusedException(RecoverOriginal);
            return false;
        }

        Replacement? plan = stagedJournal is null ? null : ReadReplacement(stagedJournal, location, estate, repository, ready: false);
        Replacement intent = readyJournal is null ? plan! : ReadReplacement(readyJournal, location, estate, repository, ready: true);
        if (plan is not null && (intent with { Next = null }) != plan) throw new ProviderRefusedException(RecoverOriginal);
        if (intent.Registration is not null && (!installing || intent.Registration != registration || !verifyOnly && publish is null))
            throw new ProviderRefusedException(EnrollmentPending);
        if (installing && intent.Parked == Previous && !keepExisting)
            throw new ProviderRefusedException(EnrollmentPending);

        HookFile? active = ReadHook(hooks, Hook, allowPair: true);
        if (readyJournal is not null && active?.Identity == intent.Next)
        {
            VerifyReplacement(active!, intent, location, estate, repository);
            RequirePublished(location, intent.Next!, active!.Bytes);
            _ = PreviousHook(hooks, active.Binding!);
            if (verifyOnly) return true;
            bool registering = intent.Registration is not null;
            if (registering) PublishRegistration(publish, checkpoint);
            FinishReplacement(hooks, intent, readyJournal.Identity, stagedJournal?.Identity, checkpoint);
            return registering;
        }

        HookFile? stage = readyJournal is null ? null : ReadHook(hooks, intent.Stage);
        bool incomplete = false;
        if (stage is not null)
        {
            // Only the stage identity recorded before writing the payload can be recovered or discarded.
            if (stage.Identity != intent.Next || !stage.Executable || stage.Truncated)
                throw new ProviderRefusedException(RecoverOriginal);
            incomplete = Digest(stage.Bytes) != intent.Digest;
            if (!incomplete || plan is null) VerifyReplacement(stage, intent, location, estate, repository);
        }
        if (active is null && readyJournal is not null && intent.Parked is { } parked)
        {
            HookFile backup = ReadHook(hooks, parked) ?? throw new ProviderRefusedException(RecoverOriginal);
            if (backup.Identity != intent.Prior) throw new ProviderRefusedException(RecoverOriginal);
            if (parked == ParkedName) RequireBinding(backup.Binding ?? throw new ProviderRefusedException(RecoverOriginal), location, estate, repository);
            if (verifyOnly) return true;
            hooks.Move(parked, hooks, Hook, overwrite: false, sourceIdentity: intent.Prior);
            active = ReadHook(hooks, Hook);
        }

        if (active?.Identity != intent.Prior) throw new ProviderRefusedException(RecoverOriginal);
        if (intent.Parked == ParkedName)
            RequireBinding(active?.Binding ?? throw new ProviderRefusedException(RecoverOriginal), location, estate, repository);
        if (verifyOnly) return true;

        // Doctor can settle a managed replacement. An explicit install is required to replace a foreign hook.
        if (readyJournal is not null && (plan is null && stage is null || !incomplete && !installing && intent.Parked == Previous))
        {
            if (intent.Parked is { } backup && hooks.HasEntry(backup)) hooks.Remove(backup, intent.Prior, allowPair: true);
            if (stage is not null) hooks.Remove(intent.Stage, intent.Next);
            if (stagedJournal is not null) hooks.Remove(StagingName, stagedJournal.Identity);
            hooks.Remove(IntentName, readyJournal.Identity);
            return false;
        }

        byte[] bytes;
        string journal;
        string? staging = stagedJournal?.Identity;
        if (readyJournal is null || stage is null || incomplete)
        {
            if (commandLine is null || !installing && intent.Parked == Previous)
                throw new ProviderRefusedException(EnrollmentPending);
            string? previous = intent.Parked == Previous ? intent.Prior : active?.Binding?.SavedHookIdentity;
            bytes = CreateClone(commandLine, estate, repository, location.Identity, previous);
            if (Digest(bytes) != intent.Digest || stage is not null && !bytes.AsSpan().StartsWith(stage.Bytes))
                throw new ProviderRefusedException(RecoverOriginal);
            if (stage is not null) hooks.Remove(intent.Stage, intent.Next);
            if (readyJournal is not null) hooks.Remove(IntentName, readyJournal.Identity);
            else
            {
                // A stop before identity publication may have left an entry at the old name.
                // Leave that name alone and bind the same plan to a fresh stage.
                plan = intent with { Stage = TemporaryName() };
                staging = Publish(hooks, StagingName, JsonSerializer.SerializeToUtf8Bytes(plan),
                    overwrite: true, targetIdentity: stagedJournal!.Identity);
            }
            (intent, journal) = StageReplacement(hooks, plan!, bytes, checkpoint);
        }
        else
        {
            bytes = stage!.Bytes;
            journal = readyJournal.Identity;
        }
        PublishReplacement(hooks, location, intent, bytes, checkpoint);
        bool registered = intent.Registration is not null;
        if (registered) PublishRegistration(publish, checkpoint);
        FinishReplacement(hooks, intent, journal, staging, checkpoint);
        return registered;
    }

    private static Replacement ReadReplacement(HookFile journal, Location location, string estate, string repository, bool ready)
    {
        Replacement intent;
        try { intent = JsonSerializer.Deserialize<Replacement>(journal.Bytes) ?? throw new JsonException(); }
        catch (JsonException exception) { throw new ProviderRefusedException(RecoverOriginal, exception); }
        if (intent.Checkout != location.Identity || !IsStageName(intent.Stage) || ready != !string.IsNullOrEmpty(intent.Next)
            || (intent.Prior is null) != (intent.Parked is null) || intent.Parked is not (null or Previous or ParkedName)
            || (intent.Estate is null) != (intent.Repository is null)
            || (intent.Estate is null ? !ready || intent.Registration is not null : !SamePath(intent.Estate, estate) || intent.Repository != repository))
            throw new ProviderRefusedException(RecoverOriginal);
        return intent;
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
