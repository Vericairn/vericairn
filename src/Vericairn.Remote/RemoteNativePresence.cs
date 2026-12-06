// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote;

/// <summary>
/// From 0.9.5 (REMOTE-16): ties a platform's native presence prompt to the signing review that asked for it. A presence key store
/// creates one on the signing thread, where it is asked to sign, then calls <see cref="TryStart"/> where the system prompt actually
/// starts (on Android, inside the start it queues to the main thread) and <see cref="TryComplete"/> where the system's authenticated
/// answer would complete the signature. Each runs its action only while that review is live, as one of the review's steps, and a
/// revocation after the start runs the cancellation given here once. Outside a signing review, such as pairing a presence key, both
/// run their action unconditionally.
/// </summary>
public sealed class RemoteNativePresence : IDisposable
{
    private readonly RemoteSigningReview? review;
    private readonly Action cancel;
    private IDisposable? registration;

    /// <summary>Binds a prompt to the signing review of the calling flow.</summary>
    /// <param name="cancel">Cancels the started prompt and releases the signing thread; it can run on any thread.</param>
    public RemoteNativePresence(Action cancel)
    {
        this.cancel = cancel ?? throw new ArgumentNullException(nameof(cancel));
        review = RemoteSigningReview.Current;
    }

    /// <summary>Why a prompt did not start or complete.</summary>
    public static string StoppedMessage => "Remote left this review before your presence was confirmed. Nothing was signed or sent.";

    /// <summary>Starts the prompt only while its review is live; false, having started nothing, once the review is revoked.</summary>
    public bool TryStart(Action start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (review is null)
        {
            start();
            return true;
        }

        IDisposable? started = review.Start(start, cancel);
        if (started is null) return false;
        Interlocked.Exchange(ref registration, started)?.Dispose();
        return true;
    }

    /// <summary>Completes the signature only while its review is live; false, having computed nothing, once it is revoked.</summary>
    public bool TryComplete(Action complete)
    {
        ArgumentNullException.ThrowIfNull(complete);
        if (review is not null) return review.Step(complete);
        complete();
        return true;
    }

    /// <summary>Stops listening for revocation once the prompt has ended.</summary>
    public void Dispose() => Interlocked.Exchange(ref registration, null)?.Dispose();
}
