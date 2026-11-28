// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Sdk;

// A sample is private to a client of one pinned runtime and lasts only in memory.
internal sealed class PairedRuntimeClock(TimeProvider clock)
{
    private static readonly TimeSpan SampleLifetime = TimeSpan.FromMinutes(1);
    private Sample? latest;

    internal DateTimeOffset Now => Volatile.Read(ref latest) is { } sample
        ? sample.At + clock.GetElapsedTime(sample.Received)
        : clock.GetUtcNow();

    internal bool Current => Volatile.Read(ref latest) is { } sample && clock.GetElapsedTime(sample.Received) < SampleLifetime;

    internal void Observe(DateTimeOffset at) => Volatile.Write(ref latest, new(at, clock.GetTimestamp()));

    private sealed record Sample(DateTimeOffset At, long Received);
}
