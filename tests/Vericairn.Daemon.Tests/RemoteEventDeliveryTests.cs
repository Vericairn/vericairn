// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Daemon.Tests;

public sealed class RemoteEventDeliveryTests
{
    private static readonly DateTimeOffset Midnight = new(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void QuietHoursReleaseHeldSubjectsTogetherAndLetIncidentsAndScheduledRemindersThrough()
    {
        var delivery = new RemoteEventDelivery();
        var profile = Profile() with { QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")]) };
        EventEnvelope incident = Event("incident", "incident");
        EventEnvelope reminder = Event("reminder", "information", kind: "due");
        EventEnvelope first = Event("first", "information", "one");
        EventEnvelope newer = Event("newer", "information", "one");
        EventEnvelope other = Event("other", "information", "two");
        EventEnvelope privateElsewhere = Event("another-account", "incident") with { To = "another-person" };

        Assert.Equal([incident, reminder], delivery.Advance([first, other, privateElsewhere, incident, reminder], profile, Midnight, _ => true));
        Assert.True(delivery.Holding);
        Assert.Equal(Midnight.AddHours(1), delivery.NextDelivery);
        Assert.Empty(delivery.Advance([newer], profile, Midnight.AddMinutes(1), _ => true));
        Assert.Equal([newer, other], delivery.Advance([], profile, Midnight.AddHours(1), _ => true));
        Assert.False(delivery.Holding);
        Assert.Null(delivery.NextDelivery);
    }

    [Theory]
    [InlineData("incident", false)]
    [InlineData("failed-check", true)]
    public void BreakthroughReachesThePersonBeforeLaterInformationOnTheSameSubject(string category, bool custom)
    {
        var delivery = new RemoteEventDelivery();
        var profile = Profile() with
        {
            QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")], custom ? [category] : null),
        };
        EventEnvelope breakthrough = Event("breakthrough", category, "shared");
        EventEnvelope information = Event("information", "information", "shared");

        Assert.Equal([breakthrough], delivery.Advance([breakthrough, information], profile, Midnight, _ => true));
        Assert.Equal([information], delivery.Advance([], profile, Midnight.AddHours(1), _ => true));
    }

    [Fact]
    public void DeliveredInformationDoesNotSuppressAnIncidentThirtySecondsLater()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope information = Event("information", "information", "shared");
        EventEnvelope incident = Event("incident", "incident", "shared");

        Assert.Equal([information], delivery.Advance([information], profile, Midnight, _ => true));
        Assert.Equal([incident], delivery.Advance([incident], profile, Midnight.AddSeconds(30), _ => true));
    }

    [Fact]
    public void CoalescesAcrossPassesCapsAsksAndRechecksAccess()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] asks = Enumerable.Range(1, 5).Select(value => Event("ask-" + value, "decision-needed", kind: "ask")).ToArray();
        EventEnvelope noAccess = Event("private", "incident");
        Assert.Equal(asks.Take(3), delivery.Advance([.. asks, noAccess], profile, Midnight, e => e != noAccess));
        Assert.True(delivery.Holding);
        Assert.Equal(Midnight.AddSeconds(1), delivery.NextDelivery);
        Assert.Equal(asks.Skip(3), delivery.Advance([], profile, Midnight.AddSeconds(1), _ => true));

        EventEnvelope update = asks[0] with { Key = "revised" };
        Assert.Empty(delivery.Advance([asks[0] with { Key = "intermediate" }], profile, Midnight.AddSeconds(10), _ => true));
        Assert.Empty(delivery.Advance([update], profile, Midnight.AddSeconds(119), _ => true));
        Assert.Equal(Midnight.AddSeconds(120), delivery.NextDelivery);
        Assert.Equal([update], delivery.Advance([], profile, Midnight.AddSeconds(120), _ => true));
        Assert.Empty(delivery.Advance([], profile, Midnight.AddSeconds(121), _ => true));

        var quiet = profile with { QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")], Breakthrough: []) };
        Assert.Empty(delivery.Advance([noAccess], quiet, Midnight.AddMinutes(10), _ => true));
        Assert.Empty(delivery.Advance([], quiet, Midnight.AddHours(1), _ => false));
        Assert.False(delivery.Holding);
    }

    [Fact]
    public void ClearsHeldNotificationsAndHonorsOptionalProgressPreferences()
    {
        var delivery = new RemoteEventDelivery();
        var profile = CommunicationResolution.Resolve("person", null, [new("person", new(Progress: "none"))])
            with { QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")]) };
        EventEnvelope progress = Event("progress", "information", kind: "run");
        EventEnvelope ordinary = Event("ordinary", "information");
        EventEnvelope required = Event("blocked", "blocked", kind: "run");
        Assert.Empty(delivery.Advance([progress, ordinary, required], profile, Midnight, _ => true));
        Assert.Equal([required], delivery.Advance([ordinary with { Change = "acknowledged" }], profile, Midnight.AddHours(1), _ => true));
    }

    [Fact]
    public void UnavailableSettingsStillDeliverBreakthroughsAndKeepOrdinaryNoticesUntilRecovery()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope incident = Event("incident", "incident", "shared");
        EventEnvelope ordinary = Event("ordinary", "information", "shared");

        Assert.Equal([incident], delivery.Advance([ordinary, incident], profile with { Unavailable = "unavailable" }, Midnight, _ => true));
        Assert.True(delivery.Holding);
        Assert.Equal([ordinary], delivery.Advance([], profile, Midnight.AddSeconds(1), _ => true));
    }

    [Fact]
    public void ARecipientSharesTheRollingBudgetAcrossStreamsAndStillGetsCustomBreakthroughs()
    {
        var rate = new RemoteNoticeRate();
        var first = new RemoteEventDelivery(rate);
        var second = new RemoteEventDelivery(rate);
        var profile = Profile() with { QuietHours = new("UTC", [new(["tue"], "00:00", "01:00")], ["incident", "blocked"]) };
        EventEnvelope[] flood = Enumerable.Range(0, 600).Select(n => Event("ordinary-" + n, "failed-check")).ToArray();
        EventEnvelope breakthrough = Event("breakthrough", "blocked");

        Assert.Equal(flood.Take(RemoteNoticeRate.NoticesPerWindow), first.Advance(flood, profile, Midnight, _ => true));
        Assert.Equal([breakthrough, flood[0]], second.Advance([flood[0], flood[^1], breakthrough], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal([flood[^1]], second.Advance([], profile, Midnight.AddMinutes(2), _ => true));

        EventEnvelope update = flood[^1] with { Key = "latest" };
        Assert.Empty(first.Advance([update], profile, Midnight.AddMinutes(2).AddSeconds(1), e => e == update));
        Assert.Equal([update], first.Advance([], profile, Midnight.AddMinutes(4), _ => true));
    }

    [Fact]
    public void AFullQueueOfNewSubjectsKeepsTheLatestStateOfAnAlreadyDeliveredSubject()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope first = Event("first", "failed-check");
        Assert.Equal([first], delivery.Advance([first], profile, Midnight, _ => true));

        EventEnvelope[] flood = Enumerable.Range(0, 600).Select(n => Event("ordinary-" + n, "failed-check")).ToArray();
        EventEnvelope latest = first with { Key = "latest", Change = "changed" };
        Assert.DoesNotContain(latest, delivery.Advance([.. flood, latest], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal([latest], delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true));
    }

    [Fact]
    public void DueOccurrencesHaveTheirOwnKeysAndUseTheOrdinaryDeliveryBudget()
    {
        var delivery = new RemoteEventDelivery();
        var profile = Profile() with { QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")]) };
        EventEnvelope booked = Event("reminder-advance", "information", "window", kind: "due");
        EventEnvelope opening = Event("reminder-start", "information", "window", kind: "due");
        EventEnvelope information = Event("information", "information", "window");

        Assert.Equal([booked, opening], delivery.Advance([booked, information, opening], profile, Midnight, _ => true));
        EventEnvelope[] burst = Enumerable.Range(0, RemoteNoticeRate.NoticesPerWindow)
            .Select(n => Event("another-due-" + n, "information", "another-window", kind: "due")).ToArray();
        EventEnvelope incident = Event("incident", "incident", "window");
        Assert.Equal([incident, .. burst.Take(burst.Length - 2)],
            delivery.Advance([.. burst, incident], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal(burst.TakeLast(2), delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.Equal([information], delivery.Advance([], profile, Midnight.AddHours(1), _ => true));
    }

    private static CommunicationProfile Profile() => CommunicationResolution.Resolve("person", null, []);

    private static EventEnvelope Event(string key, string category, string? subject = null, string kind = "attention") =>
        new(EventVocabulary.Format, key, "cursor", kind, "raised", "2026-11-23T00:00:00Z", new("subject", subject ?? key), [], "person", category);
}
