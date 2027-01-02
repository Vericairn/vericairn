// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

/// <summary>
/// What a Domain Pack says of a declaration before an operator's record is signed, while nobody has read the host (FIX-273). A pack without it
/// is asked for its declaration rule alone.
/// </summary>
internal interface ICheckedChangeAdviser
{
    /// <summary>Judges the declaration alone.</summary>
    CheckedChangeAdvice Advise(ProductChangeDeclaration declaration);
}

/// <summary>
/// Whether a merge can pass, what the declaration <paramref name="Lacks"/> as a noun phrase, how its entry can <paramref name="Change"/> as one
/// row for each way, and the host's part once it has landed. A pack without <see cref="ICheckedChangeAdviser"/> has only its own <paramref name="Rule"/>.
/// </summary>
internal sealed record CheckedChangeAdvice(bool Passes, string? Lacks = null, string? Change = null, string? HostStep = null, string? Rule = null);

public sealed partial class EstateService
{
    // Why operator record cannot carry a new record through its merge, with the way that can, or null when nothing in the settings that it
    // works under stands against it (FIX-273). The record can replace the product that holds those settings, whose revision the action pins,
    // or the installed Domain Pack can find that no merge passes under them. A provider without such a policy is not judged here. Caller
    // holds the gate.
    private (string Message, string NextStep)? OperatorSettingsRefusal(EstateModel model, OperatorRecordRequest request, ChangeConfiguration configuration)
    {
        RecordEnvelope product = configuration.Product;
        ProductChangeDeclaration held = configuration.Declaration;
        bool replaces = request.Type == "product" && request.Supersedes == product.Id;
        CheckedChangeAdvice? advice = Advice(held);
        if (!replaces && advice is null or { Passes: true }) return null;

        // Other product revisions wait for every conversion of an upgrade, so those come first, whoever signs this one.
        RecordEnvelope[] waiting = held.IsLegacy ? [] : [.. CheckedChangeUpgrade.PendingConversions(model)];
        string by = request.By, key = held.Key, json = "that JSON", reason;
        Problem? unwritable = null;
        if (replaces)
        {
            // A revision that no command would write yet, such as one before the upgrade's conversion, is told that rule too.
            unwritable = waiting.Length > 0 && !CheckedChangeUpgrade.IsLegacy(request.Body) ? null
                : RefuseCheckedChangeRevision(model, new RecordDraft(request.Type, request.By, request.Body, null, request.Supersedes));
            if (unwritable is not null && held.IsLegacy) by = model.RootOperator ?? by;
            ProductChangeDeclaration? replacement = ProductChanges.Read(request.Body)?.SingleOrDefault(entry => entry.Repository == held.Repository);
            // A conversion changes nothing but key and role, and an entry that stays as it is and works needs no word.
            advice = held.IsLegacy || replacement is null ? null : Advice(replacement);
            if (advice is { Passes: true } && replacement!.Hash == held.Hash) advice = null;
            key = replacement?.Key ?? key;
            reason = $"A revision of product {product.Id} cannot go through operator record, which works under its settings.";
            json = unwritable is not null ? "a JSON body that this rule accepts" : advice?.Change is null && advice?.Rule is null ? "your JSON" : json;
        }
        else reason = "The settings of this repository allow no merge yet.";
        string?[] sentences = ["Nothing was signed.", reason, advice?.Lacks is { } lacks ? (replaces ? "The new ones" : "They") + $" lack {lacks}." : null, advice?.Rule, unwritable?.Message];

        var steps = new List<string>();
        foreach (RecordEnvelope conversion in waiting)
            steps.Add($"Sign the waiting conversion of product {conversion.Id} first"
                + (CheckedChangeUpgrade.RequestFor(model, conversion) is { } asked ? $", with the command in vericairn records show {asked.Id}." : "."));
        if (!replaces || advice?.Change is not null || advice?.Rule is not null)
            steps.Add((replaces ? "In your JSON change" : $"Run vericairn records show {product.Id} and keep only its body value. Change")
                + $" the changes.repositories entry with key {key}" + (advice?.Change is { } change ? ":\n" + change : " as said above."));
        steps.Add($"Pipe {json} into vericairn records new product --supersedes {product.Id} --by {by} --body -");
        steps.Add("Commit every new record and generated file on a new branch, push it with git push from this clone and merge its pull request on the host.");
        if (advice?.HostStep is { } host) steps.Add(host);
        steps.Add($"Check out {configuration.Target} and update it before the next operator record.");
        string next = string.Join('\n', steps.Select((step, index) => $"{index + 1}. {step}"))
            + "\nVericairn's guide, not the estate's, also for a merge the host blocks: docs/changes.md#revise-the-product-that-holds-the-settings-097";
        // A refused action finishes nothing, so an earlier one that only waits for that is named, whatever this record is.
        if (session.Live.Meta(OperatorActive) is { Length: > 0 } active && OperatorCheckpointLocked(active) is { } earlier
            && OperatorProgressLocked(active, earlier) is { Finishable: true } merged)
            next += $"\nAn earlier operator action is merged and not finished: run vericairn operator unfinished --finish --by {merged.By}.";
        return (string.Join(' ', sentences.Where(sentence => sentence is not null)), next);

        CheckedChangeAdvice? Advice(ProductChangeDeclaration declaration)
        {
            ICheckedChangeCheckPolicy? policy = CheckedChangeFacade.ResolveCheckPolicy(Providers, declaration, configuration.Provider);
            if (policy is ICheckedChangeAdviser adviser) return adviser.Advise(declaration);
            try
            {
                policy?.RequireDeclaration(declaration);
                return null;
            }
            catch (ProviderRefusedException unmet) { return new(false, Rule: unmet.Message); }
        }
    }

    // What the push of a new record would be refused for, as far as it is known before the signature: a workflow that the checked-out branch
    // would bring to the target, and a public repository without a completed scan of its history. The push judges both by the same code, at
    // its exact head, and asks everything again, so this is an early answer and no permission.
    private (string Message, string NextStep, Problem? Cause)? OperatorPushRefusal(ChangeConfiguration configuration, string resume)
    {
        if (Providers.PushAdapter is { } adapter and IPushPolicySource source and IPushPolicyBasis basis)
        {
            try
            {
                string directory = ChangeClone(configuration), remote = ResolveEffectEndpoint(adapter, configuration.Provider.PushRemote(configuration.Destination));
                if (source.PolicyForPush(remote, configuration.Declaration, out _) is { } policy
                    && basis.PlanFromHead(directory, remote, configuration.Target, configuration.Declaration) is { } plan
                    && PushPolicy.Check(policy, directory, plan) is string refusal)
                    return ($"Nothing was signed. {refusal} The checked-out branch would bring it to {configuration.Target}, which does not hold it.",
                        "Correct the workflow on this branch, or take its commit off the branch, then " + resume, new(policy.CheckedRefusalCode, refusal, []));
            }
            // What cannot be read now is the push's to say.
            catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException) { }
        }

        lock (gate)
        {
            return UnscannedPublicPush(session.Load(), configuration, operatorRecord: true) is not { } unscanned ? null
                : ("Nothing was signed. " + unscanned.Message, $"Run the scan that the message names, then {resume}. The scan leaves a signed record in this clone. "
                    + "It needs no commit of its own: this record's commit takes it along.", unscanned);
        }
    }

    // Whether another action of this clone is unfinished and its own records cannot finish it. Caller holds the gate.
    private bool EarlierActionStoppedLocked(string? active, string identity) => !string.IsNullOrEmpty(active) && active != identity
        && (OperatorCheckpointLocked(active) is not { } earlier || !OperatorProgressLocked(active, earlier).Finishable);

    // Whether a new operator action would start now, and so finish a merged one first. One that is refused for its settings finishes nothing.
    // Null when this cannot be told, as with a damaged list of this machine's clones, which would stop that action too.
    private bool? NextOperatorActionStarts()
    {
        lock (gate)
        {
            try
            {
                (EstateModel model, ChangeConfiguration configuration) = (session.Load(), OperatorConfiguration(null));
                return OperatorSettingsRefusal(model, new("decision", string.Empty, default), configuration) is null
                    && UnscannedPublicPush(model, configuration, operatorRecord: true) is null;
            }
            catch (ProviderRefusedException) { return false; }
            catch (Exception exception) when (exception is ProviderUncertainException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException
                or ArgumentException or KeyNotFoundException or System.Data.Common.DbException or System.Security.Cryptography.CryptographicException) { return null; }
        }
    }
}
