// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Remote;

/// <summary>An open ask the act may answer with its recommendation, and whether the person selected it.</summary>
public sealed class RemoteAnswerChoice(OperatorAnswerItem item) : Observable
{
    private bool selected = true;

    /// <summary>The exact ask revision, its recommendation and that recommendation's hash, as the runtime listed them.</summary>
    public OperatorAnswerItem Item { get; } = item;

    /// <summary>Whether the act answers this ask; every ask starts selected and can be left out.</summary>
    public bool Selected { get => selected; set => Set(ref selected, value); }

    /// <summary>The ask and its recommendation by hash first, then the words.</summary>
    public string Label => "Ask " + Item.Ask.Id + " at " + Item.Ask.Hash + "\nRecommendation " + Item.RecommendationHash + ": " + Item.Recommendation +
        "\nQuestion: " + Item.Question + "\nIf unanswered: " + Item.Consequence
        + string.Concat((Item.SubjectEvidence ?? []).Select(finding => "\nPinned evidence: " + finding));
}

/// <summary>
/// From 0.9.4 (OPS-16): the operator answers the asks waiting on them, a selection or all, each with its recommendation, in one act. The
/// act shows each ask and recommendation by hash first and refuses before any signature if any changed since; each ask gets its own
/// decision naming the act, decidedAt the act's time, signed by this phone's presence key, which asks for presence at each signature as
/// every phone signature does, and is checked again before each signature. A change during the act stops it before the next signature;
/// what was written stands, and an ask once answered is never answered again.
/// </summary>
public sealed partial class RemoteViewModel
{
    private IReadOnlyList<RemoteAnswerChoice> answerChoices = [];
    private string answerMessage = string.Empty;
    private string readAnswersMessage = string.Empty;
    private string answerStake = "low";
    private bool answersReviewed;
    private bool answersCurrent;
    private string answerReviewReset = "";
    private IReadOnlyList<string> answerReceipts = [];

    /// <summary>The asks waiting on the signed-in operator, each with its recommendation, as last read from the runtime.</summary>
    public IReadOnlyList<RemoteAnswerChoice> AnswerChoices { get => answerChoices; private set { if (Set(ref answerChoices, value)) { Raise(nameof(HasAnswerChoices)); Raise(nameof(AnswerReview)); NotifyAnswerCommands(); } } }

    /// <summary>Whether any ask waits to be answered with its recommendation.</summary>
    public bool HasAnswerChoices => AnswerChoices.Count > 0;

    /// <summary>What the act observed: a refusal, a stop or its decisions, never an inferred downstream effect.</summary>
    public string AnswerMessage { get => answerMessage; private set => Set(ref answerMessage, value); }

    /// <summary>The observed result of reading the waiting asks.</summary>
    public string ReadAnswersMessage { get => readAnswersMessage; private set => Set(ref readAnswersMessage, value); }

    /// <summary>Each decision's stake; the asks supply none.</summary>
    public string AnswerStake
    {
        get => answerStake;
        set
        {
            if (!Set(ref answerStake, value)) return;
            if (AnswersReviewed) answerReviewReset = StakeChangeReviewMessage;
            AnswersReviewed = false;
            NotifyAnswerCommands();
        }
    }

    /// <summary>A fresh deliberate confirmation of the act as shown, cleared by any change.</summary>
    public bool AnswersReviewed
    {
        get => answersReviewed;
        set
        {
            if (!Set(ref answersReviewed, value && answersCurrent && Selected?.Current == true)) return;
            // From 0.9.5 (REMOTE-16): confirming creates the review instance the act is bound to; clearing it revokes that instance.
            if (answersReviewed)
            {
                ConfirmSigningReview(SigningAction.Answers, "answers", AnswerRevision(AnswerChoices.Select(c => c.Item)),
                    RemoteSigningReview.Digest([AnswerReview, .. AnswerChoices.Select(c => c.Label)]), AnswerInputs(SelectedAnswers(), AnswerStake));
                answerReviewReset = "";
            }
            else WithdrawSigningReview(SigningAction.Answers);
            NotifyAnswerCommands();
        }
    }

    private OperatorAnswerItem[] SelectedAnswers() => [.. AnswerChoices.Where(c => c.Selected).Select(c => c.Item)];

    private static string AnswerRevision(IEnumerable<OperatorAnswerItem> items) =>
        RemoteSigningReview.Digest([.. items.Select(item => item.Ask.Id + "@" + item.Ask.Hash + "#" + item.RecommendationHash)]);

    private static string AnswerInputs(IEnumerable<OperatorAnswerItem> chosen, string stake) => RemoteSigningReview.Digest(AnswerRevision(chosen), stake);

    private void ClearAnswersReviewed()
    {
        answersReviewed = false;
        WithdrawSigningReview(SigningAction.Answers);
    }

    /// <summary>Why the person needs to confirm the answers again.</summary>
    public string AnswerReviewReset => answerReviewReset;

    /// <summary>The decisions the last act wrote, each by its record id and hash.</summary>
    public IReadOnlyList<string> AnswerReceipts { get => answerReceipts; private set => Set(ref answerReceipts, value); }

    /// <summary>The act as it would be signed: the selected asks and recommendations by hash, the stake and how the phone signs.</summary>
    public string AnswerReview
    {
        get
        {
            RemoteAnswerChoice[] chosen = [.. AnswerChoices.Where(c => c.Selected)];
            if (chosen.Length == 0) return "Select at least one ask to answer with its recommendation.";
            var text = new StringBuilder($"One act answers {chosen.Length} {(chosen.Length == 1 ? "ask" : "asks")} with {(chosen.Length == 1 ? "its recommendation" : "their recommendations")}, each its own decision of stake {AnswerStake}, ");
            text.Append("each signed by this phone's presence key, which asks for your presence at every signature:");
            foreach (RemoteAnswerChoice choice in chosen)
                text.Append("\n- Proposed title: ").Append(AnswerTitle(choice.Item.Question)).Append("\n  Ask ").Append(choice.Item.Ask.Id)
                    .Append(" at ").Append(choice.Item.Ask.Hash).Append(", recommendation ").Append(choice.Item.RecommendationHash);
            return text.ToString();
        }
    }

    /// <summary>Reads the asks waiting on the signed-in operator from the runtime. Reading answers nothing.</summary>
    public AsyncCommand ReadAnswersCommand { get; private set; } = null!;

    /// <summary>Answers the selected asks with their recommendations in one act signed by this phone's presence key.</summary>
    public AsyncCommand SignAnswersCommand { get; private set; } = null!;

    private void InitializeAnswerCommands()
    {
        ReadAnswersCommand = Command(ReadAnswersAsync, () => !Busy && Selected?.Current == true);
        SignAnswersCommand = SigningCommand(SigningAction.Answers, SignAnswersAsync, CanSignAnswers);
    }

    private bool CanSignAnswers() => !Busy && Selected?.Current == true && answersCurrent && AnswersReviewed && HasPresenceKey &&
        AnswerChoices.Any(c => c.Selected) && DecisionType.Stakes.Contains(AnswerStake, StringComparer.Ordinal);

    private void NotifyAnswerCommands()
    {
        ReadAnswersCommand?.NotifyCanExecuteChanged();
        SignAnswersCommand?.NotifyCanExecuteChanged();
        Raise(nameof(AnswerReview));
        Raise(nameof(AnswerReviewReset));
    }

    private void SetAnswerChoices(IReadOnlyList<OperatorAnswerItem> items, bool current, string reviewReset = "", bool retainChoices = false)
    {
        foreach (RemoteAnswerChoice old in AnswerChoices) old.PropertyChanged -= ChoiceChanged;
        RemoteAnswerChoice[] choices = [.. items.Select(item =>
            (retainChoices ? AnswerChoices.FirstOrDefault(choice => SameAnswerItem(item, choice.Item)) : null)
            ?? new RemoteAnswerChoice(item))];
        foreach (RemoteAnswerChoice choice in choices) choice.PropertyChanged += ChoiceChanged;
        answersCurrent = current;
        ClearAnswersReviewed();
        answerReviewReset = choices.Length == 0 ? "" : reviewReset;
        Raise(nameof(AnswersReviewed));
        AnswerChoices = choices;
        NotifyAnswerCommands();

        void ChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (answersReviewed) answerReviewReset = "The selected asks changed. Review the proposed answers and confirm again.";
            ClearAnswersReviewed();
            Raise(nameof(AnswersReviewed));
            NotifyAnswerCommands();
        }
    }

    private async Task ReadAnswersAsync()
    {
        if (Selected is not { Current: true, Client: { } api } estate) return;
        ReadAnswersMessage = string.Empty;
        AnswerMessage = string.Empty;
        string reviewReset = AnswersReviewed ? "The asks were read again. Review the current choices and confirm again." : "";
        answerReviewReset = string.Empty;
        Busy = true;
        try
        {
            OperatorAnswerCandidatesResponse listed = await api.OperatorAnswerCandidatesAsync(estate.Connection.Principal, CancellationToken.None).ConfigureAwait(true);
            if (Selected != estate) return;
            SetAnswerChoices(listed.Ok ? listed.Items : [], listed.Ok, reviewReset);
            ReadAnswersMessage = !listed.Ok ? "The runtime cannot list the asks: " + listed.Problem!.Message
                : listed.Items.Count == 0 ? "No open ask waits on you." : "Review each ask and its recommendation, leave out any you do not answer this way, then confirm the act.";
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            if (Selected == estate) { SetAnswerChoices([], false); ReadAnswersMessage = "The asks could not be read. Refresh and read them again; nothing was signed or sent."; }
        }
        finally { Busy = false; }
    }

    private async Task SignAnswersAsync()
    {
        if (Selected is not { Client: { } api } estate) return;
        ReadAnswersMessage = string.Empty;
        AnswerMessage = string.Empty;
        OperatorAnswerItem[] chosen = SelectedAnswers();
        string stake = AnswerStake;
        string principal = estate.Connection.Principal;
        var receipts = new List<string>();
        bool retainChoices = false;
        string reviewReset = "The act read the remaining asks. Review the current choices and confirm again.";
        // From 0.9.5 (REMOTE-16): the act is bound to the review instance confirmed on screen, captured before any read, and every
        // record of the act checks it.
        RemoteSigningReview? signing = ConfirmedSigningReview(SigningAction.Answers, AnswerInputs(chosen, stake));
        try
        {
            if (Stopped()) return;
            // The act refuses whole, before any signature, when an ask or its recommendation changed since it was shown.
            OperatorAnswerCandidatesResponse fresh = await api.OperatorAnswerCandidatesAsync(principal, CancellationToken.None).ConfigureAwait(true);
            if (Selected != estate || Stopped()) return;
            if (!fresh.Ok || chosen.Any(c => !Unchanged(fresh, c)))
            {
                SetAnswerChoices(fresh.Ok ? fresh.Items : [], fresh.Ok);
                AnswerMessage = "An ask or its recommendation changed since the act showed it, or no longer waits on you. Nothing was signed or sent; review the current asks.";
                return;
            }

            DateTimeOffset latestSubject = await LatestSubjectTimeAsync(api, chosen.Select(c => ("ask", c.Ask))).ConfigureAwait(true);
            if (Selected != estate || Stopped()) return;
            (DateTimeOffset runtimeAt, string? timeProblem) = await ReadSigningTimeAsync(api, principal, latestSubject).ConfigureAwait(true);
            if (Selected != estate || Stopped()) return;
            if (timeProblem is not null) { AnswerMessage = timeProblem; return; }

            string act = new MonotonicUlidGenerator().Next(runtimeAt).Value;
            string decidedAt = RecordParser.FormatTimestamp(runtimeAt);
            for (int i = 0; i < chosen.Length; i++)
            {
                OperatorAnswerItem item = chosen[i];
                JsonElement body = BatchAnswerBody(item.Ask, item.Question, item.Recommendation, principal, act, decidedAt, chosen.Length, stake);
                var request = new NewRecordRequest("decision", principal, body);
                // Checked again before the presence key asks and once more before its signature leaves: the exact prepared record, and the ask
                // and recommendation as shown. The runtime checks both again when it writes.
                WriteOutcome outcome = await WriteWithReviewedTimeAsync(signing!, estate, api, request, runtimeAt,
                    () => Unchanged(api.OperatorAnswerCandidatesAsync(principal, CancellationToken.None).GetAwaiter().GetResult(), item)).ConfigureAwait(true);
                if (outcome.Written is { } written && outcome.Problem is null)
                {
                    receipts.Add("Decision " + written.Id + " at " + written.Hash + " answers ask " + item.Ask.Id);
                    continue;
                }

                string reason = outcome.Written is { } stored ? $"decision {stored.Id} was stored with a recovery problem: {outcome.Problem!.Message}" : outcome.Problem?.Message ?? "no receipt and no refusal was returned";
                retainChoices = RetainUnsignedBatchChoices(outcome.Problem);
                reviewReset = BatchReviewResetAfter(outcome.Problem, reviewReset);
                AnswerMessage = (receipts.Count == 0 ? "The act signed nothing" : $"The act stopped after {receipts.Count} of {chosen.Length} decisions") +
                    $": {reason}" + (retainChoices ? "" : " Read the asks again before answering the rest. An ask already answered is never answered again.");
                if (outcome.Written is { } kept) receipts.Add("Decision " + kept.Id + " at " + kept.Hash + " answers ask " + item.Ask.Id + " (reconcile on the desktop)");
                return;
            }

            AnswerMessage = $"Act {act}: {receipts.Count} {(receipts.Count == 1 ? "decision" : "decisions")} written, each answering its ask with its recommendation. This confirms the recorded answers only.";
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            AnswerMessage = (receipts.Count == 0 ? "The act has no confirmed outcome" : $"The act stopped after {receipts.Count} of {chosen.Length} decisions") +
                ": the runtime could not be reached or answered unreadably. Read the asks again; an ask already answered is never answered again, so nothing is answered twice.";
        }
        finally
        {
            AnswerReceipts = receipts;
            if (Selected == estate && estate.Client is not null)
            {
                try
                {
                    OperatorAnswerCandidatesResponse after = await api.OperatorAnswerCandidatesAsync(principal, CancellationToken.None).ConfigureAwait(true);
                    if (Selected == estate) SetAnswerChoices(after.Ok ? after.Items : [], after.Ok, reviewReset, retainChoices);
                }
                catch (Exception exception) when (DecisionFailure(exception)) { if (Selected == estate) SetAnswerChoices([], false); }
            }
        }

        // A review revoked before or during the act stops it before its next record, with the reason beside the action.
        bool Stopped()
        {
            if (signing is { Live: true }) return false;
            Problem stopped = signing is null ? new(ReviewLeftCode, ReviewLeftBeforePresence, []) : StoppedProblem(signing, signed: false);
            retainChoices = true;
            reviewReset = BatchReviewResetAfter(stopped, reviewReset);
            AnswerMessage = (receipts.Count == 0 ? "The act signed nothing" : $"The act stopped after {receipts.Count} of {chosen.Length} decisions") + $": {stopped.Message}";
            return true;
        }
    }

    private static bool RetainUnsignedBatchChoices(Problem? problem) => problem?.Code is CutReviewClosedCode or ReviewLeftCode or ReviewChangedCode or "not-signed" or "presence-required";

    private static bool Unchanged(OperatorAnswerCandidatesResponse current, OperatorAnswerItem shown) =>
        current.Ok && current.Items.SingleOrDefault(i => i.Ask.Id == shown.Ask.Id) is { } now && SameAnswerItem(now, shown);

    private static bool SameAnswerItem(OperatorAnswerItem now, OperatorAnswerItem shown) =>
        now.Ask == shown.Ask && now.RecommendationHash == shown.RecommendationHash
        && CanonicalJson.Serialize(JsonSerializer.SerializeToElement(now, ProtocolJson.Options)) == CanonicalJson.Serialize(JsonSerializer.SerializeToElement(shown, ProtocolJson.Options));

    private static JsonElement BatchAnswerBody(OperatorClosePin ask, string question, string recommendation, string principal,
        string act, string decidedAt, int count, string stake)
    {
        JsonObject body = OperatorAnswers.DecisionBody(ask.Id, ask.Hash, question, recommendation, principal, act, decidedAt, count, stake);
        body["title"] = AnswerTitle(question);
        return JsonSerializer.SerializeToElement(body);
    }
}
