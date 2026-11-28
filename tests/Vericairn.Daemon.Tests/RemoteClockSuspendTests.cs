// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RemoteClockSuspendTests
{
    public static TheoryData<int, int> Suspensions { get; } = new()
    {
        { 6, 0 },
        { 6, 5 },
        { 6, -5 },
        { 60, 0 },
        { 60, 5 },
        { 60, -5 },
    };

    [Theory]
    [MemberData(nameof(Suspensions))]
    public void AClockSampleExpiresWhenThePhoneSleeps(int sleepMinutes, int skewMinutes)
    {
        var runtime = new ManualTime(new DateTimeOffset(2026, 11, 28, 21, 10, 46, TimeSpan.Zero));
        var phone = new PhoneClock(runtime, TimeSpan.FromMinutes(skewMinutes));
        var clock = new PairedRuntimeClock(phone);

        clock.Observe(runtime.GetUtcNow());
        runtime.Advance(TimeSpan.FromSeconds(10));
        phone.AwakeTime += TimeSpan.FromSeconds(10);
        Assert.True(clock.Current);
        Assert.Equal(runtime.GetUtcNow(), clock.Now);

        runtime.Advance(TimeSpan.FromMinutes(sleepMinutes));

        Assert.False(clock.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClockSampleExpiresAfterOneMinuteOnEitherClock(bool monotonicOnly)
    {
        var runtime = new ManualTime(new DateTimeOffset(2026, 11, 28, 21, 10, 46, TimeSpan.Zero));
        var phone = new PhoneClock(runtime, TimeSpan.Zero);
        var clock = new PairedRuntimeClock(phone);
        clock.Observe(runtime.GetUtcNow());

        Advance(TimeSpan.FromSeconds(59));
        Assert.True(clock.Current);

        Advance(TimeSpan.FromSeconds(1));
        Assert.False(clock.Current);

        void Advance(TimeSpan elapsed)
        {
            if (monotonicOnly)
                phone.AwakeTime += elapsed;
            else
                runtime.Advance(elapsed);
        }
    }

    [Theory]
    [MemberData(nameof(Suspensions))]
    public async Task TheFirstSignedRequestAfterSleepSucceeds(int sleepMinutes, int skewMinutes)
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync();
        var connection = harness.Pair(harness.Estate.BuilderId);
        var phone = new PhoneClock(harness.Time, TimeSpan.FromMinutes(skewMinutes));
        using VericairnClient client = VericairnClient.LocalNetwork(connection, harness.Signer(connection), timeout: null, clock: phone, useRuntimeTime: true);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Equal(harness.Estate.Estate.Id, (await client.HealthAsync(token)).Estate);

        harness.Time.Advance(TimeSpan.FromMinutes(sleepMinutes));

        Assert.False((await client.StatusAsync(token)).HasErrors);
    }

    private sealed class PhoneClock(TimeProvider runtime, TimeSpan skew) : TimeProvider
    {
        public TimeSpan AwakeTime { get; set; }

        public override DateTimeOffset GetUtcNow() => runtime.GetUtcNow() + skew;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => AwakeTime.Ticks;
    }
}
