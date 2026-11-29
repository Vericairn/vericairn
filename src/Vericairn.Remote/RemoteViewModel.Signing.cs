// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Threading;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const string PreparingSignature = "Preparing…";
    private string signingStatus = string.Empty;

    /// <summary>The current stage of a signed submission, or empty when none is in flight.</summary>
    public string SigningStatus
    {
        get => signingStatus;
        private set
        {
            if (Set(ref signingStatus, value)) Raise(nameof(SigningInProgress));
        }
    }

    /// <summary>Whether the signing progress indicator should be shown.</summary>
    public bool SigningInProgress => SigningStatus.Length != 0;

    private AsyncCommand SigningCommand(Func<Task> execute, Func<bool> canExecute) => Command(async () =>
    {
        Busy = true;
        try
        {
            SigningStatus = PreparingSignature;
            await execute().ConfigureAwait(true);
        }
        finally
        {
            SigningStatus = string.Empty;
            Busy = false;
        }
    }, canExecute);

    private Task<WriteOutcome> WriteWithSigningStatusAsync(RuntimeConnection connection, NewRecordRequest request,
        Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend)
    {
        SigningStatus = PreparingSignature;
        // The signing callbacks run off the UI thread. Publish the phase before opening the native prompt or proceeding to submission.
        return Task.Run(() => connections.WriteSignedAsync(connection, request, prepared =>
        {
            if (!review(prepared)) return false;
            Dispatcher.UIThread.Invoke(() => SigningStatus = "Waiting for your presence…");
            return true;
        }, prepared =>
        {
            if (!beforeSend(prepared)) return false;
            Dispatcher.UIThread.Invoke(() => SigningStatus = "Submitting…");
            return true;
        }));
    }
}
