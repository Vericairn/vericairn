// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;

namespace Vericairn.Records.Estate;

/// <summary>The shared deadline and live evidence reads of one flow evaluation.</summary>
internal sealed class EvidenceConfirmation : IDisposable
{
    // Leave the rest of the client's 30-second goal-next deadline for loading, deriving, and rendering.
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(8);
    private readonly Dictionary<(Type Result, object Key), object> reads = [];
    private CancellationTokenSource? deadline;
    private long started;

    internal bool AllowsLiveReads { get; init; } = true;

    internal bool TryRead<T>(object key, Func<CancellationToken, T> read, out T value) where T : struct
    {
        var lookup = (typeof(T), key);
        if (reads.TryGetValue(lookup, out object? previous))
        {
            value = (T)previous;
            return true;
        }

        if (deadline is null)
        {
            started = Stopwatch.GetTimestamp();
            deadline = new CancellationTokenSource(Budget);
        }

        value = default;
        if (Expired) return false;
        try
        {
            T result = read(deadline.Token);
            if (Expired) return false;
            reads.Add(lookup, result);
            value = result;
            return true;
        }
        catch (OperationCanceledException) when (Expired)
        {
            return false;
        }
    }

    private bool Expired => deadline!.IsCancellationRequested || Stopwatch.GetElapsedTime(started) >= Budget;

    public void Dispose() => deadline?.Dispose();
}
