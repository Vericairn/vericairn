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
        var first = new RemoteEventDelivery(rate, "phone");
        var second = new RemoteEventDelivery(rate, "tablet");
        var profile = Profile() with { QuietHours = new("UTC", [new(["tue"], "00:00", "01:00")], ["incident", "blocked"]) };
        EventEnvelope[] flood = Enumerable.Range(0, 600).Select(n => Event("ordinary-" + n, "failed-check")).ToArray();
        EventEnvelope breakthrough = Event("breakthrough", "blocked");

        Assert.Equal(flood.Take(RemoteNoticeRate.NoticesPerWindow), first.Advance(flood, profile, Midnight, _ => true));
        Assert.Equal([breakthrough], second.Advance([flood[0], flood[^1], breakthrough], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal([flood[0], flood[^1]], second.Advance([], profile, Midnight.AddMinutes(2), _ => true));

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
    public void TwentyBreakthroughChangesDeliverTheFirstAndThenTheLatest()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] updates = Enumerable.Range(0, 20)
            .Select(n => Event("incident-" + n, "incident", "same-incident")).ToArray();

        Assert.Equal([updates[0]], delivery.Advance([updates[0]], profile, Midnight, _ => true));
        for (int i = 1; i < updates.Length; i++)
            Assert.Empty(delivery.Advance([updates[i]], profile, Midnight.AddSeconds(i), _ => true));

        Assert.Equal(Midnight.AddMinutes(2), delivery.NextDelivery);
        Assert.Equal([updates[^1]], delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.Empty(delivery.Advance([], profile, Midnight.AddMinutes(2).AddSeconds(1), _ => true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SixHundredBreakthroughSubjectsShareABoundAcrossDevices(bool allCategories)
    {
        var rate = new RemoteNoticeRate();
        var phone = new RemoteEventDelivery(rate, "phone");
        var tablet = new RemoteEventDelivery(rate, "tablet");
        CommunicationProfile profile = allCategories
            ? Profile() with { QuietHours = new("UTC", [], EventVocabulary.Categories) }
            : Profile();
        EventEnvelope[] flood = Enumerable.Range(0, 600)
            .Select(n => Event("subject-" + n, allCategories ? EventVocabulary.Categories[n % EventVocabulary.Categories.Length] : "incident"))
            .ToArray();

        const int breakthroughAllowance = 60;
        Assert.Equal(flood.Take(breakthroughAllowance), phone.Advance(flood, profile, Midnight, _ => true));
        Assert.True(phone.Holding);
        Assert.Equal(Midnight.AddMinutes(2), phone.NextDelivery);
        Assert.Equal(new RemoteNotificationBacklog(0, 512), phone.Summary);
        Assert.Empty(phone.Advance([], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Null(phone.Summary);
        Assert.Empty(tablet.Advance([flood[0], flood[^1]], profile, Midnight.AddSeconds(1), _ => true));
        if (!allCategories)
        {
            EventEnvelope ordinary = Event("ordinary", "information");
            Assert.Equal([ordinary], tablet.Advance([ordinary], profile, Midnight.AddSeconds(2), _ => true));
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(600)]
    public void DecisionsAndFailuresOvertakeInformationWhenTheOrdinaryAllowanceRenews(int count)
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] flood = Enumerable.Range(0, count).Select(n => Event("information-" + n, "information")).ToArray();
        EventEnvelope ask = Event("ask", "decision-needed", kind: "ask");
        EventEnvelope failure = Event("failure", "failed-check");
        EventEnvelope hidden = Event("unreadable", "decision-needed", kind: "ask");

        Assert.Equal(flood.Take(12), delivery.Advance(flood, profile, Midnight, _ => true));
        Assert.Empty(delivery.Advance([failure, hidden, ask], profile, Midnight.AddSeconds(5), e => e != hidden));

        IReadOnlyList<EventEnvelope> next = delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true);
        Assert.Equal([ask, failure], next.Take(2));
        Assert.Equal(flood.Skip(12).Take(10), next.Skip(2));
    }

    [Fact]
    public void OrdinaryBacklogSummarizesOnceAndCountsOnlyReadableWaitingNotices()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] flood = Enumerable.Range(0, 30).Select(n => Event("information-" + n, "information")).ToArray();
        EventEnvelope hidden = Event("unreadable", "decision-needed", kind: "ask");

        Assert.Equal(flood.Take(12), delivery.Advance([.. flood, hidden], profile, Midnight, e => e != hidden));
        Assert.Equal(new RemoteNotificationBacklog(18, 0), delivery.Summary);
        Assert.Empty(delivery.Advance([], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Null(delivery.Summary);
        Assert.Equal(flood.Skip(12).Take(12), delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.Equal(new RemoteNotificationBacklog(6, 0), delivery.Summary);
    }

    [Fact]
    public void FiftyRaiseAndClearCyclesSpendTheAllowanceAndCoalesceEvenWithTheSameKey()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope raised = Event("repeat", "information");

        Assert.Equal([raised], delivery.Advance([raised], profile, Midnight, _ => true));
        for (int cycle = 0; cycle < 50; cycle++)
        {
            Assert.Empty(delivery.Advance([raised with { Change = "cleared" }], profile, Midnight.AddSeconds(cycle * 2 + 1), _ => true));
            raised = raised with { At = Midnight.AddSeconds(cycle * 2 + 2).ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
            Assert.Empty(delivery.Advance([raised], profile, Midnight.AddSeconds(cycle * 2 + 2), _ => true));
        }

        EventEnvelope[] other = Enumerable.Range(0, 11).Select(n => Event("other-" + n, "information")).ToArray();
        Assert.Equal(other, delivery.Advance(other, profile, Midnight.AddSeconds(101), _ => true));
        Assert.Equal([raised], delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.Empty(delivery.Advance([Event("beyond-allowance", "information")], profile, Midnight.AddSeconds(121), _ => true));
        Assert.Equal(new RemoteNotificationBacklog(1, 0), delivery.Summary);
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

    [Fact]
    public void TheDeliverySummaryCountsAReminderHeldBehindTheOrdinaryAllowance()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] information = Enumerable.Range(0, RemoteNoticeRate.NoticesPerWindow + 30)
            .Select(n => Event("information-" + n, "information")).ToArray();
        EventEnvelope reminder = Event("reminder-start", "information", "window", kind: "due");

        Assert.Equal(information.Take(RemoteNoticeRate.NoticesPerWindow), delivery.Advance(
            information.Take(RemoteNoticeRate.NoticesPerWindow).ToArray(), profile, Midnight, _ => true));
        Assert.Empty(delivery.Advance([.. information.Skip(RemoteNoticeRate.NoticesPerWindow), reminder],
            profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal(31, delivery.Summary?.Ordinary);
        Assert.Equal(reminder, delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true)[0]);
    }

    [Fact]
    public void AnOpeningReminderSurvivesAFullInformationQueue()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] flood = Enumerable.Range(0, 600).Select(n => Event("information-" + n, "information")).ToArray();
        EventEnvelope reminder = Event("reminder-start", "information", "window", kind: "due");

        Assert.Equal(flood.Take(RemoteNoticeRate.NoticesPerWindow), delivery.Advance(flood, profile, Midnight, _ => true));
        Assert.Empty(delivery.Advance([reminder], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal(reminder, delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true)[0]);
    }

    [Fact]
    public void FiftyThousandAsksKeepOnlyRecentAsksAndLeaveOtherNoticesDeliverable()
    {
        var delivery = new RemoteEventDelivery();
        var profile = Profile() with { QuietHours = new("UTC", [new(["mon"], "00:00", "08:00")]) };
        for (int batch = 0; batch < 200; batch++)
        {
            EventEnvelope[] asks = Enumerable.Range(batch * 250, 250)
                .Select(n => Event("ask-" + n, "decision-needed", kind: "ask")).ToArray();
            Assert.Empty(delivery.Advance(asks, profile, Midnight.AddSeconds(batch), _ => true));
        }

        EventEnvelope incident = Event("incident", "incident");
        EventEnvelope updated = incident with { Key = "changed-incident", Change = "changed" };
        EventEnvelope failure = Event("failure", "failed-check");
        EventEnvelope information = Event("update", "information");
        Assert.Equal([incident], delivery.Advance([incident], profile, Midnight.AddMinutes(5), _ => true));
        Assert.Empty(delivery.Advance([updated, failure, information], profile, Midnight.AddSeconds(310), _ => true));
        Assert.Equal([updated], delivery.Advance([], profile, Midnight.AddMinutes(7), _ => true));

        IReadOnlyList<EventEnvelope> released = delivery.Advance([], profile, Midnight.AddHours(8), _ => true);
        Assert.Equal(["ask-49488", "ask-49489", "ask-49490", failure.Key, information.Key], released.Select(item => item.Key));
        Assert.Equal(new RemoteNotificationBacklog(49_488, 0), delivery.Summary);

        int asksDelivered = 3;
        for (int seconds = 1; delivery.Holding && seconds < 12_000; seconds++)
        {
            DateTimeOffset now = Midnight.AddHours(8).AddSeconds(seconds);
            if (delivery.NextDelivery > now) continue;
            asksDelivered += delivery.Advance([], profile, now, _ => true).Count;
        }
        Assert.Equal(512, asksDelivered);
        Assert.False(delivery.Holding);
    }

    [Fact]
    public void OrdinaryAndBreakthroughNoticesCanEachFillTheirOwnQueue()
    {
        var delivery = new RemoteEventDelivery();
        EventEnvelope[] ordinary = Enumerable.Range(0, 600).Select(n => Event("ordinary-" + n, "information")).ToArray();
        EventEnvelope[] breakthroughs = Enumerable.Range(0, 600).Select(n => Event("incident-" + n, "incident")).ToArray();

        IReadOnlyList<EventEnvelope> delivered = delivery.Advance([.. ordinary, .. breakthroughs], Profile(), Midnight, _ => true);

        Assert.Equal(breakthroughs.Take(60).Concat(ordinary.Take(12)), delivered);
        Assert.Equal(new RemoteNotificationBacklog(512, 512), delivery.Summary);
    }

    [Fact]
    public void AFullOrdinaryQueueCannotTrimAnAskOrAWaitingBreakthrough()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] ordinary = Enumerable.Range(0, 600).Select(n => Event("blocked-" + n, "blocked")).ToArray();
        EventEnvelope[] incidents = Enumerable.Range(0, 60).Select(n => Event("incident-" + n, "incident")).ToArray();
        Assert.Equal(72, delivery.Advance([.. ordinary, .. incidents], profile, Midnight, _ => true).Count);

        EventEnvelope ask = Event("ask", "decision-needed", kind: "ask");
        EventEnvelope breakthrough = Event("new-incident", "incident");
        EventEnvelope latest = incidents[0] with { Key = "latest-incident", Change = "changed" };
        Assert.Empty(delivery.Advance([ask, breakthrough, latest], profile, Midnight.AddSeconds(1), _ => true));
        Assert.Equal(new RemoteNotificationBacklog(0, 1), delivery.Summary);

        IReadOnlyList<EventEnvelope> delivered = delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true);
        Assert.Equal([latest, breakthrough, ask], delivered.Take(3));
    }

    [Fact]
    public void ContinuousAsksLeaveRoomForOtherOrdinaryNotices()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] asks = Enumerable.Range(0, 20).Select(n => Event("ask-" + n, "decision-needed", kind: "ask")).ToArray();
        for (int second = 0; second < 5; second++)
            delivery.Advance(second == 0 ? asks : [], profile, Midnight.AddSeconds(second), _ => true);

        EventEnvelope blocked = Event("blocked", "blocked");
        Assert.Equal([blocked], delivery.Advance([blocked], profile, Midnight.AddSeconds(5), _ => true));
    }

    [Fact]
    public void AnAskSurvivesAFullQueueOfOtherDecisionNeededNotices()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] notices = Enumerable.Range(0, 600)
            .Select(n => Event("decision-" + n, "decision-needed")).ToArray();
        EventEnvelope ask = Event("ask", "decision-needed", kind: "ask");
        delivery.Advance(notices, profile, Midnight, _ => true);
        Assert.Empty(delivery.Advance([ask], profile, Midnight.AddSeconds(1), _ => true));

        var delivered = new List<EventEnvelope>();
        for (int minute = 2; delivery.Holding && minute < 100; minute += 2)
            delivered.AddRange(delivery.Advance([], profile, Midnight.AddMinutes(minute), _ => true));

        Assert.Contains(ask, delivered);
        Assert.Equal(513, delivered.Count);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(10)]
    public void ReconnectingDuringABacklogDoesNotSpendSlotsOnReplays(int reconnectEveryMinutes)
    {
        var rate = new RemoteNoticeRate();
        CommunicationProfile profile = Profile();
        EventEnvelope[] notices = Enumerable.Range(0, 100).Select(n => Event("notice-" + n, "information")
            with { Occurrence = "occurrence-" + n }).ToArray();
        var received = new HashSet<string>();
        var stream = new RemoteEventDelivery(rate);
        for (int minute = 0; minute <= 60; minute += 2)
        {
            bool reconnect = minute % reconnectEveryMinutes == 0;
            if (reconnect) stream = new(rate);
            foreach (EventEnvelope item in Deliver(stream, reconnect ? notices : [], profile, Midnight.AddMinutes(minute)))
                received.Add(item.Key);

            Assert.Equal(Math.Min(100, 12 * (minute / 2 + 1)), received.Count);
        }
        Assert.False(stream.Holding);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplayOfAMissedReminderRespectsCurrentQuietHours(bool breakthrough)
    {
        var delivery = new RemoteEventDelivery();
        var profile = Profile() with
        {
            QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")], breakthrough ? ["blocked"] : null),
        };
        EventEnvelope missed = Event("missed", "blocked", kind: "due") with { Subject = new("reminder-missed", "window") };
        EventEnvelope blocked = Event("other-blocker", "blocked");
        DateTimeOffset inside = Midnight.AddMinutes(10);

        Assert.Equal(breakthrough ? [missed, blocked] : [], delivery.Advance([missed, blocked], profile, inside, _ => true));
        Assert.Equal(breakthrough ? [] : [missed, blocked], delivery.Advance([], profile, Midnight.AddHours(1), _ => true));
    }

    [Fact]
    public void AWithdrawnMissClearsItsPendingRaiseAndReachesThePhoneAtTheLimit()
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] notices = Enumerable.Range(0, 12).Select(n => Event("blocker-" + n, "blocked")).ToArray();
        EventEnvelope falseMiss = Event("false-miss", "blocked", kind: "due") with { Subject = new("reminder-missed", "window") };
        EventEnvelope corrected = falseMiss with { Change = "cleared" };
        EventEnvelope realMiss = falseMiss with { Key = "real-miss" };
        Assert.Equal(notices, delivery.Advance([.. notices, falseMiss], profile, Midnight, _ => true));

        Assert.Equal([corrected], delivery.Advance([corrected], profile, Midnight.AddSeconds(1), _ => true));
        Assert.False(delivery.Holding);
        Assert.Equal([realMiss], delivery.Advance([realMiss], profile, Midnight.AddMinutes(2), _ => true));
    }

    [Fact]
    public void SecondAndThirdDevicesPayForTheirOwnFirstAdmissions()
    {
        var rate = new RemoteNoticeRate();
        var first = new RemoteEventDelivery(rate, "first-device");
        var second = new RemoteEventDelivery(rate, "second-device");
        var third = new RemoteEventDelivery(rate, "third-device");
        CommunicationProfile profile = Profile();
        EventEnvelope[] backlog = Enumerable.Range(0, 100).Select(n => Event("notice-" + n, "information")).ToArray();
        EventEnvelope[] incidents = Enumerable.Range(0, 60).Select(n => Event("incident-" + n, "incident")).ToArray();

        var delivered = new List<EventEnvelope>();
        for (int minute = 0; minute <= 20; minute += 2)
            delivered.AddRange(Deliver(first, minute == 0 ? backlog : [], profile, Midnight.AddMinutes(minute)));
        Assert.Equal(backlog, delivered);

        Assert.Equal(backlog.Take(12), Deliver(second, backlog, profile, Midnight.AddMinutes(30)));
        Assert.Equal(new RemoteNotificationBacklog(88, 0), second.Summary);
        Assert.Empty(third.Advance(backlog, profile, Midnight.AddMinutes(31), _ => true));
        // The other twelve are held by subject coalescing, which the rate summary does not count.
        Assert.Equal(new RemoteNotificationBacklog(88, 0), third.Summary);
        Assert.Equal(backlog.Take(12), new RemoteEventDelivery(rate, "second-device")
            .Advance(backlog, profile, Midnight.AddMinutes(31), _ => true));

        Assert.Equal(incidents, first.Advance(incidents, profile, Midnight.AddMinutes(40), _ => true));
        Assert.Equal(backlog.Take(12), third.Advance(incidents, profile, Midnight.AddMinutes(41), _ => true));
        Assert.Equal(incidents, third.Advance([], profile, Midnight.AddMinutes(42), _ => true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AResumeAfter190MinutesOfBacklogAdmitsNewNoticesAtTheRollingRate(bool sameDevice)
    {
        var rate = new RemoteNoticeRate();
        var first = new RemoteEventDelivery(rate, "first-device");
        CommunicationProfile profile = Profile();
        var journal = new List<EventEnvelope>();
        var received = new HashSet<string>();
        for (int second = 0; second < 190 * 60; second += 5)
        {
            EventEnvelope notice = Event("notice-" + second, "information");
            journal.Add(notice);
            foreach (EventEnvelope item in Deliver(first, [notice], profile, Midnight.AddSeconds(second)))
                Assert.True(received.Add(item.Key));
        }

        Assert.True(first.Holding);
        Assert.Equal(1_140, received.Count);
        if (!sameDevice) received.Clear();
        var resumed = new RemoteEventDelivery(rate, sameDevice ? "first-device" : "second-device");
        DateTimeOffset reconnect = Midnight.AddMinutes(190);
        IReadOnlyList<EventEnvelope> replay = resumed.Advance(journal, profile, reconnect, _ => true);
        Assert.Equal(1, replay.Count(item => received.Add(item.Key)));
        Assert.True(resumed.Holding);
        Assert.Empty(resumed.Advance([], profile, reconnect.AddSeconds(4), _ => true));
        for (int second = 5; second <= 55; second += 5)
        {
            EventEnvelope delivered = Assert.Single(resumed.Advance([], profile, reconnect.AddSeconds(second), _ => true));
            Assert.True(received.Add(delivered.Key));
        }
    }

    [Fact]
    public void AnAdmissionThatWasNeverWrittenDoesNotBuyAFreeReplay()
    {
        var rate = new RemoteNoticeRate();
        CommunicationProfile profile = Profile();
        EventEnvelope unwritten = Event("unwritten", "information");
        Assert.Equal([unwritten], new RemoteEventDelivery(rate, "phone").Advance([unwritten], profile, Midnight, _ => true));

        var resumed = new RemoteEventDelivery(rate, "phone");
        DateTimeOffset retry = Midnight + RemoteNoticeRate.Window;
        Assert.Equal([unwritten], resumed.Advance([unwritten], profile, retry, _ => true));
        EventEnvelope[] fresh = Enumerable.Range(0, 12).Select(n => Event("fresh-" + n, "information")).ToArray();
        Assert.Equal(fresh.Take(11), resumed.Advance(fresh, profile, retry, _ => true));
        Assert.Equal(new RemoteNotificationBacklog(1, 0), resumed.Summary);
    }

    [Fact]
    public void AdmissionCacheEvictsTheOldestEntryAtJournalCapacity()
    {
        var rate = new RemoteNoticeRate();
        const string device = "phone";
        int capacity = Vericairn.Runtime.Events.EventJournal.DefaultCapacity;
        EventEnvelope[] notices = Enumerable.Range(0, capacity + 1)
            .Select(i => Event("cached-" + i, "information")).ToArray();
        rate.ConfirmDelivered(device, notices.Take(capacity).ToArray());
        var stream = new RemoteEventDelivery(rate, device);
        DateTimeOffset now = Midnight;
        EventEnvelope[] full = Enumerable.Range(0, 12).Select(i => Event("ordinary-" + i, "information")).ToArray();
        Assert.Equal(full, stream.Advance(full, Profile(), now, _ => true));
        Assert.Equal([notices[0]], stream.Advance([notices[0]], Profile(), now, _ => true));

        rate.ConfirmDelivered(device, [notices[^1]]);
        Assert.Equal([notices[1], notices[^1]], stream.Advance([notices[0], notices[1], notices[^1]], Profile(), now, _ => true));
        Assert.Equal(new RemoteNotificationBacklog(1, 0), stream.Summary);
    }

    private static IReadOnlyList<EventEnvelope> Deliver(RemoteEventDelivery stream, IReadOnlyList<EventEnvelope> arrivals,
        CommunicationProfile profile, DateTimeOffset now)
    {
        IReadOnlyList<EventEnvelope> delivered = stream.Advance(arrivals, profile, now, _ => true);
        stream.ConfirmDelivered(delivered);
        return delivered;
    }

    private static CommunicationProfile Profile() => CommunicationResolution.Resolve("person", null, []);

    private static EventEnvelope Event(string key, string category, string? subject = null, string kind = "attention") =>
        new(EventVocabulary.Format, key, "cursor", kind, "raised", "2026-11-23T00:00:00Z", new("subject", subject ?? key), [], "person", category);
}
