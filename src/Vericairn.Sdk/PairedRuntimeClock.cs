// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Sdk;

// A sample is private to a client of one pinned runtime and lasts only in memory.
internal sealed class PairedRuntimeClock(TimeProvider clock)
{
    private static readonly TimeSpan SampleLifetime = TimeSpan.FromMinutes(1);
    private Sample? latest;

    internal DateTimeOffset LocalNow => clock.GetUtcNow();

    internal DateTimeOffset Now => Volatile.Read(ref latest) is { } sample
        ? sample.At + clock.GetElapsedTime(sample.ReceivedTimestamp)
        : clock.GetUtcNow();

    // The wall clock advances while the phone's monotonic clock may stop during suspend.
    internal bool Current => Volatile.Read(ref latest) is { } sample
        && clock.GetElapsedTime(sample.ReceivedTimestamp) < SampleLifetime
        && clock.GetUtcNow() - sample.ReceivedAt < SampleLifetime;

    internal void Observe(DateTimeOffset at) => Volatile.Write(ref latest, new(at, clock.GetTimestamp(), clock.GetUtcNow()));

    private sealed record Sample(DateTimeOffset At, long ReceivedTimestamp, DateTimeOffset ReceivedAt);
}
