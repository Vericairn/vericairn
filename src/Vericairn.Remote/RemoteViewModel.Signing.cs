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
    private enum SigningAction { Decision, Intervention, Answers, Act }
    private SigningAction signingAction;
    private string signingStatus = string.Empty;
    private string cutReviewText = string.Empty;
    private TaskCompletionSource<bool>? cutReview;
    private int cutReviewEpoch;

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

    private Task EndCutReview(bool confirmed)
    {
        TaskCompletionSource<bool>? pending = cutReview;
        cutReview = null;
        CutReviewText = string.Empty;
        CutReviewDestination = [];
        Raise(nameof(CutReviewDestination));
        pending?.TrySetResult(confirmed);
        return Task.CompletedTask;
    }

    private static string? ReadableCutRendering(RuntimeConnection connection, RecordPrepared prepared)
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
        return Encoding.UTF8.GetByteCount(text) <= CutReviewByteLimit ? text : null;
    }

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

    private async Task<WriteOutcome> WriteWithSigningStatusAsync(RuntimeConnection connection, NewRecordRequest request,
        Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend)
    {
        SigningStatus = PreparingSignature;
        Problem? cutProblem = null;
        int epoch = cutReviewEpoch;
        var awaitingReview = new TaskCompletionSource<(string Text, TaskCompletionSource<bool> Confirmation)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        // Queue progress ahead of UI continuations so signing can proceed even when the dispatcher is idle.
        // Yield on completion as well so a fast write cannot clear the status before its queued phases run.
        Task<WriteOutcome> signing = Task.Run(() => connections.WriteSignedAsync(connection, request, prepared =>
        {
            if (!review(prepared)) return false;
            if (prepared.CutRendering is not null)
            {
                if (ReadableCutRendering(connection, prepared) is not string text)
                {
                    cutProblem = new("refused", "The complete approval cannot be displayed here. Continue in Workbench.", []);
                    return false;
                }

                var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                awaitingReview.SetResult((text, confirmation));
                if (!confirmation.Task.GetAwaiter().GetResult() || !review(prepared)) return false;
            }
            Dispatcher.UIThread.Post(() => SigningStatus = "Waiting for your presence…", DispatcherPriority.Send);
            return true;
        }, prepared =>
        {
            if (!beforeSend(prepared)) return false;
            Dispatcher.UIThread.Post(() => SigningStatus = "Submitting…", DispatcherPriority.Send);
            return true;
        }));
        if (await Task.WhenAny(signing, awaitingReview.Task).ConfigureAwait(true) == awaitingReview.Task)
        {
            (string text, TaskCompletionSource<bool> confirmation) = await awaitingReview.Task.ConfigureAwait(true);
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
                CutReviewText = text;
            }
            else confirmation.TrySetResult(false);
        }

        WriteOutcome outcome = await signing.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
        return cutProblem is null ? outcome : WriteOutcome.Fail(cutProblem);
    }
}
