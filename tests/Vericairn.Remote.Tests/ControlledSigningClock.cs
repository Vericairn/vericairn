// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote.Tests;

internal sealed class ControlledSigningClock(DateTimeOffset now) : TimeProvider
{
    private long elapsed;

    public override DateTimeOffset GetUtcNow() => now;
    public override long GetTimestamp() => elapsed;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan amount)
    {
        now += amount;
        elapsed += amount.Ticks;
    }

    public void AdjustWallClock(TimeSpan amount) => now += amount;
}
