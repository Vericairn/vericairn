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
    /// <summary>Judges the declaration; <paramref name="queueSeen"/> says that an earlier recorded change met a merge queue on this target.</summary>
    CheckedChangeAdvice Advise(ProductChangeDeclaration declaration, bool queueSeen);
}

/// <summary>Whether a merge can pass, what the declaration needs as a whole, and what the host has to require once it has landed.</summary>
internal sealed record CheckedChangeAdvice(bool Passes, string? Declaration = null, string? HostRule = null);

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
        string by = request.By, reason, body;
        if (replaces)
        {
            // A revision that no command would write yet, such as one before the upgrade's conversion, is told that rule too.
            Problem? unwritable = waiting.Length > 0 && !CheckedChangeUpgrade.IsLegacy(request.Body) ? null
                : RefuseCheckedChangeRevision(model, new RecordDraft(request.Type, request.By, request.Body, null, request.Supersedes));
            if (unwritable is not null && held.IsLegacy) by = model.RootOperator ?? by;
            ProductChangeDeclaration? replacement = ProductChanges.Read(request.Body)?.SingleOrDefault(entry => entry.Repository == held.Repository);
            // A conversion changes nothing but key and role, and an entry that stays as it is and works needs no word.
            advice = held.IsLegacy || replacement is null ? null : Advice(replacement);
            if (advice is { Passes: true } && replacement!.Hash == held.Hash) advice = null;
            reason = (unwritable is null ? string.Empty : unwritable.Message + " ")
                + $"This record replaces product {product.Id}, and operator record works under the settings of that product, so it cannot carry the replacement."
                + (advice?.Declaration is null ? string.Empty : " " + advice.Declaration);
            body = unwritable is not null ? "a JSON body that this rule accepts" : "the same JSON body" + (advice?.Declaration is null ? string.Empty : ", completed as above");
        }
        else
        {
            reason = $"No merge can pass under entry {held.Key} of product {product.Id}. {advice!.Declaration}";
            body = $"the body of vericairn records show {product.Id}, changed as above";
        }

        var steps = new List<string>();
        foreach (RecordEnvelope conversion in waiting)
            steps.Add($"Sign the waiting conversion of product {conversion.Id} first"
                + (CheckedChangeUpgrade.RequestFor(model, conversion) is { } asked ? $", with the command in vericairn records show {asked.Id}." : "."));
        steps.Add($"Write the revision: vericairn records new product --supersedes {product.Id} --by {by} --body - with {body}.");
        steps.Add("Commit it with its generated files on a new branch, push the branch from this clone with git push, and merge its pull request on the host.");
        if (advice?.HostRule is { } rule)
            steps.Add((replaces ? "Make" : "Unless the revision relaxes the requirement, make") + $" the host's rules for {configuration.Target} require {rule}.");
        steps.Add($"Check out {configuration.Target} and update it before the next operator record.");
        string next = string.Join('\n', steps.Select((step, index) => $"{index + 1}. {step}"))
            + "\nIf the host blocks the merge, or for more on a step: docs/changes.md#revise-the-product-that-holds-the-settings-097";
        // A refused action finishes nothing, so an earlier one that only waits for that is named, whatever this record is.
        if (session.Live.Meta(OperatorActive) is { Length: > 0 } active && OperatorCheckpointLocked(active) is { } earlier
            && OperatorProgressLocked(active, earlier) is { Finishable: true } merged)
            next += $"\nAn earlier operator action is merged and not finished: run vericairn operator unfinished --finish --by {merged.By}.";
        return (reason + " Nothing was signed, committed or pushed.", next);

        CheckedChangeAdvice? Advice(ProductChangeDeclaration declaration)
        {
            ICheckedChangeCheckPolicy? policy = CheckedChangeFacade.ResolveCheckPolicy(Providers, declaration, configuration.Provider);
            if (policy is ICheckedChangeAdviser adviser) return adviser.Advise(declaration, QueueSeen(model, configuration));
            try
            {
                policy?.RequireDeclaration(declaration);
                return null;
            }
            catch (ProviderRefusedException unmet) { return new(false, unmet.Message); }
        }
    }

    // Whether the latest recorded look at this target's merge route found a merge queue. The host can have changed since, and no record says so.
    private static bool QueueSeen(EstateModel model, ChangeConfiguration configuration) => model.Current("operation")
        .Where(operation => EstateModel.BodyString(operation, "action") == "change-observe" && operation.Body.TryGetProperty("target", out JsonElement target)
            && ChangeText(target, "mergeQueue") is not null && ChangeText(target, "target") == configuration.Target
            && ChangeText(target, "repository") == configuration.Repository.Id)
        .OrderBy(operation => operation.At, StringComparer.Ordinal).ThenBy(operation => operation.Id, StringComparer.Ordinal).LastOrDefault() is { } latest && QueuedMerge(latest);

    // Whether another action of this clone is unfinished and its own records cannot finish it. Caller holds the gate.
    private bool EarlierActionStoppedLocked(string? active, string identity) => !string.IsNullOrEmpty(active) && active != identity
        && (OperatorCheckpointLocked(active) is not { } earlier || !OperatorProgressLocked(active, earlier).Finishable);

    // Whether a new operator action would start now, and so finish a merged one first. One that is refused for its settings finishes nothing.
    private bool NextOperatorActionStarts()
    {
        lock (gate)
        {
            try { return OperatorSettingsRefusal(session.Load(), new("decision", string.Empty, default), OperatorConfiguration(null)) is null; }
            catch (ProviderRefusedException) { return false; }
        }
    }
}
