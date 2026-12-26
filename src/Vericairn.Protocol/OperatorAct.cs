// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;

namespace Vericairn.Protocol;

/// <summary>
/// From 0.9.4 (OPS-24): an operator item whose command is ready, as one reviewed act lists it: its kind, who signs it, what its signature
/// records, the record type and exact subject revision it is about, the exact basis it rests on, whether the operator authored the subject,
/// and whether it may be dismissed with a reason. An answer also carries the ask's question, recommendation and that recommendation's hash.
/// </summary>
public sealed record OperatorActItem(string Id, string Kind, string By, string Title, string Records, string RecordType, string SubjectType,
    OperatorClosePin Subject, IReadOnlyList<OperatorClosePin> Basis, bool Self, bool Dismissable,
    string? Question = null, string? Recommendation = null, string? RecommendationHash = null, IReadOnlyList<OperatorActReview>? Reviews = null)
{
    /// <summary>Whether the item's signature records an acceptance: a judgment the operator selects, never one chosen for them by default.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAcceptance => RecordType == "acceptance";

    /// <summary>The operator's choice for this item, pinned to the exact subject, basis and recommendation shown: sign, wait or dismiss.</summary>
    public OperatorActChoice Choose(string choice = "sign", string? reason = null) => new(Id, choice, Subject, Basis, RecommendationHash, reason);

    /// <summary>
    /// From 0.9.7 (FIX-202): the work-order key the item is about, for a step's close, a milestone's acceptance or a milestone result's
    /// acceptance; null for any other item. A key names an item only when it names exactly one, ready or held.
    /// </summary>
    public string? Key { get; init; }

    /// <summary>For an answer, evidence shown from the ask's exact pinned subject.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? SubjectEvidence { get; init; }

    /// <summary>The intended destination of a publication request. Its done close requires a separately supplied observed link.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PublicationDestination { get; init; }
}

/// <summary>A current review an acceptance rests on: who reviewed, its outcome and independence, and the exact subject hash it reviewed.</summary>
public sealed record OperatorActReview(string Id, string Hash, string By, string Outcome, string Independence, string SubjectHash);

/// <summary>Every ready operator item of one operator, or the findings that prevent their use. Reading signs nothing.</summary>
public sealed record OperatorActListResponse(string? By, IReadOnlyList<OperatorActItem> Items, Problem? Problem = null)
{
    /// <summary>Whether the listing is valid.</summary>
    public bool Ok => Problem is null;

    /// <summary>
    /// From 0.9.7 (FIX-202): the operator's items that are not offered, apart from the ready ones: each step operator close holds, and
    /// each release candidate, milestone or milestone result whose reviews or outcome hold it, with what holds it and what clears it.
    /// A repository publication appears here with its separate close command.
    /// An estate problem can prevent ready items while independently verified effects remain held. A held item is never chosen.
    /// </summary>
    public IReadOnlyList<OperatorHeldItem> Held { get; init; } = [];

    /// <summary>The canonical effect rendering, returned only for a supported request on a signed local desktop connection.</summary>
    public OperatorHeldReview? ExactReview { get; init; }

    /// <summary>Shows the same held effects and reasons without offering held-change commands or previews.</summary>
    public OperatorActListResponse WithoutHeldCommands() => this with
    {
        Held = [.. Held.Select(item => item.Kind == OperatorHeldItem.EffectStop
            ? item with
            {
                Clears = OperatorHeldItem.DisplayGuidance(item.Clears, item.NextStepKind),
                NextStepKind = "guidance",
                LocalPreviewAvailable = null,
                CompleteReviewCommand = null,
                RecoveryCommand = null,
            }
            : item)],
        ExactReview = null,
    };
}

/// <summary>The exact effect and request rendered for the addressed operator.</summary>
public sealed record OperatorHeldReview(OperatorClosePin Request, OperatorClosePin Effect, string Hash, JsonElement Rendering);

/// <summary>One listed item's choice: sign its record, wait (sign nothing) or dismiss it with a reason, pinned to what was shown.</summary>
public sealed record OperatorActChoice(string Item, string Choice, OperatorClosePin Subject, IReadOnlyList<OperatorClosePin> Basis, string? RecommendationHash = null, string? Reason = null)
{
    /// <summary>The operator's observed link, required only when signing a publication request as done.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Link { get; init; }
}

/// <summary>
/// Sign the chosen items as the operator in one act. With all, the choices cover every ready item exactly, each signed, waiting or
/// dismissed, and the act refuses when an item arrived. Stake is the stake of each answer's decision: low, medium, high or critical.
/// </summary>
public sealed record OperatorActRequest(string By, IReadOnlyList<OperatorActChoice> Choices, bool All = false, string Stake = "low");

/// <summary>What one record of the act is: the item it is for, the choice it carries out and its receipt.</summary>
public sealed record OperatorActReceipt(string Item, string Choice, RecordWritten Record);

/// <summary>The act's identity and each record it stored, or a refusal. A storage interruption can return receipts with a reconciliation problem.</summary>
public sealed record OperatorActResponse(string? Act, IReadOnlyList<OperatorActReceipt> Written, Problem? Problem = null)
{
    /// <summary>Whether every chosen record was stored.</summary>
    public bool Ok => Problem is null;
}

public partial interface IEstateApi
{
    /// <summary>From 0.9.4 (OPS-24): every operator item whose command is ready for the operator named, or the root operator, with what each signature records. Reading signs nothing.</summary>
    OperatorActListResponse OperatorActItems(string? principal = null) => new(principal, [], new("unsupported", "This API implementation does not list ready operator items.", []));

    /// <summary>Read the ready items, with an explicit option to include available held-change commands.</summary>
    OperatorActListResponse OperatorActItems(string? principal, bool heldCommands)
    {
        OperatorActListResponse listed = OperatorActItems(principal);
        return heldCommands ? listed : listed.WithoutHeldCommands();
    }

    /// <summary>From 0.9.4 (OPS-24): signs the chosen items as the operator in one reviewed act; nothing outside the choices is signed.</summary>
    OperatorActResponse OperatorAct(OperatorActRequest request) => new(null, [], new("unsupported", "This API implementation does not sign operator acts.", []));

    /// <summary>Cancellable read of the ready operator items.</summary>
    Task<OperatorActListResponse> OperatorActItemsAsync(string? principal = null, CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync(nameof(OperatorActItems), () => OperatorActItems(principal), false, this as IClientOperationLifetime, cancellationToken);

    /// <summary>Cancellable read with an explicit option to include available held-change commands.</summary>
    async Task<OperatorActListResponse> OperatorActItemsAsync(string? principal, bool heldCommands, CancellationToken cancellationToken = default)
    {
        OperatorActListResponse listed = await OperatorActItemsAsync(principal, cancellationToken).ConfigureAwait(false);
        return heldCommands ? listed : listed.WithoutHeldCommands();
    }

    /// <summary>Read the exact rendering for one held request on the runtime's desktop.</summary>
    Task<OperatorActListResponse> OperatorHeldReviewAsync(string? principal, string reviewRequest, CancellationToken cancellationToken) =>
        Task.FromResult(new OperatorActListResponse(principal, [], new("unsupported", "This runtime does not open exact held reviews in Workbench.", [])));

    /// <summary>Read the exact held rendering. A complete read requires a signed local connection and bypasses the Workbench display limit.</summary>
    Task<OperatorActListResponse> OperatorHeldReviewAsync(string? principal, string reviewRequest, bool complete, CancellationToken cancellationToken) =>
        complete ? Task.FromResult(new OperatorActListResponse(principal, [], new("unsupported", "This runtime does not serve complete held reviews.", [])))
            : OperatorHeldReviewAsync(principal, reviewRequest, cancellationToken);

    /// <summary>Cancellable act; cancellation after submission does not undo the records.</summary>
    Task<OperatorActResponse> OperatorActAsync(OperatorActRequest request, CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync(nameof(OperatorAct), () => OperatorAct(request), true, this as IClientOperationLifetime, cancellationToken);
}
