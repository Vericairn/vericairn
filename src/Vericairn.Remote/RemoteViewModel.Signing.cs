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
    private enum SigningAction { Decision, Intervention, Answers, Act }
    private sealed record CutReviewContent(string CanonicalText, IReadOnlyList<RemoteReviewMaterial> Items);
    private SigningAction signingAction;
    private string signingStatus = string.Empty;
    private string cutReviewText = string.Empty;
    private TaskCompletionSource<bool>? cutReview;
    private int cutReviewEpoch;
    private int presentationEpoch;
    private int signingPresentation;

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
        ConfirmCutReviewCommand = Command(() => EndCutReview(true), () => HasCutReview);
        CancelCutReviewCommand = Command(() => EndCutReview(false), () => HasCutReview);
    }

    internal void CancelCutReview()
    {
        cutReviewEpoch++;
        _ = EndCutReview(false);
    }

    /// <summary>
    /// Discards a presence signature in flight: the review that started it is no longer the one on screen in the foreground, because
    /// the operating system moved Remote to the background, the view stopped showing this model, the account changed or another
    /// route replaced the review. No presence prompt starts afterwards, and a signature that completes is never kept or sent. Safe
    /// to call from any thread.
    /// </summary>
    internal void LeaveSigningReview() => Interlocked.Increment(ref presentationEpoch);

    /// <summary>
    /// The operating system moved Remote to the background. The app's own native presence prompt over Remote is not a background
    /// transition and never calls this.
    /// </summary>
    internal void ObserveAppBackground() => LeaveSigningReview();

    private bool SigningReviewPresented() => Volatile.Read(ref presentationEpoch) == Volatile.Read(ref signingPresentation);

    private Task EndCutReview(bool confirmed)
    {
        TaskCompletionSource<bool>? pending = cutReview;
        cutReview = null;
        CutReviewText = string.Empty;
        CutReviewDestination = [];
        Raise(nameof(CutReviewDestination));
        CutReviewMaterials = [];
        Raise(nameof(CutReviewMaterials));
        // Confirmation restored the origin screen above. The signature belongs to that screen from here.
        if (confirmed && pending is not null) Volatile.Write(ref signingPresentation, Volatile.Read(ref presentationEpoch));
        pending?.TrySetResult(confirmed);
        return Task.CompletedTask;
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
    /// Prepares, shows, signs and sends one record. <paramref name="beforeSend"/> checks currentness after the signature, and
    /// <paramref name="keep"/> then durably keeps the original before it leaves. Presence starts and a signature is kept and sent only
    /// while the review that started it is still the one on screen in the foreground.
    /// </summary>
    private async Task<WriteOutcome> WriteWithSigningStatusAsync(RuntimeConnection connection, NewRecordRequest request,
        Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend, Func<RecordPrepared, bool>? keep = null)
    {
        SigningStatus = PreparingSignature;
        Volatile.Write(ref signingPresentation, Volatile.Read(ref presentationEpoch));
        Problem? cutProblem = null;
        Problem? leftProblem = null;
        int epoch = cutReviewEpoch;
        var awaitingReview = new TaskCompletionSource<(CutReviewContent Content, TaskCompletionSource<bool> Confirmation)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        // Queue progress ahead of UI continuations so signing can proceed even when the dispatcher is idle.
        // Yield on completion as well so a fast write cannot clear the status before its queued phases run.
        Task<WriteOutcome> signing = Task.Run(() => connections.WriteSignedAsync(connection, request, prepared =>
        {
            if (!review(prepared)) return false;
            if (prepared.CutRendering is not null)
            {
                if (ReadableCutRendering(connection, prepared) is not { } content)
                {
                    cutProblem = new("refused", "The complete approval cannot be displayed here. Continue in Workbench.", []);
                    return false;
                }

                var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                awaitingReview.SetResult((content, confirmation));
                if (!confirmation.Task.GetAwaiter().GetResult())
                {
                    cutProblem = new(CutReviewClosedCode, CutReviewClosedMessage, []);
                    return false;
                }
                if (!review(prepared)) return false;
            }
            if (!SigningReviewPresented())
            {
                leftProblem = new(ReviewLeftCode, ReviewLeftBeforePresence, []);
                return false;
            }
            Dispatcher.UIThread.Post(() => SigningStatus = "Waiting for your presence…", DispatcherPriority.Send);
            return true;
        }, prepared =>
        {
            // The presence prompt can take a while, and the currentness checks after it read the runtime. Check the screen before
            // them and again immediately before the original is kept and can leave.
            if (!SigningReviewPresented()) return DiscardSignature();
            bool current = beforeSend(prepared);
            if (!SigningReviewPresented()) return DiscardSignature();
            if (!current || keep is not null && !keep(prepared)) return false;
            Dispatcher.UIThread.Post(() => SigningStatus = "Submitting…", DispatcherPriority.Send);
            return true;
        }));
        if (await Task.WhenAny(signing, awaitingReview.Task).ConfigureAwait(true) == awaitingReview.Task)
        {
            (CutReviewContent content, TaskCompletionSource<bool> confirmation) = await awaitingReview.Task.ConfigureAwait(true);
            if (epoch == cutReviewEpoch && Selected is { Current: true } estate && estate.Connection == connection)
            {
                cutReview = confirmation;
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
            else confirmation.TrySetResult(false);
        }

        WriteOutcome outcome = await signing.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
        if (leftProblem is not null && outcome.Written is null) return WriteOutcome.Fail(leftProblem);
        return cutProblem is null ? outcome : WriteOutcome.Fail(cutProblem);

        bool DiscardSignature()
        {
            leftProblem = new(ReviewLeftCode, ReviewLeftAfterSignature, []);
            return false;
        }
    }
}
