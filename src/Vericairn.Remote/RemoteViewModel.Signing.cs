// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const string PreparingSignature = "Preparing…";
    private const int CutReviewByteLimit = 256 * 1024;
    private const string CutReviewClosedCode = "approval-review-closed";
    private const string CutReviewClosedMessage = "The exact approval was closed before confirmation.";
    private const string ReviewLeftCode = "review-left";
    private const string ReviewLeftBeforePresence = "Remote left this review before asking for your presence. Nothing was signed or sent.";
    private const string ReviewLeftAfterSignature = "Remote left this review before the signature could leave the phone. The signature was discarded and nothing was sent.";
    private const string ReviewLeftDuringPresence = "Remote left this review while it was asking for your presence. Nothing was signed or sent.";
    private const string ReviewChangedCode = "review-changed";
    private const string ReviewChangedMessage = "The confirmed review changed before signing: its confirmation was cleared or an input it named changed. Nothing was signed or sent.";
    private enum SigningAction { Decision, Intervention, Answers, Act }
    private sealed record CutReviewContent(string CanonicalText, IReadOnlyList<RemoteReviewMaterial> Items);
    private SigningAction signingAction;
    private string signingStatus = string.Empty;
    private string cutReviewText = string.Empty;
    private TaskCompletionSource<bool>? cutReview;
    private TaskCompletionSource? cutReviewHandoff;
    private RemoteSigningReview? cutReviewSigning;
    private int cutReviewEpoch;
    private readonly RemoteSigningReview?[] signingReviews = new RemoteSigningReview?[4];
    private string? presentedSurface;
    private bool holdRevokedApproval;

    /// <summary>The exact canonical material from the writing runtime, shown before asking the presence key to sign.</summary>
    public string CutReviewText
    {
        get => cutReviewText;
        private set
        {
            if (!Set(ref cutReviewText, value)) return;
            Raise(nameof(HasCutReview));
            ConfirmCutReviewCommand.NotifyCanExecuteChanged();
            CancelCutReviewCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Whether the person can review and confirm the complete approval now.</summary>
    public bool HasCutReview => cutReviewText.Length > 0;

    /// <summary>The estate, runtime and signer pinned to this prepared approval.</summary>
    public IReadOnlyList<RemoteReviewField> CutReviewDestination { get; private set; } = [];

    /// <summary>The exact proposed record and individually headed evidence from the validated runtime rendering.</summary>
    public IReadOnlyList<RemoteReviewMaterial> CutReviewMaterials { get; private set; } = [];

    /// <summary>Confirm the complete approval on this device and continue to its native presence prompt.</summary>
    public AsyncCommand ConfirmCutReviewCommand { get; private set; } = null!;

    /// <summary>Leave the approval unsigned.</summary>
    public AsyncCommand CancelCutReviewCommand { get; private set; } = null!;

    private void InitializeCutReviewCommands()
    {
        ConfirmCutReviewCommand = Command(() => EndCutReview(true), () => HasCutReview && cutReview is not null && cutReviewSigning?.Live == true);
        CancelCutReviewCommand = Command(() => EndCutReview(false), () => HasCutReview);
    }

    internal void CancelCutReview()
    {
        cutReviewEpoch++;
        _ = EndCutReview(false);
    }

    /// <summary>
    /// Revokes every review instance, confirmed or signing: the review is no longer the one on screen in the foreground, because the
    /// operating system moved Remote to the background, the view stopped showing this model, the account changed or the review was
    /// replaced. No presence prompt starts afterwards, a prompt already started is cancelled, and a signature that completes is never
    /// kept or sent. Only a new confirmation signs again. Safe to call from any thread.
    /// </summary>
    internal void LeaveSigningReview()
    {
        foreach (RemoteSigningReview? review in signingReviews) RevokeSigningReview(review, RemoteSigningReview.Left);
    }

    /// <summary>
    /// The operating system moved Remote to the background. The app's own native presence prompt over Remote is not a background
    /// transition and never calls this.
    /// </summary>
    internal void ObserveAppBackground() => LeaveSigningReview();

    /// <summary>
    /// The view now shows <paramref name="page"/>. A review presented by another page has left the screen and is revoked. A review
    /// confirmed before any page presented it belongs to the first page that does.
    /// </summary>
    internal void PresentSigningSurface(string? page)
    {
        presentedSurface = page;
        // The view calls this while it changes page, so the cleared confirmations follow once that change has finished.
        foreach (RemoteSigningReview? review in signingReviews)
            if (review is not null && !review.Presents(page)) RevokeSigningReview(review, RemoteSigningReview.Left, afterCurrentChange: true);
    }

    /// <summary>
    /// The view hides its reviews without changing page, as the drawer does when it opens over them: every review is revoked. With
    /// <paramref name="holdApproval"/>, an exact approval stays on screen, no longer able to be confirmed, until the drawer closes or
    /// a destination is chosen.
    /// </summary>
    internal void HideSigningReviews(bool holdApproval)
    {
        holdRevokedApproval = holdApproval && HasCutReview;
        LeaveSigningReview();
    }

    /// <summary>The drawer closed over an exact approval it revoked: the approval leaves the screen with its reason.</summary>
    internal void ReleaseHeldApproval()
    {
        if (!holdRevokedApproval) return;
        holdRevokedApproval = false;
        if (HasCutReview && cutReviewSigning?.Live != true) CancelCutReview();
    }

    /// <summary>A batch's disclosure collapsed, hiding its preview and confirmation: that batch's review is revoked.</summary>
    internal void HideBatchReview(bool act) =>
        RevokeSigningReview(signingReviews[(int)(act ? SigningAction.Act : SigningAction.Answers)], RemoteSigningReview.Left);

    private string SigningAccount() => Selected?.Connection is not { } connection ? "" : RemoteSigningReview.Digest(connection.Id, connection.Estate,
        connection.Principal, connection.Identity, connection.Device, connection.DevicePublicKey, connection.PresenceDevice, connection.PresenceDevicePublicKey);

    // The person confirmed what is on screen: a new review instance replaces any earlier one for the same action.
    private RemoteSigningReview ConfirmSigningReview(SigningAction action, string subject, string revision, string material, string inputs)
    {
        RevokeSigningReview(signingReviews[(int)action], RemoteSigningReview.Changed);
        var review = new RemoteSigningReview((int)action, SigningAccount(), subject, revision, material, inputs, presentedSurface);
        signingReviews[(int)action] = review;
        return review;
    }

    // The confirmation was cleared or one of its inputs changed.
    private void WithdrawSigningReview(SigningAction action) => RevokeSigningReview(signingReviews[(int)action], RemoteSigningReview.Changed);

    // Captured synchronously when the person taps the signing action: the live review they confirmed, for these exact inputs.
    private RemoteSigningReview? ConfirmedSigningReview(SigningAction action, string inputs) =>
        signingReviews[(int)action] is { Live: true } review && review.Inputs == inputs && review.Account == SigningAccount() ? review : null;

    private void RevokeSigningReview(RemoteSigningReview? review, string reason, bool afterCurrentChange = false)
    {
        if (review is null || !review.Revoke(reason)) return;
        if (Dispatcher.UIThread.CheckAccess() && !afterCurrentChange) SigningReviewRevoked(review, reason);
        else Dispatcher.UIThread.Post(() => SigningReviewRevoked(review, reason));
    }

    // A revoked review's confirmation is cleared with its reason, so nothing regains eligibility without a new confirmation.
    private void SigningReviewRevoked(RemoteSigningReview review, string reason)
    {
        if (ReferenceEquals(cutReviewSigning, review))
        {
            // Its exact approval can no longer be confirmed: the attempt waiting for it stops now, and the approval leaves the screen
            // once the change that revoked it has finished.
            cutReview?.TrySetResult(false);
            cutReview = null;
            ConfirmCutReviewCommand.NotifyCanExecuteChanged();
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(cutReviewSigning, review) && !holdRevokedApproval) CancelCutReview();
            });
        }
        if (reason == RemoteSigningReview.Changed || !ReferenceEquals(signingReviews[review.Kind], review)) return;
        const string reset = "Remote left this review. Review it and confirm again before signing.";
        switch ((SigningAction)review.Kind)
        {
            case SigningAction.Decision when materialReviewed:
                materialReviewed = false;
                DecisionReviewReset = reset;
                NotifyDecision();
                break;
            case SigningAction.Answers when answersReviewed:
                answersReviewed = false;
                answerReviewReset = reset;
                Raise(nameof(AnswersReviewed));
                NotifyAnswerCommands();
                break;
            case SigningAction.Act when actReviewed:
                actReviewed = false;
                actReviewReset = reset;
                Raise(nameof(ActReviewed));
                NotifyActCommands();
                break;
        }
    }

    private Task EndCutReview(bool confirmed)
    {
        TaskCompletionSource<bool>? pending = cutReview;
        TaskCompletionSource? handoff = cutReviewHandoff;
        RemoteSigningReview? signing = cutReviewSigning;
        cutReview = null;
        cutReviewHandoff = null;
        cutReviewSigning = null;
        holdRevokedApproval = false;
        // Confirming moves the review back to its originating page, as one of its steps, before that page returns. Closing the
        // approval revokes the review.
        bool proceed = confirmed && pending is not null && signing is not null && signing.Step(signing.ConfirmExact);
        if (!proceed) RevokeSigningReview(signing, RemoteSigningReview.Closed);
        CutReviewText = string.Empty;
        CutReviewDestination = [];
        Raise(nameof(CutReviewDestination));
        CutReviewMaterials = [];
        Raise(nameof(CutReviewMaterials));
        pending?.TrySetResult(proceed);
        // Confirm and sign lasts until its signature is handed to the client or the attempt stops.
        return proceed && handoff is not null ? handoff.Task : Task.CompletedTask;
    }

    private static CutReviewContent? ReadableCutRendering(RuntimeConnection connection, RecordPrepared prepared)
    {
        if (connection.PresenceDevice is not string device || DeviceSignedRecords.ReviewedCutHash(prepared, device) is null
            || prepared.CutRendering is not JsonElement rendering
            || RemoteDecisionReader.Property(rendering, "repository").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            || RemoteDecisionReader.Property(rendering, "files").ValueKind != JsonValueKind.Array
            || RemoteDecisionReader.Rows(rendering, "files").Any(file => RemoteDecisionReader.Text(file, "text") is not string fileText
                || fileText.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))
                || ContentHash.Sha256(Encoding.UTF8.GetBytes(fileText)) != RemoteDecisionReader.Text(file, "hash")))
            return null;

        string text = CutRenderingJson.Serialize(rendering, pretty: true);
        if (Encoding.UTF8.GetByteCount(text) > CutReviewByteLimit) return null;

        RemoteDecisionEvidence[] evidence = RemoteDecisionReader.Rows(rendering, "files").Select(file =>
            new RemoteDecisionEvidence(RemoteDecisionReader.Text(file, "hash")!,
                CutRenderingJson.EscapeInvisibleCharacters(RemoteDecisionReader.Text(file, "text")!))
            {
                Title = CutRenderingJson.EscapeInvisibleCharacters(RemoteDecisionReader.Text(file, "name") ?? ""),
            }).ToArray();
        return new(text,
        [
            new("Proposed record", prepared.Id, prepared.Hash,
                CutRenderingJson.Serialize(RemoteDecisionReader.Property(rendering, "cut"), pretty: true), true),
            .. RemoteDecisionReader.EvidenceCards(evidence, "Evidence"),
            .. RemoteDecisionReader.Rows(rendering, "records").Select(record => new RemoteReviewMaterial(
                CutRecordHeading(record), RemoteDecisionReader.Text(record, "id") ?? "",
                RemoteDecisionReader.Text(record, "hash") ?? "", CutRenderingJson.Serialize(record, pretty: true), true)),
        ]);
    }

    private static string CutRecordHeading(JsonElement record) =>
        RemoteDecisionReader.Text(record, "type") is { Length: > 0 } type
            ? CutRenderingJson.EscapeInvisibleCharacters(char.ToUpperInvariant(type[0]) + type[1..].Replace('-', ' ') + " record")
            : "Related record";

    /// <summary>The current stage of a signed submission, or empty when none is in flight.</summary>
    public string SigningStatus
    {
        get => signingStatus;
        private set
        {
            if (Set(ref signingStatus, value))
            {
                Raise(nameof(SigningInProgress));
                Raise(nameof(DecisionSigningInProgress));
                Raise(nameof(InterventionSigningInProgress));
                Raise(nameof(AnswerSigningInProgress));
                Raise(nameof(ActSigningInProgress));
                Raise(nameof(InterventionActionLabel));
            }
        }
    }

    /// <summary>Whether the signing progress indicator should be shown.</summary>
    public bool SigningInProgress => SigningStatus.Length != 0;
    /// <summary>Progress belongs to the specific action that started it.</summary>
    public bool DecisionSigningInProgress => SigningInProgress && signingAction == SigningAction.Decision;
    /// <inheritdoc cref="DecisionSigningInProgress"/>
    public bool InterventionSigningInProgress => SigningInProgress && signingAction == SigningAction.Intervention;
    /// <inheritdoc cref="DecisionSigningInProgress"/>
    public bool AnswerSigningInProgress => SigningInProgress && signingAction == SigningAction.Answers;
    /// <inheritdoc cref="DecisionSigningInProgress"/>
    public bool ActSigningInProgress => SigningInProgress && signingAction == SigningAction.Act;

    private AsyncCommand SigningCommand(SigningAction action, Func<Task> execute, Func<bool> canExecute) => Command(async () =>
    {
        Busy = true;
        try
        {
            signingAction = action;
            SigningStatus = PreparingSignature;
            await execute().ConfigureAwait(true);
        }
        finally
        {
            SigningStatus = string.Empty;
            Busy = false;
        }
    }, canExecute);

    /// <summary>
    /// Prepares, shows, signs and sends one record under <paramref name="signing"/>, the review instance the person confirmed.
    /// <paramref name="review"/> checks the prepared record before presence, <paramref name="beforeSend"/> checks currentness after
    /// the signature, and <paramref name="keep"/> then durably keeps the original before it leaves. Each of those points is a step of
    /// the review: presence starts, a signature is accepted and an original is kept and sent only while the review is live. Dispatch
    /// is a step of its own after retention; a kept original that a revocation stops there is returned to <paramref name="withdraw"/>,
    /// since its signature never left the phone. The revoked review's reason replaces the outcome only when the revocation stopped a
    /// step. Once dispatch has passed, the signed request has left the phone: a later revocation stops nothing, and the runtime's
    /// answer (its receipt, its refusal, or a failure that leaves the outcome uncertain) is what the caller shows and keeps.
    /// </summary>
    private async Task<WriteOutcome> WriteWithSigningStatusAsync(RemoteSigningReview signing, RuntimeConnection connection, NewRecordRequest request,
        Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend, Func<RecordPrepared, bool>? keep = null,
        Action<RecordPrepared>? withdraw = null)
    {
        SigningStatus = PreparingSignature;
        if (!signing.Live) return WriteOutcome.Fail(StoppedProblem(signing, signed: false));
        Problem? cutProblem = null;
        bool asked = false;
        bool signed = false;
        int epoch = cutReviewEpoch;
        var awaitingReview = new TaskCompletionSource<(CutReviewContent Content, TaskCompletionSource<bool> Confirmation, TaskCompletionSource Handoff)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource? handoff = null;
        // Queue progress ahead of UI continuations so signing can proceed even when the dispatcher is idle.
        // Yield on completion as well so a fast write cannot clear the status before its queued phases run.
        // The review is bound to the signing flow so a presence key store can tie its native prompt to it.
        Task<WriteOutcome> written;
        using (RemoteSigningReview.Bind(signing))
        {
            written = Task.Run(() => connections.WriteSignedAsync(connection, request, prepared =>
            {
                // Preflight ends here: the prepared record reaches a live review, or nothing is signed.
                if (!signing.Check() || !review(prepared)) return Ends();
                if (prepared.CutRendering is not null)
                {
                    if (ReadableCutRendering(connection, prepared) is not { } content)
                    {
                        cutProblem = new("refused", "The complete approval cannot be displayed here. Continue in Workbench.", []);
                        return false;
                    }

                    var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    handoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    awaitingReview.SetResult((content, confirmation, handoff));
                    if (!confirmation.Task.GetAwaiter().GetResult() || !review(prepared)) return Ends();
                }
                // Starting native presence: the last step before the key store is asked to sign.
                return asked = signing.Step(() => Dispatcher.UIThread.Post(() => SigningStatus = "Waiting for your presence…", DispatcherPriority.Send));
            }, prepared =>
            {
                // Accepting the signature: the prompt can take a while, so the review is checked before the reads that follow it.
                signed = true;
                if (!signing.Check() || !beforeSend(prepared)) return Ends();
                // Retention: the original is kept only while the review is live.
                bool kept = keep is not null;
                if (kept && !signing.Step(() => keep!(prepared)))
                {
                    handoff?.TrySetResult();
                    return Ends();
                }
                // Dispatch: the last step before the SDK hands the signed request to the client, so a revocation during retention or
                // the reads still stops it, and an original kept for it is withdrawn as never sent.
                bool dispatch = signing.Step(() => Dispatcher.UIThread.Post(() => SigningStatus = "Submitting…", DispatcherPriority.Send));
                if (!dispatch && kept) withdraw?.Invoke(prepared);
                handoff?.TrySetResult();
                return dispatch;
            }));
        }
        _ = written.ContinueWith(_ => handoff?.TrySetResult(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (await Task.WhenAny(written, awaitingReview.Task).ConfigureAwait(true) == awaitingReview.Task)
        {
            (CutReviewContent content, TaskCompletionSource<bool> confirmation, TaskCompletionSource recordHandoff) = await awaitingReview.Task.ConfigureAwait(true);
            // Publishing the exact approval is a step of the review: a review revoked while the record was prepared shows nothing.
            if (epoch == cutReviewEpoch && Selected is { Current: true } estate && estate.Connection == connection &&
                signing.Step(() => signing.ShowExact(RemoteSigningReview.Digest(content.CanonicalText))))
            {
                cutReview = confirmation;
                cutReviewHandoff = recordHandoff;
                cutReviewSigning = signing;
                SigningStatus = string.Empty;
                CutReviewDestination =
                [
                    new("Estate", estate.Name),
                    new("Estate ID", connection.Estate, true),
                    new("Runtime fingerprint", RuntimeIdentityScheme.Fingerprint(connection.Identity), true),
                    new("Acting as", connection.PrincipalName ?? connection.Principal),
                    new("Account ID", connection.Principal, true),
                    new("Phone device", connection.Device, true),
                    new("Presence key", connection.PresenceDevice!, true),
                ];
                Raise(nameof(CutReviewDestination));
                CutReviewMaterials = content.Items;
                Raise(nameof(CutReviewMaterials));
                CutReviewText = content.CanonicalText;
            }
            else
            {
                RevokeSigningReview(signing, RemoteSigningReview.Closed);
                confirmation.TrySetResult(false);
            }
        }

        WriteOutcome outcome = await written.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
        // A revocation changes the outcome only when it stopped a step. After dispatch the record has left the phone, so a revocation
        // then stops nothing, and the runtime's answer stands.
        if (outcome.Written is null && signing.Stopped) return WriteOutcome.Fail(StoppedProblem(signing, signed, asked));
        return cutProblem is null ? outcome : WriteOutcome.Fail(cutProblem);

        // The attempt ends here, before dispatch. If the review was revoked by now, that is what stopped it; otherwise the attempt's
        // own reason stands.
        bool Ends()
        {
            signing.Check();
            return false;
        }
    }

    // What a revoked review leaves beside the action: closing an exact approval, leaving the review, or changing what was confirmed.
    private static Problem StoppedProblem(RemoteSigningReview signing, bool signed, bool asked = false) => signing.Revocation switch
    {
        RemoteSigningReview.Closed => new(CutReviewClosedCode, CutReviewClosedMessage, []),
        RemoteSigningReview.Changed => new(ReviewChangedCode, ReviewChangedMessage, []),
        _ => new(ReviewLeftCode, signed ? ReviewLeftAfterSignature : asked ? ReviewLeftDuringPresence : ReviewLeftBeforePresence, []),
    };
}
