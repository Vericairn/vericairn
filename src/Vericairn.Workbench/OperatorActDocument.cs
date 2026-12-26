// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Sdk;

namespace Vericairn.Workbench;

/// <summary>A stopped effect and the next step the runtime allows.</summary>
public sealed class OperatorEffectStopRow(OperatorHeldItem item) : Observable
{
    private string? previewRestriction;
    private bool commandsCurrent = true;

    /// <summary>The runtime's disposition of the stopped effect.</summary>
    public OperatorHeldItem Item { get; } = item;

    /// <summary>Whether the exact review is available from this connection.</summary>
    public bool CanOpen => commandsCurrent && Item.LocalPreviewAvailable == true && previewRestriction is null;

    /// <summary>The exact subject and next step for the held effect.</summary>
    public string Label => CutRenderingJson.EscapeInvisibleCharacters(
        $"{Item.Title}\n{(Item.SubjectType == "operation" ? "Operation" : "Request")} {Item.Subject.Id} at {Item.Subject.Hash}\n{Item.Reason}\n{NextStep}"
        + (commandsCurrent && Item.RecoveryCommand is { } recover ? "\n" + recover : "")
        + (commandsCurrent && Item.CompleteReviewCommand is { } reviewCommand ? "\n" + reviewCommand : "")
        + (commandsCurrent && Item.LocalPreviewAvailable == true && previewRestriction is not null ? "\n" + previewRestriction : ""));

    private string NextStep => commandsCurrent || Item.NextStepKind == "guidance" ? Item.Clears
        : "Refresh Operator act for the current held-change commands.";

    internal void SetPreviewRestriction(string? restriction) => SetAccess(commandsCurrent, restriction);

    internal void SetAccess(bool fresh, string? restriction)
    {
        if (commandsCurrent == fresh && previewRestriction == restriction) return;
        commandsCurrent = fresh;
        previewRestriction = restriction;
        Raise(nameof(CanOpen));
        Raise(nameof(Label));
    }
}

/// <summary>One ready operator item and the operator's choice for it: sign it, leave it waiting, or, for a request, dismiss it with a reason.</summary>
public sealed class OperatorActRow : Observable
{
    private string choice;
    private string reason = string.Empty;

    /// <summary>
    /// Answers and action requests start chosen to sign. Acceptances and publication requests start waiting.
    /// </summary>
    public OperatorActRow(OperatorActItem item, Action changed)
    {
        Item = item;
        Changed = changed;
        bool publication = item.PublicationDestination is not null;
        Choices = (publication, item.Dismissable) switch
        {
            (true, true) => ["wait", "dismiss"],
            (true, false) => ["wait"],
            (false, true) => ["sign", "wait", "dismiss"],
            _ => ["sign", "wait"],
        };
        choice = item.IsAcceptance || publication ? "wait" : "sign";
    }

    /// <summary>The item as the runtime listed it, with its exact subject, basis and what its signature records.</summary>
    public OperatorActItem Item { get; }

    /// <summary>What may be chosen: only a request may be dismissed.</summary>
    public IReadOnlyList<string> Choices { get; }

    /// <summary>sign, wait or dismiss.</summary>
    public string Choice { get => choice; set { if (Choices.Contains(value) && Set(ref choice, value)) Changed(); } }

    /// <summary>The operator's reason for a dismissal.</summary>
    public string Reason { get => reason; set { if (Set(ref reason, value)) Changed(); } }

    /// <summary>The item with what its signature records, its exact subject and basis.</summary>
    public string Label => OperatorActDocument.Describe(Item);

    private Action Changed { get; }
}

/// <summary>
/// From 0.9.4 (OPS-24): the same reviewed list as vericairn operator act --ready. Every operator item whose command is ready for the acting
/// principal, each with what its signature records; the operator unselects any item to leave it waiting or dismisses a request with a
/// reason, reviews the act as it will be signed and confirms it. The runtime signs on the operator's own device, one check per
/// announced list of up to 16 exact records where presence sessions apply. A changed item refuses the whole act.
/// </summary>
public sealed class OperatorActDocument(Func<IEstateApi?> api, Func<string?> author, Func<string?, string?> previewRestriction,
    Func<string?>? signingDevice = null) : Document("Operator act", "operator-act")
{
    private string? by;
    private string stake = "low";
    private string repositoryPublicationGuidance = string.Empty;
    private bool reviewed;
    private bool current;
    private string note = "Refresh to read the ready items.";
    private string unfinishedActionStatus = string.Empty;

    /// <summary>The ready items and the choices made for them.</summary>
    public ObservableCollection<OperatorActRow> Rows { get; } = [];

    private (IEstateApi? Api, string? Author, string? Device) heldContext;
    private int heldAccessVersion;
    private bool heldCommandsCurrent;

    /// <summary>Stopped effects and the next steps their runtime supports.</summary>
    public ObservableCollection<OperatorEffectStopRow> EffectStops { get; } = [];

    /// <summary>The operator whose items these are.</summary>
    public string? By { get => by; private set => Set(ref by, value); }

    /// <summary>The record format's decision stakes, for each answer's decision.</summary>
    public IReadOnlyList<string> Stakes { get; } = ["low", "medium", "high", "critical"];

    /// <summary>Each answer's decision stake.</summary>
    public string Stake { get => stake; set { if (Set(ref stake, value)) Changed(); } }

    /// <summary>A fresh confirmation of the act as shown; any change clears it.</summary>
    public bool Reviewed { get => reviewed; set { if (Set(ref reviewed, value && current)) Raise(nameof(CanSign)); } }

    /// <summary>Whether the act can be signed now: read current, reviewed, every dismissal with a reason, and something to sign or dismiss.</summary>
    public bool CanSign => CanSubmit && current && Reviewed && Rows.Any(r => r.Choice != "wait") && Rows.All(r => r.Choice != "dismiss" || r.Reason.Trim().Length > 0);

    /// <summary>The complete outcome or refusal of the last action.</summary>
    public string Note { get => note; internal set => Set(ref note, value); }

    /// <summary>Separate close commands for repository publications in this listing.</summary>
    public string RepositoryPublicationGuidance { get => repositoryPublicationGuidance; private set => Set(ref repositoryPublicationGuidance, value); }

    /// <summary>The unfinished operator action as last reported by the runtime, when present.</summary>
    public string UnfinishedActionStatus { get => unfinishedActionStatus; private set => Set(ref unfinishedActionStatus, value); }

    /// <summary>The act as it will be signed: what is signed, dismissed and left waiting, each by its exact subject.</summary>
    public string Review
    {
        get
        {
            if (Rows.Count == 0) return "No operator item is ready.";
            var text = new StringBuilder($"One act as {By} signs {Rows.Count(r => r.Choice == "sign")} and dismisses {Rows.Count(r => r.Choice == "dismiss")} of {Rows.Count} ready items; the rest wait, and nothing else is signed. Each answer's decision is of stake {Stake}.");
            foreach (OperatorActRow row in Rows) text.Append('\n').Append(row.Choice).Append(": ").Append(row.Item.Id).Append(" signs ").Append(row.Item.Records);
            return text.ToString();
        }
    }

    /// <summary>One item's description, as the command line shows it.</summary>
    public static string Describe(OperatorActItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string? destination = item.PublicationDestination;
        string Show(string value) => destination is null ? value : PresenceNoticeReader.Sanitize(value);
        var text = new StringBuilder($"[{item.Kind}] {Show(item.Title)}\nSigns: {Show(item.Records)}\nSubject: {item.SubjectType} {item.Subject.Id} at {item.Subject.Hash}");
        if (destination is not null) text.Append("\nIntended destination: ").Append(Show(destination));
        foreach (OperatorClosePin basis in item.Basis) text.Append("\nBasis: ").Append(basis.Id).Append(" at ").Append(basis.Hash);
        foreach (OperatorActReview review in item.Reviews ?? [])
            text.Append("\nReview ").Append(review.Id).Append(" at ").Append(review.Hash).Append(" by ").Append(review.By).Append(": ").Append(review.Outcome).Append(", ").Append(review.Independence).Append(", of ").Append(review.SubjectHash);
        if (item.Recommendation is not null) text.Append("\nRecommendation ").Append(item.RecommendationHash).Append(": ").Append(item.Recommendation);
        foreach (string finding in item.SubjectEvidence ?? []) text.Append("\nPinned evidence: ").Append(finding);
        return text.ToString();
    }

    /// <summary>Reads the ready items for the acting principal. Reading signs nothing.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        UnfinishedActionStatus = string.Empty;
        RepositoryPublicationGuidance = string.Empty;
        InvalidateHeldCommands();
        await ReadAsync(async estate =>
        {
            var queried = (Api: estate, Author: author(), Device: signingDevice?.Invoke());
            int version = heldAccessVersion;
            OperatorActListResponse listing = await estate.OperatorActItemsAsync(queried.Author, heldCommands: true, cancellationToken).ConfigureAwait(true);
            Show(listing, queried, version);
            Note = !listing.Ok ? listing.Problem!.Code + ": " + listing.Problem.Message
                : Rows.Count == 0 ? "No operator item is ready." : "Unselect any item to leave it waiting, or dismiss a request with your reason; review the act, confirm it, then sign.";

            try
            {
                OperatorUnfinishedResponse unfinished = await estate.OperatorUnfinishedAsync(cancellationToken).ConfigureAwait(true);
                UnfinishedActionStatus = unfinished.Problem is { } problem ? "Unfinished operator action unavailable. " + problem.Message
                    : unfinished.Action is { } action ? $"Unfinished operator action. {action.Summary}.\n{action.NextStep}" : string.Empty;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                (ClientFailure.FromException(exception) is not null || exception is IOException or InvalidOperationException or HttpRequestException or JsonException or ArgumentException))
            {
                UnfinishedActionStatus = "The runtime's unfinished operator action could not be read.";
            }
        }).ConfigureAwait(true);
    }

    /// <summary>Signs the act as reviewed: every listed item chosen to sign, wait or dismiss, the whole list pinned.</summary>
    public async Task SignAsync(CancellationToken cancellationToken = default)
    {
        if (author() is not string actor || actor != By)
        {
            Note = "Select the operator whose items these are, and refresh, before signing.";
            return;
        }

        if (!CanSign)
        {
            Note = "Review the act and confirm it; give each dismissal your reason.";
            return;
        }

        InvalidateHeldCommands();
        OperatorActChoice[] choices = [.. Rows.Select(r => r.Item.Choose(r.Choice, r.Choice == "dismiss" ? r.Reason.Trim() : null))];
        await ReadAsync(async estate =>
        {
            OperatorActResponse response = await estate.OperatorActAsync(new(actor, choices, true, Stake), cancellationToken).ConfigureAwait(true);
            var outcome = new StringBuilder(response.Act is null ? string.Empty : $"Act {response.Act}: {response.Written.Count} records");
            foreach (OperatorActReceipt receipt in response.Written)
                outcome.Append(outcome.Length == 0 ? string.Empty : "\n").Append(receipt.Choice == "dismiss" ? "Dismissed " : "Signed ").Append(receipt.Item).Append(" as ").Append(receipt.Record.Id).Append(" at ").Append(receipt.Record.Hash);
            if (response.Problem is { } problem) outcome.Append(outcome.Length == 0 ? string.Empty : "\n").Append(problem.Code).Append(": ").Append(problem.Message);
            var queried = (Api: estate, Author: (string?)actor, Device: signingDevice?.Invoke());
            int version = heldAccessVersion;
            OperatorActListResponse after = await estate.OperatorActItemsAsync(actor, heldCommands: true, cancellationToken).ConfigureAwait(true);
            Show(after, queried, version);
            Note = outcome.ToString();
        }).ConfigureAwait(true);
    }

    private void Show(OperatorActListResponse listing, (IEstateApi? Api, string? Author, string? Device) queried, int version)
    {
        heldCommandsCurrent = listing.Ok && version == heldAccessVersion && queried == ViewContext();
        Rows.Clear();
        EffectStops.Clear();
        By = listing.By;
        current = listing.Ok;
        foreach (OperatorActItem item in listing.Ok ? listing.Items : []) Rows.Add(new OperatorActRow(item, Changed));
        RepositoryPublicationGuidance = string.Join("\n\n", listing.Held
            .Where(item => item.Kind == OperatorHeldItem.RepositoryPublication).Select(item => item.Clears));
        OperatorHeldItem[] stops = [.. listing.Held.Where(item => item.Kind == OperatorHeldItem.EffectStop)];
        string? restriction = stops.Any(item => item.LocalPreviewAvailable == true) ? previewRestriction(By) : null;
        foreach (OperatorHeldItem item in stops)
        {
            var row = new OperatorEffectStopRow(item);
            row.SetAccess(heldCommandsCurrent, restriction);
            EffectStops.Add(row);
        }
        Changed();
    }

    internal void RefreshEffectPreviewAccess()
    {
        if (heldContext != ViewContext()) InvalidateHeldCommands();
        else ApplyHeldAccess();
    }

    private (IEstateApi? Api, string? Author, string? Device) ViewContext() => (api(), author(), signingDevice?.Invoke());

    private void InvalidateHeldCommands()
    {
        heldContext = ViewContext();
        heldAccessVersion++;
        heldCommandsCurrent = false;
        ApplyHeldAccess();
    }

    private void ApplyHeldAccess()
    {
        string? restriction = heldCommandsCurrent && EffectStops.Any(stop => stop.Item.LocalPreviewAvailable == true) ? previewRestriction(By) : null;
        foreach (OperatorEffectStopRow stop in EffectStops) stop.SetAccess(heldCommandsCurrent, restriction);
    }

    private void Changed()
    {
        reviewed = false;
        Raise(nameof(Reviewed));
        Raise(nameof(Review));
        Raise(nameof(CanSign));
    }

    private async Task ReadAsync(Func<IEstateApi, Task> action)
    {
        if (api() is not { } estate)
        {
            Note = "Operator act unavailable: the runtime did not answer. Nothing was signed.";
            return;
        }

        try { await action(estate).ConfigureAwait(true); }
        catch (Exception exception) when (ClientFailure.FromException(exception) is not null)
        {
            Note = ClientFailure.FromException(exception)!.Message;
            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or HttpRequestException or JsonException or ArgumentException)
        {
            current = false;
            Note = "Operator act unavailable: " + exception.Message;
            Changed();
        }
    }
}
