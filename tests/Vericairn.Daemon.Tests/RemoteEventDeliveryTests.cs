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
        Assert.Equal([flood[0]], tablet.Advance([flood[0], flood[^1]], profile, Midnight.AddSeconds(1), _ => true));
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
    [InlineData("information")]
    [InlineData("incident")]
    public void SecondAndThirdDevicesReceiveEveryLiveAdmissionWithTheFirst(string category)
    {
        var rate = new RemoteNoticeRate();
        RemoteEventDelivery[] streams = [new(rate, "first"), new(rate, "second"), new(rate, "third")];
        CommunicationProfile profile = Profile();

        for (int n = 0; n < 30; n++)
        {
            DateTimeOffset now = Midnight.AddSeconds(20 * n);
            EventEnvelope notice = Event("notice-" + n, category);
            // Rotate who admits the notice first. Each recipient device gets it in this pass.
            for (int j = 0; j < streams.Length; j++)
                Assert.Equal([notice], streams[(n + j) % streams.Length].Advance([notice], profile, now, _ => true));
        }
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
    public void ADeviceCatchesUpAtItsOwnPaceWhileTheOtherDeviceReceivesEveryLiveNotice()
    {
        var rate = new RemoteNoticeRate();
        var live = new RemoteEventDelivery(rate, "live");
        var catchingUp = new RemoteEventDelivery(rate, "catching-up");
        var otherCatchUp = new RemoteEventDelivery(rate, "other-catch-up");
        CommunicationProfile profile = Profile();
        EventEnvelope[] history = Enumerable.Range(0, 300)
            .Select(i => Event("old-" + i, "incident")).ToArray();
        for (int i = 0; i < history.Length; i++)
            Assert.Equal([history[i]], live.Advance([history[i]], profile, Midnight.AddMinutes(2 * i), _ => true));

        DateTimeOffset opened = Midnight.AddMinutes(2 * history.Length);
        EventEnvelope firstLive = Event("live-first", "incident");
        int page = RemoteEventDelivery.CatchUpPerPass;
        Assert.Equal([firstLive, ..history.Take(page)],
            catchingUp.Advance([..history, firstLive], profile, opened, _ => true, history.Length));
        Assert.Equal([firstLive], live.Advance([firstLive], profile, opened, _ => true));
        Assert.Equal(history.Take(page), otherCatchUp.Advance(history, profile, opened, _ => true, history.Length));
        var reopened = new RemoteEventDelivery(rate, "catching-up");
        Assert.Empty(reopened.Advance(history, profile, opened, _ => true, history.Length));
        Assert.Equal(opened + RemoteEventDelivery.CatchUpGap, reopened.NextDelivery);

        DateTimeOffset next = opened + RemoteEventDelivery.CatchUpGap;
        EventEnvelope secondLive = Event("live-second", "incident");
        int allowance = RemoteNoticeRate.BreakthroughsPerWindow;
        Assert.Equal([secondLive, ..history[page..allowance]], catchingUp.Advance([secondLive], profile, next, _ => true));
        Assert.Equal([secondLive], live.Advance([secondLive], profile, next, _ => true));
        Assert.Equal(history.Length - allowance, catchingUp.Summary?.Breakthrough);
        Assert.False(catchingUp.Holding);
    }

    [Fact]
    public void AdmittedCatchUpStillHonorsQuietHoursAndAccess()
    {
        var rate = new RemoteNoticeRate();
        var live = new RemoteEventDelivery(rate, "live");
        var resumed = new RemoteEventDelivery(rate, "resumed");
        CommunicationProfile quiet = Profile() with { QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")]) };
        EventEnvelope information = Event("information", "information");
        EventEnvelope incident = Event("incident", "incident");
        EventEnvelope privateIncident = Event("private-incident", "incident");
        EventEnvelope[] history = [information, incident, privateIncident];
        Assert.Equal(3, live.Advance(history, quiet, Midnight.AddSeconds(-1), _ => true).Count);

        Assert.Equal([incident], resumed.Advance(history, quiet, Midnight, e => e != privateIncident, history.Length));
        Assert.Equal(Midnight.AddHours(1), resumed.NextDelivery);
        Assert.Equal([information], resumed.Advance([], quiet, Midnight.AddHours(1), _ => true));
    }

    [Fact]
    public void AConnectedDevicePagesThroughAnOlderAdmittedBurst()
    {
        var rate = new RemoteNoticeRate();
        var first = new RemoteEventDelivery(rate, "first");
        var delayed = new RemoteEventDelivery(rate, "delayed");
        CommunicationProfile profile = Profile();
        int page = RemoteEventDelivery.CatchUpPerPass;
        EventEnvelope[] history = Enumerable.Range(0, page + 1).Select(n => Event("old-" + n, "incident")).ToArray();
        Assert.Equal(history, first.Advance(history, profile, Midnight, _ => true));

        DateTimeOffset later = Midnight.AddSeconds(2);
        EventEnvelope live = Event("live", "incident");
        Assert.Equal([live, ..history.Take(page)], delayed.Advance([..history, live], profile, later, _ => true));
        Assert.Equal([history[^1]], delayed.Advance([], profile, later + RemoteEventDelivery.CatchUpGap, _ => true));
    }

    [Theory]
    [InlineData("first-device", false)]
    [InlineData("second-device", false)]
    [InlineData("second-device", true)]
    public void AResumeAfter190MinutesPagesPreviouslyAdmittedNotices(string device, bool firstStillLive)
    {
        var rate = new RemoteNoticeRate();
        var first = new RemoteEventDelivery(rate, "first-device");
        CommunicationProfile profile = Profile();
        var journal = new List<EventEnvelope>();
        var admitted = new List<EventEnvelope>();
        for (int second = 0; second < 190 * 60; second += 5)
        {
            EventEnvelope notice = Event("notice-" + second, "information");
            journal.Add(notice);
            admitted.AddRange(first.Advance([notice], profile, Midnight.AddSeconds(second), _ => true));
        }

        Assert.True(first.Holding);
        Assert.Equal(1_140, admitted.Count);
        var resumed = new RemoteEventDelivery(rate, device);
        DateTimeOffset reconnect = Midnight.AddMinutes(190);
        var replayed = resumed.Advance(journal, profile, reconnect, _ => true, journal.Count);
        if (firstStillLive) first.Advance([], profile, reconnect, _ => true);
        Assert.Equal(journal.Take(RemoteNoticeRate.NoticesPerWindow), replayed);
        for (int pass = 1; resumed.Holding; pass++)
        {
            Assert.InRange(pass, 1, 2);
            Assert.Equal(reconnect, resumed.NextDelivery);
            Assert.Empty(resumed.Advance([], profile, reconnect, _ => true));
        }
        Assert.Equal(journal.Count - replayed.Count, resumed.Summary?.Ordinary);
        Assert.False(resumed.Holding);
        Assert.Empty(resumed.Advance([], profile, reconnect.AddMinutes(2), _ => true));
    }

    [Theory]
    [InlineData("incident", 1)]
    [InlineData("incident", 2)]
    [InlineData("information", 2)]
    public void ConnectedDevicesDrainTheSameHistoricalBurstAtTheirOwnPace(string category, int devices)
    {
        var rate = new RemoteNoticeRate();
        RemoteEventDelivery[] streams = Enumerable.Range(0, devices)
            .Select(n => new RemoteEventDelivery(rate, "device-" + n)).ToArray();
        CommunicationProfile profile = Profile();
        EventEnvelope[] burst = Enumerable.Range(0, 300).Select(n => Event("burst-" + n, category)).ToArray();
        EventEnvelope before = Event("before", category);
        foreach (RemoteEventDelivery stream in streams)
            Assert.Equal([before], stream.Advance([before], profile, Midnight.AddSeconds(-1), _ => true));

        int allowance = category == "incident" ? RemoteNoticeRate.BreakthroughsPerWindow : RemoteNoticeRate.NoticesPerWindow;
        int page = RemoteEventDelivery.CatchUpPerPass;
        for (int offset = 0; offset < allowance; offset += page)
        {
            DateTimeOffset now = Midnight.AddSeconds(offset / page);
            foreach (RemoteEventDelivery stream in streams)
            {
                EventEnvelope live = Event("live-" + offset, category);
                EventEnvelope[] arrivals = offset == 0 ? [..burst, live] : [live];
                var delivered = stream.Advance(arrivals, profile, now, _ => true, offset == 0 ? burst.Length : 0);
                Assert.Equal([live, ..burst.Take(allowance).Skip(offset).Take(page)], delivered);
                Assert.Equal(offset + page < allowance, stream.Holding);
                if (!stream.Holding)
                    Assert.Equal(burst.Length - allowance, stream.Summary?.CatchUp?[category]);
            }
        }
        Assert.All(burst.Take(allowance), item => Assert.True(rate.IsAdmitted(item)));
        Assert.All(burst.Skip(allowance), item => Assert.False(rate.IsAdmitted(item)));
    }

    [Fact]
    public void CatchUpDropsCoalescedHistoryWhileTheOtherDeviceStaysLive()
    {
        var rate = new RemoteNoticeRate();
        var live = new RemoteEventDelivery(rate, "live");
        var resumed = new RemoteEventDelivery(rate, "resumed");
        CommunicationProfile profile = Profile();
        EventEnvelope first = Event("first", "information", "shared");
        EventEnvelope coalesced = Event("coalesced", "information", "shared");
        EventEnvelope current = Event("current", "information", "shared");

        Assert.Equal([first], live.Advance([first], profile, Midnight, _ => true));
        Assert.Empty(live.Advance([coalesced], profile, Midnight.AddSeconds(30), _ => true));
        Assert.Empty(live.Advance([current], profile, Midnight.AddSeconds(60), _ => true));
        Assert.Equal([current], live.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.False(rate.IsAdmitted(coalesced));

        DateTimeOffset reconnect = Midnight.AddMinutes(3);
        Assert.Equal([current], resumed.Advance([first, coalesced, current], profile, reconnect, _ => true, catchUpCount: 3));
        Assert.False(resumed.Holding);
        Assert.Empty(resumed.Advance([], profile, reconnect.AddHours(1), _ => true));
        Assert.False(rate.IsAdmitted(coalesced));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OtherCategoryHistoryDrainsWithoutWaitingForANarrowPeerToRotate(bool narrowPeer)
    {
        var rate = new RemoteNoticeRate();
        var resumed = new RemoteEventDelivery(rate, "resumed");
        CommunicationProfile profile = Profile();
        EventEnvelope[] history = Enumerable.Range(0, 50).Select(n => Event("information-" + n, "information")).ToArray();
        DateTimeOffset rotation = Midnight.AddHours(1);

        if (narrowPeer)
        {
            var incidentsOnly = new RemoteEventDelivery(rate, "incidents-only");
            EventEnvelope live = Event("before-rotation", "incident");
            Assert.Equal([live], incidentsOnly.Advance([live], profile, rotation.AddSeconds(-1), _ => true));
        }

        int allowance = RemoteNoticeRate.NoticesPerWindow;
        Assert.Equal(history.Take(allowance), resumed.Advance(history, profile, rotation, _ => true, history.Length));
        Assert.Equal(history.Length - allowance, resumed.Summary?.CatchUp?["information"]);
        Assert.False(resumed.Holding);

        if (narrowPeer)
        {
            var reopened = new RemoteEventDelivery(rate, "incidents-only");
            EventEnvelope live = Event("after-rotation", "incident");
            Assert.Equal([live], reopened.Advance([live], profile, rotation.AddSeconds(1), _ => true));
        }

        Assert.Empty(resumed.Advance([], profile, rotation.AddSeconds(1), _ => true));
        Assert.All(history.Take(allowance), notice => Assert.True(rate.IsAdmitted(notice)));
        Assert.All(history.Skip(allowance), notice => Assert.False(rate.IsAdmitted(notice)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoCloseUpdatesGiveTheLaterDeviceOnlyTheLatestState(bool catchUp)
    {
        var rate = new RemoteNoticeRate();
        var first = new RemoteEventDelivery(rate, "first");
        var second = new RemoteEventDelivery(rate, "second");
        CommunicationProfile profile = Profile();
        EventEnvelope initial = Event("initial", "information", "shared");
        EventEnvelope latest = Event("latest", "information", "shared") with
        {
            At = Midnight.AddMilliseconds(200).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };

        Assert.Equal([initial], first.Advance([initial], profile, Midnight, _ => true));
        EventEnvelope[] inFirstPass = catchUp ? [latest] : [];
        Assert.Equal(inFirstPass, second.Advance([initial, latest], profile, Midnight.AddMilliseconds(400), _ => true,
            catchUpCount: catchUp ? 2 : 0));
        Assert.Equal(inFirstPass, first.Advance([latest], profile, Midnight.AddSeconds(1), _ => true));

        EventEnvelope[] afterWindow = catchUp ? [] : [latest];
        Assert.Equal(afterWindow, first.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.Equal(afterWindow, second.Advance([], profile, Midnight.AddMinutes(2).AddMilliseconds(400), _ => true));
        Assert.False(second.Holding);
    }

    [Fact]
    public void ANewLiveStateDropsItsPredecessorAlreadyWaitingInCatchUp()
    {
        var delivery = new RemoteEventDelivery();
        var quiet = Profile() with { QuietHours = new("UTC", [new(["mon"], "00:00", "01:00")]) };
        EventEnvelope old = Event("old", "information", "shared");
        EventEnvelope live = old with { Key = "live", Change = "changed" };

        Assert.Empty(delivery.Advance([old], quiet, Midnight, _ => true, catchUpCount: 1));
        Assert.True(delivery.Holding);
        Assert.Empty(delivery.Advance([live], quiet, Midnight.AddSeconds(1), _ => true));
        Assert.Equal([live], delivery.Advance([], quiet, Midnight.AddHours(1), _ => true));
        Assert.False(delivery.Holding);
    }

    [Theory]
    [InlineData("incident", "attention", "information", false)]
    [InlineData("incident", "attention", "information", true)]
    [InlineData("incident", "attention", "blocked", false)]
    [InlineData("uncertain-effect", "attention", "blocked", false)]
    [InlineData("decision-needed", "attention", "information", false)]
    [InlineData("incident", "run", "incident", false)]
    public void AReturningDeviceReceivesDistinctNoticesOnOneRecord(string first, string otherKind, string second, bool quietHours)
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        if (quietHours)
            profile = profile with { QuietHours = new("UTC", [new(["mon"], "00:00", "08:00")]) };
        EventEnvelope initial = Event("initial", first, "shared");
        EventEnvelope other = Event("other", second, "shared", kind: otherKind);
        DateTimeOffset reconnect = Midnight.AddMinutes(2);

        Assert.Equal(quietHours ? [initial] : new[] { initial, other },
            delivery.Advance([initial, other], profile, reconnect, _ => true, catchUpCount: 2));
        Assert.Equal(quietHours, delivery.Holding);
        if (quietHours)
            Assert.Equal([other], delivery.Advance([], profile, Midnight.AddHours(8), _ => true));
        Assert.False(delivery.Holding);
    }

    [Theory]
    [InlineData("raised", "information", 1, "attention")]
    [InlineData("cleared", "information", 1, "attention")]
    [InlineData("cleared", null, 0, "attention")]
    [InlineData("acknowledged", "failed-check", 1, "run")]
    public void AWaitingLiveFailureSurvivesOtherNoticesAndTheirResolution(
        string change, string? category, int catchUpCount, string kind)
    {
        var delivery = new RemoteEventDelivery();
        CommunicationProfile profile = Profile();
        EventEnvelope[] fill = Enumerable.Range(0, RemoteNoticeRate.NoticesPerWindow)
            .Select(index => Event("fill-" + index, "failed-check")).ToArray();
        EventEnvelope waiting = Event("still-waiting", "failed-check", "shared");
        Assert.Equal(fill, delivery.Advance(fill, profile, Midnight, _ => true));
        Assert.Empty(delivery.Advance([waiting], profile, Midnight.AddSeconds(1), _ => true));
        Assert.True(delivery.Holding);

        EventEnvelope other = Event("other", "information", "shared", kind: kind) with { Change = change, Category = category };
        Assert.Equal(change == "raised" ? [other] : Array.Empty<EventEnvelope>(),
            delivery.Advance([other], profile, Midnight.AddSeconds(2), _ => true, catchUpCount));

        Assert.Equal([waiting], delivery.Advance([], profile, Midnight.AddMinutes(2), _ => true));
        Assert.False(delivery.Holding);
    }

    [Theory]
    [InlineData("cleared")]
    [InlineData("acknowledged")]
    public void CatchUpDropsResolvedNoticesWhetherOrNotTheyWereAdmitted(string resolution)
    {
        var rate = new RemoteNoticeRate();
        var live = new RemoteEventDelivery(rate, "live");
        var resumed = new RemoteEventDelivery(rate, "resumed");
        CommunicationProfile profile = Profile();
        EventEnvelope admitted = Event("cond", "failed-check");
        EventEnvelope resolved = admitted with { Change = resolution };
        EventEnvelope unadmitted = Event("other", "failed-check");
        EventEnvelope otherResolved = unadmitted with { Change = resolution };

        Assert.Equal([admitted], live.Advance([admitted], profile, Midnight, _ => true));
        Assert.Empty(live.Advance([resolved], profile, Midnight.AddSeconds(10), _ => true));

        EventEnvelope[] history = [admitted, resolved, unadmitted, otherResolved];
        Assert.Empty(resumed.Advance(history, profile, Midnight.AddMinutes(2), _ => true, history.Length));
        Assert.False(resumed.Holding);
        Assert.Null(resumed.NextDelivery);
        Assert.False(rate.IsAdmitted(unadmitted));
    }

    [Fact]
    public void AWriteRetryUsesThePersonsExistingAdmission()
    {
        var rate = new RemoteNoticeRate();
        CommunicationProfile profile = Profile();
        EventEnvelope notice = Event("unwritten", "information");
        Assert.Equal([notice], new RemoteEventDelivery(rate, "phone").Advance([notice], profile, Midnight, _ => true));

        var resumed = new RemoteEventDelivery(rate, "phone");
        DateTimeOffset retry = Midnight + RemoteNoticeRate.Window;
        Assert.Equal([notice], resumed.Advance([notice], profile, retry, _ => true, catchUpCount: 1));
        EventEnvelope[] fresh = Enumerable.Range(0, 12).Select(n => Event("fresh-" + n, "information")).ToArray();
        Assert.Equal(fresh, resumed.Advance(fresh, profile, retry, _ => true));
    }

    [Fact]
    public void AdmissionCacheEvictsTheOldestEntryAtJournalCapacity()
    {
        var rate = new RemoteNoticeRate();
        var stream = new RemoteEventDelivery(rate, "phone");
        int capacity = Vericairn.Runtime.Events.EventJournal.DefaultCapacity;
        EventEnvelope[] notices = Enumerable.Range(0, capacity + 1)
            .Select(i => Event("cached-" + i, "information")).ToArray();
        CommunicationProfile profile = Profile();
        DateTimeOffset now = Midnight;
        for (int offset = 0; offset < capacity; offset += RemoteNoticeRate.NoticesPerWindow)
        {
            EventEnvelope[] batch = notices.Skip(offset).Take(Math.Min(RemoteNoticeRate.NoticesPerWindow, capacity - offset)).ToArray();
            Assert.Equal(batch, stream.Advance(batch, profile, now, _ => true));
            now += RemoteNoticeRate.Window;
        }

        Assert.True(rate.IsAdmitted(notices[0]));
        Assert.Equal([notices[^1]], stream.Advance([notices[^1]], profile, now, _ => true));
        Assert.False(rate.IsAdmitted(notices[0]));
        Assert.True(rate.IsAdmitted(notices[1]));
    }

    private static CommunicationProfile Profile() => CommunicationResolution.Resolve("person", null, []);

    private static EventEnvelope Event(string key, string category, string? subject = null, string kind = "attention") =>
        new(EventVocabulary.Format, key, "cursor", kind, "raised", "2026-11-23T00:00:00Z", new("subject", subject ?? key), [], "person", category);
}
