// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Sdk;

namespace Vericairn.Remote;

/// <summary>One ready operator item and the person's choice for it: sign it, leave it waiting, or, for a request, dismiss it with a reason.</summary>
public sealed class RemoteActChoice(OperatorActItem item, bool waitForReview = false) : Observable
{
    // Answers and action requests start chosen to sign. Acceptances, publication requests and release approvals start waiting.
    private string choice = item.IsAcceptance || item.PublicationDestination is not null || waitForReview ? "wait" : "sign";
    private string reason = string.Empty;

    /// <summary>The item as the runtime listed it, with what its signature records and its exact subject and basis.</summary>
    public OperatorActItem Item { get; } = item;

    /// <summary>What may be chosen: only a request may be dismissed.</summary>
    public IReadOnlyList<string> Choices { get; } = (item.PublicationDestination is not null, item.Dismissable) switch
    {
        (true, true) => ["wait", "dismiss"],
        (true, false) => ["wait"],
        (false, true) => ["sign", "wait", "dismiss"],
        _ => ["sign", "wait"],
    };

    /// <summary>sign, wait or dismiss.</summary>
    public string Choice { get => choice; set { if (Choices.Contains(value)) Set(ref choice, value); } }

    /// <summary>The person's reason for a dismissal.</summary>
    public string Reason { get => reason; set => Set(ref reason, value); }

    /// <summary>The item with what its signature records, its exact subject and basis.</summary>
    public string Label
    {
        get
        {
            string? destination = Item.PublicationDestination;
            string Show(string value) => destination is null ? value : PresenceNoticeReader.Sanitize(value);
            var text = new StringBuilder($"[{Item.Kind}] {Show(Item.Title)}\nSigns: {Show(Item.Records)}\nSubject: {Item.SubjectType} {Item.Subject.Id} at {Item.Subject.Hash}");
            if (destination is not null) text.Append("\nIntended destination: ").Append(Show(destination));
            foreach (OperatorClosePin basis in Item.Basis) text.Append("\nBasis: ").Append(basis.Id).Append(" at ").Append(basis.Hash);
            foreach (OperatorActReview review in Item.Reviews ?? [])
                text.Append("\nReview ").Append(review.Id).Append(" at ").Append(review.Hash).Append(" by ").Append(review.By).Append(": ").Append(review.Outcome).Append(", ").Append(review.Independence).Append(", of ").Append(review.SubjectHash);
            if (Item.Recommendation is not null) text.Append("\nRecommendation ").Append(Item.RecommendationHash).Append(": ").Append(Item.Recommendation);
            foreach (string finding in Item.SubjectEvidence ?? []) text.Append("\nPinned evidence: ").Append(finding);
            return text.ToString();
        }
    }
}

/// <summary>
/// From 0.9.4 (OPS-24): the same reviewed list as vericairn operator act --ready. Every operator item whose command is ready for the
/// signed-in operator, each with what its signature records; the person leaves any item waiting or dismisses a request with a reason,
/// reviews the act and confirms it. The act refuses whole, before any signature, if any item changed since it was shown; each record is
/// then the one the runtime's act would sign, prepared by the runtime and signed by this phone's presence key, one presence check each as
/// every phone signature is, and checked against the item as shown before each signature. A change during the act stops it before the
/// next signature; what was written stands, and nothing outside the reviewed list is signed.
/// </summary>
public sealed partial class RemoteViewModel
{
    private IReadOnlyList<RemoteActChoice> actChoices = [];
    private string actMessage = string.Empty;
    private string readActMessage = string.Empty;
    private string unfinishedActionStatus = string.Empty;
    private string repositoryPublicationGuidance = string.Empty;
    private string actStake = "low";
    private bool actReviewed;
    private bool actCurrent;
    private string actReviewReset = "";
    private IReadOnlyList<string> actReceipts = [];

    /// <summary>The ready items of the signed-in operator, as last read from the runtime.</summary>
    public IReadOnlyList<RemoteActChoice> ActChoices => actChoices;

    /// <summary>Whether any item is ready.</summary>
    public bool HasActChoices => ActChoices.Count > 0;

    /// <summary>What the act observed: a refusal, a stop or its records, never an inferred downstream effect.</summary>
    public string ActMessage { get => actMessage; private set => Set(ref actMessage, value); }

    /// <summary>The observed result of reading the ready items.</summary>
    public string ReadActMessage { get => readActMessage; private set => Set(ref readActMessage, value); }

    /// <summary>Separate close commands for repository publications in this listing.</summary>
    public string RepositoryPublicationGuidance { get => repositoryPublicationGuidance; private set => Set(ref repositoryPublicationGuidance, value); }

    /// <summary>The unfinished operator action as last reported by the selected runtime, when present.</summary>
    public string UnfinishedActionStatus { get => unfinishedActionStatus; private set => Set(ref unfinishedActionStatus, value); }

    /// <summary>Each answer's decision stake.</summary>
    public string ActStake
    {
        get => actStake;
        set
        {
            if (!Set(ref actStake, value)) return;
            if (ActChoices.Any(choice => choice.Item.Kind == "answer" && choice.Choice == "sign"))
            {
                if (ActReviewed) actReviewReset = StakeChangeReviewMessage;
                ActReviewed = false;
            }
            NotifyActCommands();
        }
    }

    /// <summary>A fresh deliberate confirmation of the act as shown, cleared by any change.</summary>
    public bool ActReviewed
    {
        get => actReviewed;
        set
        {
            if (!Set(ref actReviewed, value && actCurrent && Selected?.Current == true)) return;
            // From 0.9.5 (REMOTE-16): confirming creates the review instance the act is bound to; clearing it revokes that instance.
            if (actReviewed)
            {
                ConfirmSigningReview(SigningAction.Act, "act", ActRevision(ActChoices.Select(c => c.Item)),
                    RemoteSigningReview.Digest([ActReview, .. ActChoices.Select(c => c.Label)]), ActInputs(ActingChoices(), ActStake));
                actReviewReset = "";
            }
            else WithdrawSigningReview(SigningAction.Act);
            NotifyActCommands();
        }
    }

    // The items acted on, each with its chosen action and dismissal reason as confirmed; later edits never reach the records.
    private sealed record ActingChoice(OperatorActItem Item, string Choice, string Reason);

    private ActingChoice[] ActingChoices() => [.. ActChoices.Where(c => c.Choice != "wait").Select(c => new ActingChoice(c.Item, c.Choice, c.Reason.Trim()))];

    private static string ActRevision(IEnumerable<OperatorActItem> items) =>
        RemoteSigningReview.Digest([.. items.Select(item => item.Id + "@" + item.Subject.Hash)]);

    private static string ActInputs(IEnumerable<ActingChoice> acting, string stake) =>
        RemoteSigningReview.Digest([.. acting.Select(c => c.Item.Id + "@" + c.Item.Subject.Hash + ":" + c.Choice + ":" + c.Reason), stake]);

    private void ClearActReviewed()
    {
        actReviewed = false;
        WithdrawSigningReview(SigningAction.Act);
    }

    /// <summary>Why the person needs to confirm the ready items again.</summary>
    public string ActReviewReset => actReviewReset;

    /// <summary>The records the last act wrote.</summary>
    public IReadOnlyList<string> ActReceipts { get => actReceipts; private set => Set(ref actReceipts, value); }

    /// <summary>The act as it would be signed: what is signed, dismissed and left waiting, and how the phone signs.</summary>
    public string ActReview
    {
        get
        {
            if (ActChoices.Count == 0) return "No operator item is ready.";
            var text = new StringBuilder($"One act signs {ActChoices.Count(c => c.Choice == "sign")} and dismisses {ActChoices.Count(c => c.Choice == "dismiss")} of {ActChoices.Count} ready items; the rest wait, and nothing else is signed. ");
            text.Append("Each record is signed by this phone's presence key, which asks for your presence at every signature.");
            foreach (RemoteActChoice choice in ActChoices)
            {
                text.Append('\n').Append(choice.Choice).Append(": ").Append(choice.Item.Id).Append(" at ").Append(choice.Item.Subject.Hash);
                if (choice.Item.Kind == "answer" && choice.Choice == "sign")
                    text.Append("\nProposed title: ").Append(AnswerTitle(choice.Item.Question ?? choice.Item.Title)).Append("\nStake: ").Append(ActStake);
            }
            return text.ToString();
        }
    }

    /// <summary>Reads the ready items of the signed-in operator. Reading signs nothing.</summary>
    public AsyncCommand ReadActCommand { get; private set; } = null!;

    /// <summary>Signs the reviewed act with this phone's presence key.</summary>
    public AsyncCommand SignActCommand { get; private set; } = null!;

    private void InitializeActCommands()
    {
        ReadActCommand = Command(ReadActAsync, () => !Busy && Selected?.Current == true);
        SignActCommand = SigningCommand(SigningAction.Act, SignActAsync, CanSignAct);
    }

    private bool CanSignAct() => !Busy && Selected?.Current == true && actCurrent && ActReviewed && HasPresenceKey && ActChoices.Any(c => c.Choice != "wait") &&
        ActChoices.All(c => c.Choice != "dismiss" || c.Reason.Trim().Length > 0) && Records.Types.DecisionType.Stakes.Contains(ActStake, StringComparer.Ordinal);

    private void NotifyActCommands()
    {
        ReadActCommand?.NotifyCanExecuteChanged();
        SignActCommand?.NotifyCanExecuteChanged();
        Raise(nameof(ActReview));
        Raise(nameof(ActReviewReset));
    }

    private void SetActListing(OperatorActListResponse? listing, string reviewReset = "", bool retainChoices = false)
    {
        IReadOnlyList<OperatorActItem> items = listing is { Ok: true } ? listing.Items : [];
        foreach (RemoteActChoice old in ActChoices) old.PropertyChanged -= ChoiceChanged;
        RemoteActChoice[] choices = [.. items.Select(item =>
            (retainChoices ? ActChoices.FirstOrDefault(choice => SameActItem(item, choice.Item)) : null)
            ?? new RemoteActChoice(item, ReleaseExposureStops.Any(stop => stop.ReleaseRequest is { } request
                && item.SubjectType == request.Type && item.Subject.Id == request.Id && item.Subject.Hash == request.Hash)))];
        foreach (RemoteActChoice choice in choices) choice.PropertyChanged += ChoiceChanged;
        actChoices = choices;
        RepositoryPublicationGuidance = listing is null ? string.Empty : string.Join("\n\n", listing.Held
            .Where(item => item.Kind == OperatorHeldItem.RepositoryPublication).Select(item => item.Clears));
        actCurrent = listing is { Ok: true };
        ClearActReviewed();
        actReviewReset = choices.Length == 0 ? "" : reviewReset;
        Raise(nameof(ActReviewed));
        Raise(nameof(ActChoices));
        Raise(nameof(HasActChoices));
        NotifyActCommands();

        void ChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (actReviewed) actReviewReset = "The choices or dismissal reason changed. Review the proposed act and confirm again.";
            ClearActReviewed();
            Raise(nameof(ActReviewed));
            NotifyActCommands();
        }
    }

    private async Task ReadActAsync()
    {
        if (Selected is not { Current: true, Client: { } api } estate) return;
        ReadActMessage = string.Empty;
        ActMessage = string.Empty;
        UnfinishedActionStatus = string.Empty;
        string reviewReset = ActReviewed ? "The ready items were read again. Review the current choices and confirm again." : "";
        actReviewReset = string.Empty;
        Busy = true;
        try
        {
            OperatorActListResponse listed = await api.OperatorActItemsAsync(estate.Connection.Principal, CancellationToken.None).ConfigureAwait(true);
            if (Selected != estate) return;
            SetActListing(listed, reviewReset);
            ReadActMessage = !listed.Ok ? "The runtime cannot list the ready items: " + listed.Problem!.Message
                : listed.Items.Count == 0 ? "No operator item is ready." : "Leave any item waiting, or dismiss a request with your reason; review the act and confirm it before signing.";
            await ReadUnfinishedActionAsync(estate, api).ConfigureAwait(true);
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            if (Selected == estate) { SetActListing(null); ReadActMessage = "The ready items could not be read. Refresh and read them again; nothing was signed or sent."; }
        }
        finally { Busy = false; }
    }

    private async Task ReadUnfinishedActionAsync(RemoteEstate estate, IEstateApi api)
    {
        try
        {
            OperatorUnfinishedResponse unfinished = await api.OperatorUnfinishedAsync(CancellationToken.None).ConfigureAwait(true);
            if (Selected != estate) return;
            UnfinishedActionStatus = unfinished.Problem is { } problem ? "Unfinished operator action unavailable. " + problem.Message
                : unfinished.Action is { } action ? $"Unfinished operator action. {action.Summary}.\n{action.NextStep}" : string.Empty;
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            if (Selected == estate) UnfinishedActionStatus = "The runtime's unfinished operator action could not be read.";
        }
    }

    private async Task SignActAsync()
    {
        if (Selected is not { Client: { } api } estate) return;
        ReadActMessage = string.Empty;
        ActMessage = string.Empty;
        ActingChoice[] acting = ActingChoices();
        string stake = ActStake;
        string principal = estate.Connection.Principal;
        var receipts = new List<string>();
        bool retainChoices = false;
        string reviewReset = "The act read the remaining ready items. Review the current choices and confirm again.";
        // From 0.9.5 (REMOTE-16): the act is bound to the review instance confirmed on screen, captured before any read, and every
        // record of the act checks it.
        RemoteSigningReview? signing = ConfirmedSigningReview(SigningAction.Act, ActInputs(acting, stake));
        try
        {
            if (Stopped()) return;
            // The act refuses whole, before any signature, when an item changed since it was shown or another became ready.
            OperatorActListResponse fresh = await api.OperatorActItemsAsync(principal, CancellationToken.None).ConfigureAwait(true);
            if (Selected != estate || Stopped()) return;
            if (!fresh.Ok || fresh.Items.Count != ActChoices.Count || ActChoices.Any(c => !Unchanged(fresh, c.Item)))
            {
                SetActListing(fresh);
                ActMessage = "A ready item changed since the act showed it, or the list changed. Nothing was signed or sent; review the current list.";
                return;
            }

            DateTimeOffset latestSubject = await LatestSubjectTimeAsync(api, acting.Select(c => (c.Item.SubjectType, c.Item.Subject))).ConfigureAwait(true);
            if (Selected != estate || Stopped()) return;
            (DateTimeOffset runtimeAt, string? timeProblem) = await ReadSigningTimeAsync(api, principal, latestSubject).ConfigureAwait(true);
            if (Selected != estate || Stopped()) return;
            if (timeProblem is not null) { ActMessage = timeProblem; return; }

            string act = new MonotonicUlidGenerator().Next(runtimeAt).Value;
            string decidedAt = RecordParser.FormatTimestamp(runtimeAt);
            int answers = acting.Count(c => c.Item.Kind == "answer");
            for (int i = 0; i < acting.Length; i++)
            {
                ActingChoice choice = acting[i];
                OperatorActItem item = choice.Item;
                NewRecordRequest request = item.Kind switch
                {
                    "answer" => new("decision", principal, BatchAnswerBody(item.Subject, item.Question ?? item.Title,
                        item.Recommendation ?? string.Empty, principal, act, decidedAt, answers, stake)),
                    "request" => new("operator-request-close", principal, JsonSerializer.SerializeToElement(OperatorActs.RequestClose(choice.Choice == "dismiss" ? choice.Reason : null)),
                        Subject: item.SubjectType + ":" + item.Subject.Id + ":" + item.Subject.Hash, Expected: item.Subject.Hash),
                    _ => new("acceptance", principal, JsonSerializer.SerializeToElement(OperatorActs.Acceptance(item.Kind, item.Basis.Select(b => b.Id), item.Self)),
                        Subject: item.SubjectType + ":" + item.Subject.Id + ":" + item.Subject.Hash, Expected: item.Subject.Hash),
                };
                // Checked again before the presence key asks and once more before its signature leaves: the exact prepared record and the item
                // as shown. The runtime checks the record against the estate again when it writes.
                WriteOutcome outcome = await WriteWithReviewedTimeAsync(signing!, estate, api, request, runtimeAt,
                    () => Unchanged(api.OperatorActItemsAsync(principal, CancellationToken.None).GetAwaiter().GetResult(), item)).ConfigureAwait(true);
                if (outcome.Written is { } written && outcome.Problem is null)
                {
                    receipts.Add((choice.Choice == "dismiss" ? "Dismissed " : "Signed ") + item.Id + " as " + written.Id + " at " + written.Hash);
                    continue;
                }

                string reason = outcome.Written is { } stored ? $"record {stored.Id} was stored with a recovery problem: {outcome.Problem!.Message}" : outcome.Problem?.Message ?? "no receipt and no refusal was returned";
                retainChoices = RetainUnsignedBatchChoices(outcome.Problem);
                reviewReset = BatchReviewResetAfter(outcome.Problem, reviewReset);
                ActMessage = (receipts.Count == 0 ? "The act signed nothing" : $"The act stopped after {receipts.Count} of {acting.Length} records") +
                    $": {reason}" + (retainChoices ? "" : " Read the ready items again before acting on the rest. An item already signed is no longer ready.");
                if (outcome.Written is { } kept) receipts.Add("Signed " + item.Id + " as " + kept.Id + " at " + kept.Hash + " (reconcile on the desktop)");
                return;
            }

            ActMessage = $"Act {act}: {receipts.Count} {(receipts.Count == 1 ? "record" : "records")} written. This confirms the recorded acts only; no publication or other downstream effect is implied.";
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            ActMessage = (receipts.Count == 0 ? "The act has no confirmed outcome" : $"The act stopped after {receipts.Count} of {acting.Length} records") +
                ": the runtime could not be reached or answered unreadably. Read the ready items again; an item already signed is no longer ready, so nothing is signed twice.";
        }
        finally
        {
            ActReceipts = receipts;
            if (Selected == estate && estate.Client is not null)
            {
                try
                {
                    OperatorActListResponse after = await api.OperatorActItemsAsync(principal, CancellationToken.None).ConfigureAwait(true);
                    if (Selected == estate) SetActListing(after, reviewReset, retainChoices);
                }
                catch (Exception exception) when (DecisionFailure(exception)) { if (Selected == estate) SetActListing(null); }
            }
        }

        // A review revoked before or during the act stops it before its next record, with the reason beside the action.
        bool Stopped()
        {
            if (signing is { Live: true }) return false;
            Problem stopped = signing is null ? new(ReviewLeftCode, ReviewLeftBeforePresence, []) : StoppedProblem(signing, signed: false);
            retainChoices = true;
            reviewReset = BatchReviewResetAfter(stopped, reviewReset);
            ActMessage = (receipts.Count == 0 ? "The act signed nothing" : $"The act stopped after {receipts.Count} of {acting.Length} records") + $": {stopped.Message}";
            return true;
        }
    }

    private static bool Unchanged(OperatorActListResponse current, OperatorActItem shown) =>
        current.Ok && current.Items.SingleOrDefault(i => i.Id == shown.Id) is { } now && SameActItem(now, shown);

    private static bool SameActItem(OperatorActItem now, OperatorActItem shown) =>
        now.Id == shown.Id
        && CanonicalJson.Serialize(JsonSerializer.SerializeToElement(now, ProtocolJson.Options)) == CanonicalJson.Serialize(JsonSerializer.SerializeToElement(shown, ProtocolJson.Options));
}
