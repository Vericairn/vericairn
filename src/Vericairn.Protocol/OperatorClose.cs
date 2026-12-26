// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Protocol;

/// <summary>An exact record revision displayed before closing work.</summary>
public sealed record OperatorClosePin(string Id, string Hash);

/// <summary>A current passing review of the displayed result.</summary>
public sealed record OperatorCloseReview(string Id, string Hash, string Independence, string Summary);

/// <summary>A finished, reviewed step whose exact result has not been accepted.</summary>
public sealed record OperatorCloseItem(string Key, OperatorClosePin WorkOrder, string ExitQuestion,
    OperatorClosePin Result, string Outcome, string Summary, IReadOnlyList<OperatorCloseReview> Reviews)
{
    /// <summary>Copies the exact displayed subjects and complete passing-review basis for submission.</summary>
    public OperatorCloseSelection ToSelection() => new(Key, WorkOrder, Result, [.. Reviews.Select(r => new OperatorClosePin(r.Id, r.Hash))]);
}

/// <summary>The read-only close candidates, or the findings that prevent their use.</summary>
public sealed record OperatorCloseCandidatesResponse(IReadOnlyList<OperatorCloseItem> Items, Problem? Problem = null)
{
    /// <summary>Whether the candidate snapshot is valid.</summary>
    public bool Ok => Problem is null;

    /// <summary>
    /// From 0.9.7 (FIX-202): every step whose latest result is not accepted and not offered, apart from the candidates, each with the
    /// review or state that holds it and what clears it. A held step is never selected.
    /// </summary>
    public IReadOnlyList<OperatorHeldItem> Held { get; init; } = [];
}

/// <summary>
/// From 0.9.7 (FIX-202): an item that is not offered for signing, with what holds it. <see cref="Id"/> is the id the act would list it
/// under, such as <c>close:FIX-12</c>; <see cref="Key"/> is the work-order key of a step, a milestone or a milestone result, and null for
/// a release candidate. <see cref="Hold"/> is <c>outcome</c> (the result
/// is not completed), <c>unreviewed</c> (no current review of the exact subject) or <c>review</c> (a current review of it does not
/// pass). A stopped effect reports whether its exact review is available, approved for checked resume, unavailable, or awaiting reconciliation.
/// <see cref="Reviews"/> are the current reviews that hold it, <see cref="Reason"/> says why in words and <see cref="Clears"/>
/// what clears it, one way to a line, a line that gives the exact command ending with it.
/// </summary>
public sealed record OperatorHeldItem(string Id, string Kind, string? Key, string Title, string SubjectType, OperatorClosePin Subject,
    string Hold, string Reason, string Clears, IReadOnlyList<OperatorActReview> Reviews)
{
    /// <summary>For an available effect review, whether the local desktop can display the entire rendering.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? LocalPreviewAvailable { get; init; }

    /// <summary>Read the verified complete rendering through the signed local daemon connection.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CompleteReviewCommand { get; init; }

    /// <summary>Complete interrupted preparation for this exact held effect.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RecoveryCommand { get; init; }

    /// <summary>Identifies the next step as a command or guidance when one is available.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NextStepKind { get; init; }

    /// <summary>The bounded result of verifying the exact effect material.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Availability { get; init; }

    /// <summary>The item is a stopped effect.</summary>
    public const string EffectStop = "effect-stop";

    /// <summary>A repository publication closed separately through operator done.</summary>
    public const string RepositoryPublication = "repository-publication";

    /// <summary>The held item is completed through a separate command named by the listing.</summary>
    public const string SeparateCommand = "separate-command";

    /// <summary>Guidance for surfaces that display a held effect without commands.</summary>
    public const string CommandLineGuidance = "Use the command line on the runtime's desktop for held-change commands.";

    /// <summary>Guidance when the effect requires a Domain Pack the runtime does not host.</summary>
    public const string CommandLineWithPackGuidance = "Use the command line on a host with the Domain Pack for this effect.";

    /// <summary>Keep applicable explanatory guidance and direct the operator to the command line.</summary>
    public static string DisplayGuidance(string? next, string? kind)
    {
        if (kind != "guidance" || string.IsNullOrEmpty(next)) return CommandLineGuidance;
        if ((next is CommandLineGuidance or CommandLineWithPackGuidance)
            || next.EndsWith("\n" + CommandLineGuidance, StringComparison.Ordinal)) return next;
        return next + "\n" + CommandLineGuidance;
    }

    /// <summary>The runtime verified the exact material for review.</summary>
    public const string EffectReview = "effect-review";

    /// <summary>The runtime verified the recorded approval. A checked resume is still required.</summary>
    public const string EffectResume = "effect-resume";

    /// <summary>The exact review or its approval is unavailable. The item gives the reason and any settlement route.</summary>
    public const string EffectUnavailable = "effect-unavailable";

    /// <summary>The outcome of the original effect requires reconciliation by observation.</summary>
    public const string EffectReconcile = "effect-reconcile";
}

/// <summary>One selected step, pinned to its displayed work order, result and complete passing-review basis.</summary>
public sealed record OperatorCloseSelection(string Key, OperatorClosePin WorkOrder, OperatorClosePin Result, IReadOnlyList<OperatorClosePin> Reviews);

/// <summary>Close the displayed selections as the operator. All also requires the complete eligible membership to remain unchanged.</summary>
public sealed record OperatorCloseRequest(string By, IReadOnlyList<OperatorCloseSelection> Selection, bool All = false);

/// <summary>Signed acceptance receipts, or a refusal. A storage interruption can return receipts with a reconciliation problem.</summary>
public sealed record OperatorCloseResponse(IReadOnlyList<RecordWritten> Written, Problem? Problem = null)
{
    /// <summary>Whether every selected acceptance was stored.</summary>
    public bool Ok => Problem is null;
}
