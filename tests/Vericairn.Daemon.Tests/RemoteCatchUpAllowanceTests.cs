// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Xunit;

namespace Vericairn.Daemon.Tests;

public sealed class RemoteCatchUpAllowanceTests
{
    private static readonly DateTimeOffset Opened = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly CommunicationProfile Profile = CommunicationResolution.Resolve("person", null, []);

    [Theory]
    [InlineData("failed-check", 12, false)]
    [InlineData("information", 12, false)]
    [InlineData("incident", 60, true)]
    public void AReturnAfterOneThousandNoticesSpendsOnlyTheDevicesAllowance(string category, int allowance, bool breakthrough)
    {
        EventEnvelope[] history = Enumerable.Range(0, 1_000).Select(n => Notice(n, category)).ToArray();
        var device = new RemoteEventDelivery(device: "returning");
        var sent = new List<EventEnvelope>();
        var summaries = new List<RemoteNotificationBacklog>();

        for (int second = 0; second < 5; second++)
        {
            sent.AddRange(device.Advance(second == 0 ? history : [], Profile, Opened.AddSeconds(second),
                _ => true, catchUpCount: second == 0 ? history.Length : 0));
            if (device.Summary is { } summary) summaries.Add(summary);
        }

        Assert.Equal(history.Take(allowance), sent);
        RemoteNotificationBacklog overflow = Assert.Single(summaries);
        Assert.Equal(breakthrough ? 0 : history.Length - allowance, overflow.Ordinary);
        Assert.Equal(breakthrough ? history.Length - allowance : 0, overflow.Breakthrough);
        Assert.Equal(history.Length - allowance, overflow.CatchUp?[category]);
        Assert.False(device.Holding);
        Assert.Empty(device.Advance([], Profile, Opened.AddMinutes(2), _ => true));
    }

    [Fact]
    public void SixHundredOpenAsksLeaveOneCatchUpSlotForAnotherNotice()
    {
        EventEnvelope[] asks = Enumerable.Range(0, 600).Select(n => Notice(n, "decision-needed", "ask")).ToArray();
        EventEnvelope failure = Notice(600, "failed-check");
        EventEnvelope[] history = [.. asks, failure];
        var device = new RemoteEventDelivery(device: "returning");
        var sent = new List<EventEnvelope>();
        var summaries = new List<RemoteNotificationBacklog>();

        for (int second = 0; second < 5; second++)
        {
            IReadOnlyList<EventEnvelope> pass = device.Advance(second == 0 ? history : [], Profile, Opened.AddSeconds(second),
                _ => true, catchUpCount: second == 0 ? history.Length : 0);
            Assert.InRange(pass.Count(item => item.Kind == "ask"), 0, 3);
            sent.AddRange(pass);
            if (device.Summary is { } summary) summaries.Add(summary);
        }

        Assert.Equal(11, sent.Count(item => item.Kind == "ask"));
        Assert.Contains(failure, sent);
        RemoteNotificationBacklog overflow = Assert.Single(summaries);
        Assert.Equal(589, overflow.Ordinary);
        Assert.Equal(589, overflow.CatchUp?["decision-needed"]);
        Assert.False(device.Holding);
    }

    [Fact]
    public void CatchUpAsksLeaveAReservedSlotForALaterRead()
    {
        EventEnvelope[] asks = Enumerable.Range(0, 12).Select(n => Notice(n, "decision-needed", "ask")).ToArray();
        var device = new RemoteEventDelivery(device: "returning");
        var sent = new List<EventEnvelope>();
        for (int second = 0; second < 4; second++)
        {
            sent.AddRange(device.Advance(second == 0 ? asks : [], Profile, Opened.AddSeconds(second),
                _ => true, catchUpCount: second == 0 ? asks.Length : 0));
        }

        RemoteNotificationBacklog? overflow = device.Summary;
        Assert.False(device.Holding);

        EventEnvelope failure = Notice(12, "failed-check");
        Assert.Equal(failure, Assert.Single(device.Advance([failure], Profile, Opened.AddSeconds(4), _ => true, catchUpCount: 1)));
        Assert.Null(device.Summary);
        Assert.Equal(asks.Take(11), sent);
        Assert.Equal(1, overflow?.CatchUp?["decision-needed"]);
    }

    private static EventEnvelope Notice(int n, string category, string kind = "attention")
    {
        string key = "notice-" + n;
        return new(EventVocabulary.Format, key, "cursor", kind, "raised", "2026-11-23T11:00:00Z",
            new(kind == "ask" ? "ask" : "notice", key), [], "person", category) { Occurrence = key };
    }
}
