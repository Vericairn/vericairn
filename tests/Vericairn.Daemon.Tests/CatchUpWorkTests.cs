// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections;
using Vericairn.Protocol;
using Xunit;

namespace Vericairn.Daemon.Tests;

public sealed class CatchUpWorkTests
{
    [Fact]
    public void QuietHoursCheckOnlyReadyLanesAndBoundTheWorkWhenThoseLanesOpen()
    {
        var device = new RemoteEventDelivery(device: "returning");
        var categories = new CountedBreakthroughCategories();
        var midnight = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);
        var open = midnight.AddHours(8);
        var profile = CommunicationResolution.Resolve("person", null, []) with
        {
            QuietHours = new("UTC", [new(["mon"], "00:00", "08:00")], categories),
        };
        EventEnvelope[] history = Enumerable.Range(0, 10_000).Select(n =>
        {
            string key = "old-" + n;
            return new EventEnvelope(EventVocabulary.Format, key, "cursor", "attention", "raised", "2026-11-22T23:00:00Z",
                new("notice", key), [], "person", n % 2 == 0 ? "information" : "failed-check") { Occurrence = key };
        }).ToArray();

        Assert.Empty(device.Advance(history, profile, midnight, _ => true, history.Length));
        categories.Checks = 0;
        Assert.Empty(device.Advance([], profile, midnight.AddMinutes(1), _ => true));
        Assert.InRange(categories.Checks, 1, 16);
        Assert.True(device.Holding);
        Assert.Equal(open, device.NextDelivery);

        int inspected = 0;
        var first = device.Advance([], profile, open, _ => { inspected++; return true; });
        Assert.Equal(history.Where(item => item.Category == "failed-check").Take(12), first);
        Assert.InRange(inspected, 1, 1_024);
        Assert.True(device.Holding);
        Assert.Equal(open, device.NextDelivery);

        int passes = 1;
        while (device.Holding)
        {
            Assert.InRange(passes++, 1, history.Length / 1_024 + 1);
            inspected = 0;
            Assert.Empty(device.Advance([], profile, open, _ => { inspected++; return true; }));
            Assert.InRange(inspected, 1, 1_024);
        }
        Assert.Equal(5_000 - 12, device.Summary?.CatchUp?["failed-check"]);
        Assert.Equal(5_000, device.Summary?.CatchUp?["information"]);
    }

    private sealed class CountedBreakthroughCategories : IReadOnlyList<string>
    {
        public int Checks { get; set; }
        public int Count => 1;
        public string this[int index] => index == 0 ? "incident" : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<string> GetEnumerator()
        {
            Checks++;
            yield return this[0];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
