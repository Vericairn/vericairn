// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text;

namespace Vericairn.Remote;

/// <summary>
/// From 0.9.5 (REMOTE-16): one exact review instance, the token a signing attempt is bound to. It is created when the person confirms
/// what is on screen and names the account, the subject and its revision, and digests of the exact material and inputs confirmed.
/// Any invalidation revokes it at once and for good: nothing restores a revoked token, and signing again needs a new review instance
/// the person confirms. Every step of the attempt (preflight, starting native presence, accepting the signature, retention and
/// dispatch) runs through <see cref="Step(Func{bool})"/>, which checks the token and runs the step inside one critical section. Revocation never
/// waits for a step: a step that a revocation overtakes is stopped or undone by the next one, and the dispatch step is the last
/// point at which a revocation still stops the signature from leaving the phone. A revocation changes an attempt's outcome only
/// when it stopped a step (<see cref="Stopped"/>); after dispatch the record has left the phone, and the runtime's answer stands.
/// </summary>
internal sealed class RemoteSigningReview
{
    /// <summary>The person closed an exact approval before confirming it: Back, Cancel or a drawer destination.</summary>
    internal const string Closed = "closed";

    /// <summary>The review left the screen in the foreground: background, route, account, hidden, detached or replaced.</summary>
    internal const string Left = "left";

    /// <summary>The confirmation was cleared or an input it named changed.</summary>
    internal const string Changed = "changed";

    /// <summary>The page on which an exact approval is shown.</summary>
    internal const string ExactSurface = "CutReview";

    private static readonly AsyncLocal<RemoteSigningReview?> current = new();
    private readonly Lock steps = new();
    private readonly Lock cancellationGate = new();
    private readonly Lock surfaceGate = new();
    private readonly List<Action> cancellations = [];
    private string? revocation;
    private bool cancelled;
    private int stopped;
    private string? surface;
    private string? origin;

    internal RemoteSigningReview(int kind, string account, string subject, string revision, string material, string inputs, string? surface)
    {
        Kind = kind;
        Account = account;
        Subject = subject;
        Revision = revision;
        Material = material;
        Inputs = inputs;
        this.surface = surface;
    }

    /// <summary>The signing action this review confirms.</summary>
    internal int Kind { get; }

    /// <summary>The connection, estate, principal and device keys the review was confirmed for.</summary>
    internal string Account { get; }

    /// <summary>The subject the review shows.</summary>
    internal string Subject { get; }

    /// <summary>The exact revision of that subject, or of every item in a batch.</summary>
    internal string Revision { get; }

    /// <summary>A digest of the exact material shown when the person confirmed it.</summary>
    internal string Material { get; }

    /// <summary>A digest of the inputs the person confirmed with it.</summary>
    internal string Inputs { get; }

    /// <summary>A digest of the exact approval rendering the person is shown or confirmed, when the record has one.</summary>
    internal string? ExactMaterial { get; private set; }

    /// <summary>Why the review was revoked, or null while it is live.</summary>
    internal string? Revocation => Volatile.Read(ref revocation);

    /// <summary>Whether the review is still live. A step must not rely on this alone; it runs through <see cref="Step(Func{bool})"/>.</summary>
    internal bool Live => Revocation is null;

    /// <summary>
    /// Whether the revocation stopped the attempt: a step found the review revoked and did nothing, or the revocation cancelled
    /// something a step had started, such as a native presence prompt. A revocation after the last step stopped nothing.
    /// </summary>
    internal bool Stopped => Volatile.Read(ref stopped) != 0;

    /// <summary>The page that presents the review now, or null before any page presented it.</summary>
    internal string? Surface
    {
        get
        {
            lock (surfaceGate) return surface;
        }
    }

    /// <summary>The review whose attempt runs on the calling flow, for a key store that starts a native prompt.</summary>
    internal static RemoteSigningReview? Current => current.Value;

    /// <summary>Binds <paramref name="review"/> to the flows started until the returned scope ends.</summary>
    internal static Scope Bind(RemoteSigningReview review)
    {
        RemoteSigningReview? previous = current.Value;
        current.Value = review;
        return new Scope(previous);
    }

    /// <summary>Revokes the review for good and cancels anything a step started. Returns false if it was already revoked.</summary>
    internal bool Revoke(string reason)
    {
        if (Interlocked.CompareExchange(ref revocation, reason, null) is not null) return false;
        Action[] cancel;
        lock (cancellationGate)
        {
            cancelled = true;
            cancel = [.. cancellations];
            cancellations.Clear();
        }
        // A started step that is still registered is one the revocation stops.
        if (cancel.Length > 0) Volatile.Write(ref stopped, 1);
        foreach (Action action in cancel) action();
        return true;
    }

    /// <summary>
    /// Runs one step of the attempt only while the review is live, inside the review's critical section. A step that finds the review
    /// revoked does nothing and records that the revocation stopped the attempt.
    /// </summary>
    internal bool Step(Func<bool> step)
    {
        lock (steps)
        {
            if (Live) return step();
            Volatile.Write(ref stopped, 1);
            return false;
        }
    }

    /// <summary>Checks the review as one step that does nothing else: false, recording the stop, once the review is revoked.</summary>
    internal bool Check() => Step(static () => true);

    /// <inheritdoc cref="Step(Func{bool})"/>
    internal bool Step(Action step) => Step(() =>
    {
        step();
        return true;
    });

    /// <summary>
    /// Starts something a revocation must cancel, such as a native presence prompt, as one step: <paramref name="start"/> runs only
    /// while the review is live, and <paramref name="cancel"/> runs once if the review is revoked afterwards, until the returned
    /// registration is disposed. Returns null, having started nothing, when the review is already revoked.
    /// </summary>
    internal IDisposable? Start(Action start, Action cancel)
    {
        lock (steps)
        {
            lock (cancellationGate)
            {
                if (!Live || cancelled)
                {
                    Volatile.Write(ref stopped, 1);
                    return null;
                }
                cancellations.Add(cancel);
            }
            var registration = new Registration(this, cancel);
            try
            {
                start();
            }
            catch
            {
                registration.Dispose();
                throw;
            }
            return registration;
        }
    }

    /// <summary>
    /// Whether the review is still presented once the view shows <paramref name="page"/>. A review that no page presented yet belongs
    /// to the first page that does; a review presented by another page has left the screen, and the caller revokes it.
    /// </summary>
    internal bool Presents(string? page)
    {
        // Never waits for a step: a page change revokes at once even while a step, such as retention, is running.
        lock (surfaceGate)
        {
            if (!Live) return false;
            if (page == surface) return true;
            if (surface is not null || page is null) return false;
            surface = page;
            return true;
        }
    }

    /// <summary>Within a step: the exact approval of the record being signed is shown on its own page.</summary>
    internal void ShowExact(string material)
    {
        lock (surfaceGate)
        {
            origin = surface;
            surface = ExactSurface;
            ExactMaterial = material;
        }
    }

    /// <summary>Within a step: the person confirmed the exact approval, and its originating page presents the review again.</summary>
    internal void ConfirmExact()
    {
        lock (surfaceGate) surface = origin;
    }

    /// <summary>A digest of labelled parts, so a change in any part, or in where one ends, changes it.</summary>
    internal static string Digest(params string?[] parts)
    {
        var text = new StringBuilder();
        foreach (string? part in parts)
            text.Append(part?.Length ?? -1).Append(':').Append(part).Append('\n');
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Restores the flow's previous review.</summary>
    internal readonly struct Scope(RemoteSigningReview? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }

    private sealed class Registration(RemoteSigningReview review, Action cancel) : IDisposable
    {
        public void Dispose()
        {
            lock (review.cancellationGate) review.cancellations.Remove(cancel);
        }
    }
}
