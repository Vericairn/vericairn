// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RemoteEventRouteTests
{
    private static readonly QuietHoursSetting Quiet = new("UTC", [new(["tue"], "12:00", "12:01")]);

    public RemoteEventRouteTests() => DaemonTestHome.Ensure();

    [Fact]
    public async Task ThreeNewAsksAboutOneWorkOrderAndAnIncidentReachThePairedNetworkStream()
    {
        await using var fixture = new DeliveryRoute();
        string principal = fixture.Estate.OperatorId;
        RecordEnvelope work = OperatorRequestTests.Work(fixture.Estate);
        string? cursor = fixture.Service.AttentionGet(principal).EventsCursor;
        Assert.NotNull(cursor);
        await using var phone = new EventFollower(token => fixture.FollowAsync(["decision-needed", "incident"], token, cursor));
        EventStreamItem opening = await phone.NextAsync();
        Assert.Equal(cursor, opening.Cursor);
        Assert.Equal("local-network", opening.NotificationPath);

        RecordEnvelope[] asks = Enumerable.Range(0, 3).Select(_ => fixture.Ask(principal, work.Reference)).ToArray();
        fixture.Service.DeriveEvents();
        var derived = fixture.Service.Events(after: cursor, filter: new EventFilter(Kinds: ["ask"], Categories: ["decision-needed"]), principal: principal);
        Assert.Equal(asks.Select(ask => ask.Id).Order(), derived.Events.Select(notice => notice.Subject.Id).Order());

        PendingEvent incident = fixture.Notice("incident", 'a');
        PendingEvent information = fixture.Notice("information", 'b');
        fixture.Append(incident, information);
        var delivered = new List<EventEnvelope>();
        for (int index = 0; index < 4; index++)
            delivered.Add(await phone.NextEventAsync());

        EventStreamItem drained;
        do
        {
            drained = await phone.NextAsync();
            Assert.Null(drained.Event);
            Assert.False(drained.Reset);
        } while (drained.Cursor == delivered[^1].Cursor);
        Assert.DoesNotContain(phone.Received, item => item.Event?.Key == information.Key);
        Assert.Equal(asks.Select(ask => ask.Id).Order(),
            delivered.Where(notice => notice.Category == "decision-needed").Select(notice => notice.Subject.Id).Order());
        Assert.Equal(incident.Key, Assert.Single(delivered, notice => notice.Category == "incident").Key);
        Assert.All(delivered, notice => Assert.Equal(principal, notice.To));
    }

    [Theory]
    [InlineData("changed", false)]
    [InlineData("cleared", false)]
    [InlineData("acknowledged", false)]
    [InlineData("cleared", true)]
    public async Task AQueuedPhoneNoticeCheckUsesItsJournalIdentityAndNewerStates(string change, bool legacy)
    {
        await using var fixture = new DeliveryRoute();
        await using var phone = new EventFollower(token => fixture.FollowAsync(["incident"], token));
        Assert.False((await phone.NextAsync()).Reset);
        PendingEvent raised = fixture.Notice("incident", 'a') with { ProjectionItem = legacy ? null : "incident" };
        fixture.Append(raised);
        EventEnvelope delivered = await phone.NextEventAsync();

        fixture.Append(fixture.Notice("blocked", 'b') with { Change = "changed" },
            fixture.Notice("incident", 'd') with { ProjectionItem = "separate-incident", Change = "changed" });
        Assert.Equal(StatusCodes.Status200OK, await fixture.NoticeStatusAsync(delivered.Key, delivered.Occurrence));
        fixture.Append(raised with
        {
            Key = fixture.Notice("incident", 'c').Key,
            Change = change,
            ProjectionItem = "incident",
            PredecessorKey = raised.Key,
        });
        Assert.Equal(StatusCodes.Status404NotFound, await fixture.NoticeStatusAsync(delivered.Key, delivered.Occurrence));
        Assert.Equal(StatusCodes.Status200OK, await fixture.NoticeStatusAsync(delivered.Key, occurrence: null));
    }

    [Theory]
    [InlineData("local-network")]
    [InlineData("relay")]
    public async Task AQueuedPhoneNoticeCheckRejectsAnEarlierOccurrenceOfARecurringKey(string networkProfile)
    {
        await using var fixture = new DeliveryRoute(networkProfile: networkProfile);
        await using var phone = new EventFollower(token => fixture.FollowAsync(["incident"], token));
        Assert.False((await phone.NextAsync()).Reset);
        PendingEvent raised = fixture.Notice("incident", 'a') with { ProjectionItem = "incident" };
        fixture.Append(raised);
        EventEnvelope first = await phone.NextEventAsync();
        string earlierOccurrence = Assert.IsType<string>(first.Occurrence);
        Assert.Equal(StatusCodes.Status200OK, await fixture.NoticeStatusAsync(first.Key, earlierOccurrence));

        fixture.Time.Advance(RemoteNoticeRate.Window);
        fixture.Append(raised);
        EventEnvelope recurring = await phone.NextEventAsync();
        string currentOccurrence = Assert.IsType<string>(recurring.Occurrence);
        Assert.Equal(first.Key, recurring.Key);
        Assert.NotEqual(earlierOccurrence, currentOccurrence);
        Assert.Equal(StatusCodes.Status404NotFound, await fixture.NoticeStatusAsync(first.Key, earlierOccurrence));
        Assert.Equal(StatusCodes.Status200OK, await fixture.NoticeStatusAsync(recurring.Key, currentOccurrence));
    }

    [Theory]
    [InlineData("local-network")]
    [InlineData("relay")]
    public async Task RemoteDeliveryBindsToTheAuthenticatedRecipientEvenWhenTheQuerySaysOtherwise(string networkProfile)
    {
        await using var fixture = new DeliveryRoute(networkProfile: networkProfile);
        await using var follower = new EventFollower(token => fixture.FollowAsync(["decision-needed"], token, to: fixture.Estate.BuilderId, kind: "ask"));
        EventStreamItem opening = await follower.NextAsync();
        Assert.Null(opening.Event);
        Assert.Equal(networkProfile, opening.NotificationPath);

        RecordEnvelope own = fixture.Ask(fixture.Estate.OperatorId);
        fixture.Service.DeriveEvents();
        EventEnvelope received = await follower.NextEventAsync();
        Assert.Equal((fixture.Estate.OperatorId, own.Id), (received.To, received.Subject.Id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EachDecisionUsesOneAskSlotOnTheUnfilteredPhoneStream(bool catchUp, bool requests)
    {
        await using var fixture = new DeliveryRoute();
        string principal = fixture.Estate.OperatorId;
        var (observer, problem) = fixture.Service.OpenEvents(null, null, principal);
        Assert.Null(problem);
        Assert.NotNull(observer);
        using var observing = observer.Listen();
        string checkpoint = observer.Cursor;
        string kind = requests ? "request" : "ask";
        var askTimer = TestTiming.Signal();
        fixture.Time.TimerCreated = due => { if (due == TimeSpan.FromSeconds(1)) askTimer.TrySetResult(); };

        RecordEnvelope[] RecordDecisions()
        {
            RecordEnvelope? order = requests ? OperatorRequestTests.Work(fixture.Estate) : null;
            RecordEnvelope[] decisions = Enumerable.Range(1, 4).Select(number => order is null
                ? fixture.Ask(principal)
                : fixture.Estate.Add("operator-request", fixture.Estate.BuilderId, OperatorRequestTests.Body(fixture.Estate, number).ToJsonString(), order.Reference))
                .ToArray();
            fixture.Service.DeriveEvents();
            return decisions;
        }

        RecordEnvelope[]? history = catchUp ? RecordDecisions() : null;
        await using var phone = new EventFollower(token => fixture.FollowAsync(["decision-needed", "incident"], token, catchUp ? checkpoint : null));
        Assert.False((await phone.NextAsync()).Reset);
        Assert.False((await phone.NextAsync()).DeliveryUnavailable);
        if (!catchUp) Assert.Equal(new RemoteNotificationBacklog(0, 0), (await phone.NextAsync()).NotificationBacklog);
        RecordEnvelope[] recorded = history ?? RecordDecisions();

        // The journal really contains both projections for the first delivered decision.
        var journal = fixture.Service.Events(after: checkpoint, filter: new EventFilter(Categories: ["decision-needed"]), principal: principal);
        Assert.Contains(journal.Events, e => e.Kind == kind && e.Subject.Id == recorded[0].Id);
        Assert.Contains(journal.Events, e => e.Kind == "attention" && e.Subject.Id == recorded[0].Id);

        var received = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 3; i++)
        {
            EventEnvelope alert = await phone.NextEventAsync();
            Assert.Equal("decision-needed", alert.Category);
            Assert.True(received.Add(alert.Subject.Id), "A decision already used an ask slot in this delivery.");
        }
        await askTimer.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        fixture.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(received.Add((await phone.NextEventAsync()).Subject.Id));
        Assert.Equal(recorded.Select(record => record.Id).Order(), received.Order());

        if (requests)
        {
            // The queue's unbound Attention summary is a separate notice.
            EventEnvelope queue = Assert.IsType<EventEnvelope>((await phone.NextAsync()).Event);
            Assert.Equal(("attention", "operator-request", null), (queue.Kind, queue.Subject.Type, queue.Subject.Hash));
        }

        // The last ask releases the checkpoint. A later wake must have no second alert for any of the four.
        EventStreamItem drained = await phone.NextAsync();
        Assert.Null(drained.Event);
        Assert.NotEqual(checkpoint, drained.Cursor);
        fixture.Time.Advance(RemoteNoticeRate.Window);
        PendingEvent marker = fixture.Notice("incident", 'a');
        fixture.Append(marker);
        Assert.Equal(marker.Key, (await phone.NextEventAsync()).Key);
        Assert.Null((await phone.NextAsync()).Event);
    }

    [Fact]
    public async Task ABreakthroughKeepsTheHeldCheckpointAndAResumedStreamWakesAtTheEndOfQuietHours()
    {
        await using var fixture = new DeliveryRoute();
        fixture.SetQuiet(Quiet with { Breakthrough = ["decision-needed"] });
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Task firstTimer = fixture.WhenQuietTimerStarts();

        string checkpoint;
        string failure;
        await using (var follower = new EventFollower(token => fixture.FollowAsync(["failed-check", "decision-needed"], token)))
        {
            Assert.False((await follower.NextAsync()).Reset);
            failure = AttentionApiTests.SeedFailure(fixture.Estate);
            fixture.Service.DeriveEvents();
            await firstTimer.WaitAsync(TestTiming.HangTimeout, cancellationToken);

            RecordEnvelope marker = fixture.Ask(fixture.Estate.OperatorId);
            fixture.Service.DeriveEvents();
            EventEnvelope breakthrough = await follower.NextEventAsync();
            Assert.Equal(("decision-needed", marker.Id), (breakthrough.Category, breakthrough.Subject.Id));
            checkpoint = breakthrough.Cursor;
            EventsResponse replay = fixture.Service.Events(after: checkpoint,
                filter: new EventFilter(Categories: ["failed-check"]), principal: fixture.Estate.OperatorId);
            Assert.False(replay.Reset);
            Assert.Contains(replay.Events, envelope => envelope.Subject.Id == failure);
        }

        Task resumedTimer = fixture.WhenQuietTimerStarts();
        await using var resumed = new EventFollower(token => fixture.FollowAsync(["failed-check"], token, checkpoint));
        Assert.False((await resumed.NextAsync()).Reset);
        fixture.Service.DeriveEvents();
        await resumedTimer.WaitAsync(TestTiming.HangTimeout, cancellationToken);

        // Changing only the controlled clock wakes the held delivery, with no further journal event.
        fixture.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(failure, (await resumed.NextEventAsync()).Subject.Id);
    }

    [Fact]
    public async Task TheRouteDeliversAnIncidentBeforeInformationOnTheSameSubjectInQuietHours()
    {
        await using var fixture = new DeliveryRoute();
        fixture.SetQuiet(Quiet);
        Task timer = fixture.WhenQuietTimerStarts();

        await using var follower = new EventFollower(token => fixture.FollowAsync(["incident", "information"], token));
        Assert.Null((await follower.NextAsync()).Event);
        PendingEvent incident = fixture.Notice("incident", 'a');
        PendingEvent information = fixture.Notice("information", 'b');
        fixture.Append(incident, information);
        Assert.Equal(incident.Key, (await follower.NextEventAsync()).Key);

        await timer.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        fixture.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(information.Key, (await follower.NextEventAsync()).Key);
    }

    [Fact]
    public async Task TheRouteDeliversAnIncidentThirtySecondsAfterInformationOnTheSameSubject()
    {
        await using var fixture = new DeliveryRoute();
        await using var follower = new EventFollower(token => fixture.FollowAsync(["incident", "information"], token));
        Assert.Null((await follower.NextAsync()).Event);
        PendingEvent information = fixture.Notice("information", 'a');
        fixture.Append(information);
        Assert.Equal(information.Key, (await follower.NextEventAsync()).Key);

        fixture.Time.Advance(TimeSpan.FromSeconds(30));
        PendingEvent incident = fixture.Notice("incident", 'b');
        fixture.Append(incident);
        Assert.Equal(incident.Key, (await follower.NextEventAsync()).Key);
    }

    [Fact]
    public async Task RemoteStreamIdentifiesReplayedEntriesAndSameTimestampRecurrences()
    {
        await using var fixture = new DeliveryRoute();
        await using var follower = new EventFollower(token => fixture.FollowAsync(["incident"], token));
        string checkpoint = (await follower.NextAsync()).Cursor;
        PendingEvent incident = fixture.Notice("incident", 'a');
        fixture.Append(incident);
        EventEnvelope first = await follower.NextEventAsync();
        Assert.NotNull(first.Occurrence);

        fixture.Append(incident with { Key = fixture.Notice("incident", 'b').Key, Change = "cleared" }, incident);
        (EventSubscription? replay, Problem? refusal) = fixture.Service.OpenEvents(checkpoint, new EventFilter(Categories: ["incident"]), fixture.Estate.OperatorId);
        Assert.Null(refusal);
        Assert.NotNull(replay);
        EventEnvelope[] raised = replay.ReadForRemoteDelivery().Events.Where(e => e.Change == "raised").ToArray();
        Assert.Equal(2, raised.Length);
        Assert.Equal((first.Key, first.At, first.Occurrence), (raised[0].Key, raised[0].At, raised[0].Occurrence));
        Assert.Equal((first.Key, first.At), (raised[1].Key, raised[1].At));
        Assert.NotNull(raised[1].Occurrence);
        Assert.NotEqual(first.Occurrence, raised[1].Occurrence);
    }

    [Fact]
    public async Task AResumedRemoteStreamKeepsItsSuppliedCursorUntilItReadsPastIt()
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        await using var follower = new EventFollower(token => fixture.FollowAsync(["information"], token, checkpoint));

        EventStreamItem opening = await follower.NextAsync();
        Assert.False(opening.Reset);
        Assert.Equal(checkpoint, opening.Cursor);
        EventStreamItem delivery = await follower.NextAsync();
        Assert.False(delivery.DeliveryUnavailable);
        Assert.Equal(checkpoint, delivery.Cursor);
        EventStreamItem initialClear = await follower.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(0, 0), initialClear.NotificationBacklog);
        Assert.Equal(checkpoint, initialClear.Cursor);

        PendingEvent first = fixture.Notice("information", 'a');
        PendingEvent second = fixture.Notice("information", 'b') with { Subject = new("notice", "two") };
        fixture.Append(first, second);
        foreach (PendingEvent notice in new[] { first, second })
        {
            EventEnvelope delivered = await follower.NextEventAsync();
            Assert.Equal(notice.Key, delivered.Key);
            Assert.Equal(checkpoint, delivered.Cursor);
        }

        string advanced = (await follower.NextAsync()).Cursor;
        Assert.NotEqual(checkpoint, advanced);
        var filter = new EventFilter(Categories: ["information"]);
        Assert.Equal(new[] { first.Key, second.Key },
            fixture.Service.Events(after: checkpoint, filter: filter, principal: fixture.Estate.OperatorId).Events.Select(e => e.Key));
        Assert.Empty(fixture.Service.Events(after: advanced, filter: filter, principal: fixture.Estate.OperatorId).Events);
    }

    [Fact]
    public async Task AResumedRemoteStreamKeepsItsCursorAcrossAFilteredJournalPage()
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent[] filtered = Enumerable.Range(0, 256)
            .Select(n => fixture.Notice("incident", 'a') with { Key = "sha256:" + n.ToString("x64", CultureInfo.InvariantCulture) })
            .ToArray();
        PendingEvent visible = fixture.Notice("information", 'f');
        fixture.Append([.. filtered, visible]);
        await using var follower = new EventFollower(token => fixture.FollowAsync(["information"], token, checkpoint));

        Assert.Equal(checkpoint, (await follower.NextAsync()).Cursor);
        Assert.False((await follower.NextAsync()).DeliveryUnavailable);
        EventStreamItem delivered = await follower.NextAsync();
        Assert.Equal(visible.Key, delivered.Event?.Key);
        Assert.Equal(checkpoint, delivered.Cursor);

        EventStreamItem drained = await follower.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(0, 0), drained.NotificationBacklog);
        Assert.NotEqual(checkpoint, drained.Cursor);
    }

    [Fact]
    public async Task AResumedRemoteRoutePacesReplayAndSendsLiveNoticesWhileItDrains()
    {
        await using var fixture = new DeliveryRoute();
        int page = RemoteEventDelivery.CatchUpPerPass;
        PendingEvent[] notices = Enumerable.Range(0, page + 1).Select(n => fixture.Notice("incident", 'a') with
        {
            Key = "sha256:" + n.ToString("x64", CultureInfo.InvariantCulture),
            Subject = new("notice", n.ToString(CultureInfo.InvariantCulture)),
        }).ToArray();
        string checkpoint;
        await using (var follower = new EventFollower(token => fixture.FollowAsync(["incident"], token)))
        {
            checkpoint = (await follower.NextAsync()).Cursor;
            fixture.Append(notices);
            foreach (PendingEvent notice in notices)
                Assert.Equal(notice.Key, (await follower.NextEventAsync()).Key);
        }

        TaskCompletionSource timer = TestTiming.Signal();
        fixture.Time.TimerCreated = due => { if (due == RemoteEventDelivery.CatchUpGap) timer.TrySetResult(); };
        await using var resumed = new EventFollower(token => fixture.FollowAsync(["incident"], token, checkpoint));
        foreach (PendingEvent notice in notices.Take(page))
        {
            EventEnvelope replayed = await resumed.NextEventAsync();
            Assert.Equal(notice.Key, replayed.Key);
            Assert.Equal(checkpoint, replayed.Cursor);
        }

        await timer.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        PendingEvent live = fixture.Notice("incident", 'b');
        fixture.Append(live);
        Assert.Equal(live.Key, (await resumed.NextEventAsync()).Key);

        fixture.Time.Advance(RemoteEventDelivery.CatchUpGap);
        Assert.Equal(notices[^1].Key, (await resumed.NextEventAsync()).Key);
        Assert.NotEqual(checkpoint, (await resumed.NextAsync()).Cursor);
    }

    [Fact]
    public async Task ADeviceResumingUnadmittedHistoryLeavesTheAllowanceForTheLiveDevice()
    {
        await using var fixture = new DeliveryRoute();
        AuthenticatedDevice tablet = fixture.AddDevice();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent[] neverAdmitted = Enumerable.Range(0, RemoteEventDelivery.CatchUpPerPass + 1).Select(n => fixture.Notice("incident", 'a') with
        {
            Key = "sha256:" + n.ToString("x64", CultureInfo.InvariantCulture),
            Subject = new("notice", n.ToString(CultureInfo.InvariantCulture)),
        }).ToArray();
        fixture.Append(neverAdmitted);

        await using (var live = new EventFollower(token => fixture.FollowAsync(["incident"], token)))
        {
            Assert.False((await live.NextAsync()).Reset);
            TaskCompletionSource timer = TestTiming.Signal();
            TaskCompletionSource timerAfterLive = TestTiming.Signal();
            fixture.Time.TimerCreated = due =>
            {
                if (due == RemoteEventDelivery.CatchUpGap && !timer.TrySetResult()) timerAfterLive.TrySetResult();
            };
            await using var resumed = new EventFollower(token => fixture.FollowAsync(["incident"], token, checkpoint, fromDevice: tablet));
            Assert.Equal(checkpoint, (await resumed.NextAsync()).Cursor);
            foreach (PendingEvent historical in neverAdmitted.SkipLast(1))
                Assert.Equal(historical.Key, (await resumed.NextEventAsync()).Key);
            await timer.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

            PendingEvent notice = fixture.Notice("incident", 'b');
            fixture.Append(notice);
            Assert.Equal(notice.Key, (await live.NextEventAsync()).Key);
            Assert.Equal(notice.Key, (await resumed.NextEventAsync()).Key);

            await timerAfterLive.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            fixture.Time.Advance(RemoteEventDelivery.CatchUpGap);
            Assert.Equal(neverAdmitted[^1].Key, (await resumed.NextEventAsync()).Key);
        }

        // A device following alone can still get an initial admission for older notices.
        fixture.Time.Advance(RemoteNoticeRate.Window);
        await using var alone = new EventFollower(token => fixture.FollowAsync(["incident"], token, checkpoint, fromDevice: tablet));
        Assert.Equal(neverAdmitted[0].Key, (await alone.NextEventAsync()).Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectedDevicesDrainOneThreeHundredIncidentCommitAtTheSamePace(bool twoDevices)
    {
        await using var fixture = new DeliveryRoute();
        AuthenticatedDevice tablet = fixture.AddDevice();
        await using var phone = new EventFollower(token => fixture.FollowAsync(["incident"], token));
        await using EventFollower? second = twoDevices
            ? new EventFollower(token => fixture.FollowAsync(["incident"], token, fromDevice: tablet))
            : null;
        EventFollower[] followers = second is null ? [phone] : [phone, second];
        foreach (EventFollower follower in followers)
        {
            Assert.False((await follower.NextAsync()).Reset);
            Assert.False((await follower.NextAsync()).DeliveryUnavailable);
            Assert.Equal(new RemoteNotificationBacklog(0, 0), (await follower.NextAsync()).NotificationBacklog);
        }

        PendingEvent[] burst = fixture.Burst("incident", 300);
        var timers = Channel.CreateUnbounded<bool>();
        fixture.Time.TimerCreated = due => { if (due == RemoteEventDelivery.CatchUpGap) timers.Writer.TryWrite(true); };
        DateTimeOffset appendedAt = fixture.Time.GetUtcNow();
        fixture.Append(burst);

        int allowance = RemoteNoticeRate.BreakthroughsPerWindow;
        int received = 0;
        foreach (PendingEvent[] pass in burst.Take(allowance).Chunk(RemoteEventDelivery.CatchUpPerPass))
        {
            foreach (EventFollower follower in followers)
                foreach (PendingEvent notice in pass)
                    Assert.Equal(notice.Key, (await follower.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);

            received += pass.Length;
            if (received == allowance) break;
            foreach (EventFollower _ in followers)
                await timers.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            fixture.Time.Advance(RemoteEventDelivery.CatchUpGap);
        }

        foreach (EventFollower follower in followers)
        {
            EventStreamItem summary = await follower.NextAsync();
            Assert.Equal(burst.Length - allowance, summary.NotificationBacklog?.CatchUp?["incident"]);
            Assert.NotEqual(follower.Received[0].Cursor, summary.Cursor);
        }
        Assert.Equal(appendedAt + RemoteEventDelivery.CatchUpGap, fixture.Time.GetUtcNow());
        PendingEvent live = fixture.Notice("incident", 'a');
        fixture.Append(live);
        foreach (EventFollower follower in followers)
            Assert.Equal(live.Key, (await follower.NextEventAsync()).Key);
    }

    [Theory]
    [InlineData(256, "failed-check", 12)]
    [InlineData(257, "failed-check", 12)]
    [InlineData(256, "incident", 60)]
    [InlineData(257, "incident", 60)]
    public async Task AConnectedBurstUsesTheSameAllowanceOnEitherSideOfAReadablePage(int count, string category, int allowance)
    {
        await using var fixture = new DeliveryRoute();
        await using var phone = new EventFollower(token => fixture.FollowAsync([category], token));
        string checkpoint = (await phone.NextAsync()).Cursor;
        Assert.False((await phone.NextAsync()).DeliveryUnavailable);
        Assert.Equal(new RemoteNotificationBacklog(0, 0), (await phone.NextAsync()).NotificationBacklog);

        var pace = TestTiming.Signal();
        fixture.Time.TimerCreated = due => { if (due == RemoteEventDelivery.CatchUpGap) pace.TrySetResult(); };
        PendingEvent[] burst = fixture.Burst(category, count);
        fixture.Append(burst);
        for (int i = 0; i < allowance; i++)
        {
            if (count == 257 && i == RemoteEventDelivery.CatchUpPerPass)
            {
                await pace.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                fixture.Time.Advance(RemoteEventDelivery.CatchUpGap);
            }
            Assert.Equal(burst[i].Key, (await phone.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);
        }

        EventStreamItem summarized = await phone.NextAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Null(summarized.Event);
        RemoteNotificationBacklog backlog = Assert.IsType<RemoteNotificationBacklog>(summarized.NotificationBacklog);
        Assert.Equal(category == "incident" ? 0 : count - allowance, backlog.Ordinary);
        Assert.Equal(category == "incident" ? count - allowance : 0, backlog.Breakthrough);
        if (count == 256)
            Assert.Equal(checkpoint, summarized.Cursor);
        else
        {
            Assert.NotEqual(checkpoint, summarized.Cursor);
            Assert.Equal(count - allowance, backlog.CatchUp?[category]);
        }
    }

    [Fact]
    public async Task TheMappedRouteSharesOneLiveAllowanceAcrossThePersonsStreams()
    {
        await using var fixture = new DeliveryRoute();
        AuthenticatedDevice tablet = fixture.AddDevice();
        await using var first = new EventFollower(token => fixture.FollowAsync(["failed-check"], token));
        await using var second = new EventFollower(token => fixture.FollowAsync(["information"], token, fromDevice: tablet));
        foreach (EventFollower follower in new[] { first, second })
        {
            Assert.False((await follower.NextAsync()).Reset);
            Assert.False((await follower.NextAsync()).DeliveryUnavailable);
            Assert.Equal(new RemoteNotificationBacklog(0, 0), (await follower.NextAsync()).NotificationBacklog);
        }

        PendingEvent[] failures = fixture.Burst("failed-check", RemoteNoticeRate.NoticesPerWindow);
        fixture.Append(failures);
        foreach (PendingEvent failure in failures)
            Assert.Equal(failure.Key, (await first.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);

        PendingEvent information = fixture.Notice("information", 'b');
        fixture.Append(information);
        EventStreamItem held = await second.NextAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Null(held.Event);
        Assert.Equal(new RemoteNotificationBacklog(1, 0), held.NotificationBacklog);

        fixture.Time.Advance(RemoteNoticeRate.Window);
        // The journal wake avoids waiting for the stream's real-time keep-alive.
        fixture.Append(fixture.Notice("blocked", 'c'));
        Assert.Equal(information.Key, (await second.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);
    }

    [Fact]
    public async Task ACatchUpSummaryRemainsAfterTheRouteDeliversAnotherNotice()
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent[] history = fixture.Burst("information", 13);
        fixture.Append(history);
        await using var phone = new EventFollower(token => fixture.FollowAsync(["information", "incident"], token, checkpoint));
        Assert.Equal(checkpoint, (await phone.NextAsync()).Cursor);
        Assert.False((await phone.NextAsync()).DeliveryUnavailable);

        foreach (PendingEvent notice in history.Take(12))
            Assert.Equal(notice.Key, (await phone.NextEventAsync()).Key);

        EventStreamItem summary = await phone.NextAsync();
        Assert.Equal(1, summary.NotificationBacklog?.CatchUp?["information"]);
        Assert.NotEqual(checkpoint, summary.Cursor);

        PendingEvent live = fixture.Notice("incident", 'a');
        fixture.Append(live);
        Assert.Equal(live.Key, (await phone.NextEventAsync()).Key);
        EventStreamItem advanced = await phone.NextAsync();
        Assert.NotEqual(summary.Cursor, advanced.Cursor);
        Assert.Null(advanced.NotificationBacklog);
    }

    [Fact]
    public async Task AnArrivalRecentlyAdmittedByAnotherDeviceStaysAheadOfCatchUp()
    {
        await using var fixture = new DeliveryRoute();
        AuthenticatedDevice tablet = fixture.AddDevice();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent[] history = fixture.Burst("incident", RemoteEventDelivery.CatchUpPerPass + 1);
        fixture.Append(history);
        await using var phone = new EventFollower(token => fixture.FollowAsync(["information"], token));
        Assert.False((await phone.NextAsync()).Reset);

        TaskCompletionSource tabletWaiting = TestTiming.Signal();
        TaskCompletionSource tabletReadArrival = TestTiming.Signal();
        using var releaseTablet = new ManualResetEventSlim();
        fixture.Time.TimerCreated = due =>
        {
            if (due != RemoteEventDelivery.CatchUpGap) return;
            if (tabletWaiting.TrySetResult())
                releaseTablet.Wait(TestTiming.HangTimeout);
            else
                tabletReadArrival.TrySetResult();
        };
        await using var resumed = new EventFollower(token => fixture.FollowAsync(["incident", "information"], token, checkpoint, fromDevice: tablet));
        try
        {
            await tabletWaiting.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

            PendingEvent live = fixture.Notice("information", 'a');
            fixture.Append(live);
            Assert.Equal(live.Key, (await phone.NextEventAsync()).Key);
            releaseTablet.Set();

            foreach (PendingEvent notice in history.SkipLast(1))
                Assert.Equal(notice.Key, (await resumed.NextEventAsync()).Key);
            Assert.Equal(live.Key, (await resumed.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);

            await tabletReadArrival.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            fixture.Time.Advance(RemoteEventDelivery.CatchUpGap);
            Assert.Equal(history[^1].Key, (await resumed.NextEventAsync()).Key);
        }
        finally
        {
            releaseTablet.Set();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterJournalPagesSuppressHistoricalStatesBeforeTheRouteSendsThem(bool hasCurrentState)
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent raised = fixture.Notice("information", 'a') with { Subject = new("notice", "resolved") };
        PendingEvent updated = fixture.Notice("information", 'b') with { Subject = new("notice", "updated") };
        PendingEvent latest = updated with { Key = fixture.Notice("information", 'c').Key, Change = "changed" };
        fixture.Append(raised, updated);
        fixture.Append(fixture.Burst("incident", 1_024));
        fixture.Append(raised with { Change = "acknowledged" }, hasCurrentState ? latest : latest with { Change = "cleared" });

        await using var resumed = new EventFollower(token => fixture.FollowAsync(["information"], token, checkpoint, kind: "attention"));
        Assert.Equal(checkpoint, (await resumed.NextAsync()).Cursor);
        Assert.False((await resumed.NextAsync()).DeliveryUnavailable);
        if (hasCurrentState) Assert.Equal(latest.Key, (await resumed.NextAsync()).Event?.Key);
        EventStreamItem drained = await resumed.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(0, 0), drained.NotificationBacklog);
        Assert.NotEqual(checkpoint, drained.Cursor);
    }

    [Fact]
    public async Task SameCategoryProjectionItemsOnOneRecordRemainIndependent()
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent failed = fixture.Notice("failed-check", 'a');
        PendingEvent unknown = fixture.Notice("failed-check", 'b');
        string projection = "attention:" + fixture.Estate.OperatorId + "\n";
        failed = failed with { ProjectionItem = projection + "failed-check:" + failed.Subject.Type + ":" + failed.Subject.Id };
        unknown = unknown with { ProjectionItem = projection + "unknown-check:" + unknown.Subject.Type + ":" + unknown.Subject.Id };
        PendingEvent latest = failed with { Key = fixture.Notice("failed-check", 'c').Key, Change = "changed" };
        fixture.Append(failed, unknown, latest);

        await using var resumed = new EventFollower(token => fixture.FollowAsync(["failed-check"], token, checkpoint));
        Assert.Equal(unknown.Key, (await resumed.NextEventAsync(timeout: TimeSpan.FromSeconds(5))).Key);
        Assert.Equal(latest.Key, (await resumed.NextEventAsync(timeout: TimeSpan.FromSeconds(5))).Key);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("cleared")]
    public async Task LegacyHistoryStillRecognizesItsExactJournalSuccessor(string change)
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent legacy = fixture.Notice("failed-check", 'a');
        PendingEvent independent = fixture.Notice("failed-check", 'b') with { ProjectionItem = "unknown-check" };
        PendingEvent successor = fixture.Notice("failed-check", 'c') with
        {
            Change = change,
            ProjectionItem = "failed-check",
            PredecessorKey = legacy.Key,
        };
        fixture.Append(legacy, independent, successor);
        await using var phone = new EventFollower(token => fixture.FollowAsync(["failed-check"], token, checkpoint));

        Assert.Equal(independent.Key, (await phone.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);
        if (change == "changed")
            Assert.Equal(successor.Key, (await phone.NextEventAsync(timeout: TimeSpan.FromSeconds(10))).Key);
        EventStreamItem next = await phone.NextAsync();
        Assert.Null(next.Event);
        Assert.NotEqual(checkpoint, next.Cursor);
    }

    [Theory]
    [InlineData("blocked", "raised")]
    [InlineData("information", "changed")]
    [InlineData("information", "cleared")]
    public async Task AnIncidentOnlySubscriptionCanReconnectWithoutSkippingTheIncident(string otherCategory, string change)
    {
        await using var fixture = new DeliveryRoute();
        string checkpoint = fixture.Service.Events(principal: fixture.Estate.OperatorId).Cursor;
        PendingEvent incident = fixture.Notice("incident", 'a');
        PendingEvent other = fixture.Notice(otherCategory, 'b') with { Change = change };
        fixture.Append(incident, other);

        // A disconnect before the checkpoint advances must leave the incident available for replay.
        await using (var first = new EventFollower(token => fixture.FollowAsync(["incident"], token, checkpoint)))
        {
            Assert.Equal(checkpoint, (await first.NextAsync()).Cursor);
            Assert.False((await first.NextAsync()).DeliveryUnavailable);
            EventStreamItem delivered = await first.NextAsync();
            Assert.Equal(incident.Key, delivered.Event?.Key);
            Assert.Equal(checkpoint, delivered.Cursor);
        }

        await using var resumed = new EventFollower(token => fixture.FollowAsync(["incident"], token, checkpoint));
        Assert.Equal(checkpoint, (await resumed.NextAsync()).Cursor);
        Assert.False((await resumed.NextAsync()).DeliveryUnavailable);
        Assert.Equal(incident.Key, (await resumed.NextAsync()).Event?.Key);
        EventStreamItem drained = await resumed.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(0, 0), drained.NotificationBacklog);
        Assert.NotEqual(checkpoint, drained.Cursor);
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("withdrawn")]
    public async Task ADecisionNoticeHeldInQuietHoursIsDiscardedIfTheAskCloses(string state)
    {
        await using var fixture = new DeliveryRoute();
        fixture.SetQuiet(Quiet);
        Task timer = fixture.WhenQuietTimerStarts();
        await using var follower = new EventFollower(token => fixture.FollowAsync(["decision-needed"], token, kind: "ask"));
        Assert.Null((await follower.NextAsync()).Event);

        RecordEnvelope held = fixture.Ask(fixture.Estate.OperatorId);
        fixture.Service.DeriveEvents();
        await timer.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        fixture.CloseAsk(held, state);
        fixture.Service.DeriveEvents();

        fixture.Time.Advance(TimeSpan.FromSeconds(5));
        RecordEnvelope next = fixture.Ask(fixture.Estate.OperatorId);
        fixture.Service.DeriveEvents();
        Assert.Equal(next.Id, (await follower.NextEventAsync()).Subject.Id);
    }

    [Fact]
    public async Task AcknowledgingTheAttentionItemMakesTheQueuedAskObsolete()
    {
        await using var fixture = new DeliveryRoute();
        string principal = fixture.Estate.OperatorId;
        await using var phone = new EventFollower(token => fixture.FollowAsync(["decision-needed"], token));
        Assert.False((await phone.NextAsync()).Reset);
        Assert.False((await phone.NextAsync()).DeliveryUnavailable);

        RecordEnvelope ask = fixture.Ask(principal);
        fixture.Service.DeriveEvents();
        EventEnvelope queued = await phone.NextEventAsync();
        Assert.Equal(("ask", ask.Id), (queued.Kind, queued.Subject.Id));
        Assert.Equal(StatusCodes.Status200OK, await fixture.NoticeStatusAsync(queued.Key, queued.Occurrence));

        AttentionNotice mirror = Assert.Single(fixture.Service.AttentionGet(principal).Items, item => item.SubjectId == ask.Id);
        Assert.True(fixture.Service.AttentionAcknowledge(new(principal, mirror.Kind, mirror.SubjectType, mirror.SubjectId, mirror.Revision)).Ok);
        fixture.Service.DeriveEvents();
        Assert.Equal(StatusCodes.Status404NotFound, await fixture.NoticeStatusAsync(queued.Key, queued.Occurrence));
        Assert.Equal(StatusCodes.Status200OK, await fixture.NoticeStatusAsync(queued.Key, occurrence: null));
    }

    [Fact]
    public async Task UnavailableDeliverySaysSoOnTheStreamAndStillDeliversBreakthrough()
    {
        await using var fixture = new DeliveryRoute(person: false);
        await using var follower = new EventFollower(token => fixture.FollowAsync(["incident"], token));
        Assert.Null((await follower.NextAsync()).Event);
        Assert.True((await follower.NextAsync()).DeliveryUnavailable);
        PendingEvent incident = fixture.Notice("incident", 'a');
        fixture.Append(incident);
        Assert.Equal(incident.Key, (await follower.NextEventAsync()).Key);
    }

    [Fact]
    public async Task AStreamWithNoBacklogStartsWithAZeroCountFrame()
    {
        await using var fixture = new DeliveryRoute();
        await using var follower = new EventFollower(token => fixture.FollowAsync(["information"], token));

        EventStreamItem opening = await follower.NextAsync();
        Assert.Null(opening.NotificationBacklog);
        Assert.False(opening.Reset);
        Assert.False((await follower.NextAsync()).DeliveryUnavailable);

        EventStreamItem cleared = await follower.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(0, 0), cleared.NotificationBacklog);
        Assert.NotEmpty(cleared.Cursor);
    }

    [Fact]
    public async Task ARemoteBacklogFrameUsesTheHeldCursorAndClearsAfterTheLastDelivery()
    {
        await using var fixture = new DeliveryRoute();
        await using var follower = new EventFollower(token => fixture.FollowAsync(["information"], token));
        Assert.Null((await follower.NextAsync()).Event);

        PendingEvent[] notices = "0123456789abc".Select(key => fixture.Notice("information", key) with
        {
            Subject = new("notice", key.ToString()),
        }).ToArray();
        fixture.Append(notices);
        EventEnvelope first = await follower.NextEventAsync();
        Assert.Equal(notices[0].Key, first.Key);
        foreach (PendingEvent notice in notices.Skip(1).Take(11))
            Assert.Equal(notice.Key, (await follower.NextEventAsync()).Key);

        EventStreamItem held = await follower.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(1, 0), held.NotificationBacklog);
        Assert.Equal(first.Cursor, held.Cursor);
        fixture.Time.Advance(RemoteNoticeRate.Window);
        fixture.Append(fixture.Notice("information", 'd') with { Change = "cleared" });
        Assert.Equal(notices[^1].Key, (await follower.NextEventAsync()).Key);
        EventStreamItem drained = await follower.NextAsync();
        Assert.Equal(new RemoteNotificationBacklog(0, 0), drained.NotificationBacklog);
        EventsResponse replay = fixture.Service.Events(after: drained.Cursor,
            filter: new EventFilter(Categories: ["information"]), principal: fixture.Estate.OperatorId);
        Assert.False(replay.Reset);
        Assert.Empty(replay.Events);
    }

    [Theory]
    [InlineData(true, "local-network")]
    [InlineData(false, "local-network")]
    [InlineData(true, "relay")]
    public async Task OnlyTheRaisedMissOnTheMappedRouteClearsTheSilentDeliveryObserver(bool raised, string networkProfile)
    {
        JsonObject flow = FlowFixture.Song();
        flow["steps"]![0]!["when"] = new JsonObject
        {
            ["at"] = new JsonObject { ["time"] = "2026-10-16T16:00:00Z" },
            ["deadline"] = "PT1H",
            ["remindBefore"] = new JsonArray(),
        };
        using var run = new FlowFixture(flow);
        await using var fixture = new DeliveryRoute(policies: run.Policies, now: new DateTimeOffset(2026, 10, 16, 15, 59, 59, TimeSpan.Zero),
            networkProfile: networkProfile);
        string principal = run.Estate.OperatorId;
        string before = fixture.Service.AttentionGet(principal).EventsCursor!;
        fixture.Time.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromSeconds(1)));
        fixture.Service.DeriveEvents();
        fixture.Time.Advance(TimeSpan.FromMinutes(6));
        Assert.Contains(fixture.Service.AttentionGet(principal).Items, item => item is { SubjectType: "observer", State: "silent" });

        EventEnvelope miss = Assert.Single(fixture.Service.Events(after: before, principal: principal,
            filter: new EventFilter(Kinds: ["due"])).Events, item => item.Subject.Type == "reminder-missed");
        if (!raised)
        {
            // Isolate the route's read side from a real correction, which would itself retire the silent observer.
            before = miss.Cursor;
            fixture.Append(new PendingEvent(miss.Key, miss.Kind, "cleared", miss.Subject, miss.Sources, miss.To, miss.Category, true, []));
        }

        await using var follower = new EventFollower(token => fixture.FollowAsync(["blocked"], token, before, kind: "due"));
        EventEnvelope delivered = await follower.NextEventAsync();
        Assert.Equal(miss.Key, delivered.Key);
        Assert.Equal(raised ? "raised" : "cleared", delivered.Change);
        // The new checkpoint follows the due frame and any observation from writing it.
        EventStreamItem checkpoint = await follower.NextAsync();
        Assert.Null(checkpoint.Event);
        Assert.NotEqual(delivered.Cursor, checkpoint.Cursor);
        fixture.Service.DeriveEvents();
        Assert.Equal(!raised, fixture.Service.AttentionGet(principal).Items.Any(item => item is { SubjectType: "observer", State: "silent" }));
    }

    /// <summary>Exercises the mapped route and a real journal without a socket, beginning after device authentication.</summary>
    private sealed class DeliveryRoute : IAsyncDisposable
    {
        private static readonly string[] DecisionEffects = ["Continue."];
        private readonly ServiceProvider services = new ServiceCollection().AddLogging().AddRouting().BuildServiceProvider();
        private readonly RouteEndpoint endpoint;
        private readonly RouteEndpoint noticeEndpoint;
        private readonly AuthenticatedDevice device;
        private readonly bool ownsEstate;

        public DeliveryRoute(bool person = true, PolicyFixture? policies = null, DateTimeOffset? now = null, string networkProfile = "local-network")
        {
            ownsEstate = policies is null;
            Estate = policies?.Estate ?? new TestEstate(3);
            Service = EstateService.Open(Estate.Root);
            Time = new ManualTime(now ?? new DateTimeOffset(2026, 10, 13, 12, 0, 55, TimeSpan.Zero));
            DeviceStanding authority = Admit(Estate.OperatorId, policies, networkProfile);
            DeviceStanding standing = person ? authority : Admit(Estate.BuilderId, policies, networkProfile);
            device = new(standing.Identity, standing.Principal, standing.PublicKey, LocalNetwork: true) { NetworkProfile = networkProfile };

            Service.EnableEvents(Estate.Root, Time);
            var host = (DaemonHost)Activator.CreateInstance(typeof(DaemonHost), BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
                args: [Service, Path.Combine(Estate.Root, "test-endpoint"), Estate.Root, new DaemonOptions { Time = Time }, null, null], culture: null)!;
            var routes = new MemoryRoutes(services);
            EventRoutes.Map(routes, host);
            endpoint = Assert.Single(routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>(), e => e.RoutePattern.RawText == "/v1/events");
            noticeEndpoint = Assert.Single(routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>(), e => e.RoutePattern.RawText == "/v1/events/{key}");
        }

        public TestEstate Estate { get; }
        public EstateService Service { get; }
        public ManualTime Time { get; }

        public AuthenticatedDevice AddDevice()
        {
            DeviceStanding standing = Admit(Estate.OperatorId, policies: null);
            return new(standing.Identity, standing.Principal, standing.PublicKey, LocalNetwork: true);
        }

        private DeviceStanding Admit(string principal, PolicyFixture? policies, string profile = "local-network")
        {
            const string note = "Fixture admission.";
            WriteOutcome created = Service.DeviceCreate(new(principal, "Remote fixture", "file", [profile]));
            Assert.True(created.Ok, created.Problem?.Message);
            string identity = created.Written!.Id;
            if (policies is null)
            {
                WriteOutcome admitted = Service.DeviceAdmit(new(identity, Estate.OperatorId, note));
                Assert.True(admitted.Ok, admitted.Problem?.Message);
            }
            else
            {
                policies.Add("admission", new JsonObject { ["principal"] = principal, ["status"] = "admitted", ["note"] = note },
                    subject: Estate.Load().ById[identity].Reference);
            }
            return Service.Standing(identity)!;
        }

        public RecordEnvelope Ask(string to, RecordReference? subject = null) => Estate.Add("ask", Estate.BuilderId, JsonSerializer.Serialize(new
        {
            to, question = "Approve the test?", recommendation = "Review the test.", consequence = "The test waits.", state = "open",
        }), subject);

        public void CloseAsk(RecordEnvelope ask, string state)
        {
            if (state == "withdrawn")
            {
                var body = System.Text.Json.Nodes.JsonNode.Parse(ask.Body.GetRawText())!.AsObject();
                body["state"] = "withdrawn";
                Estate.Add("ask", ask.By, body.ToJsonString(), supersedes: ask.Id);
            }
            else
            {
                Estate.Add("decision", Estate.OperatorId, JsonSerializer.Serialize(new
                {
                    title = "Continue the work", statement = "Continue.", summary = "The operator reviewed the question.",
                    synthesis = "Continue the work.", effects = DecisionEffects, affects = Array.Empty<string>(),
                    decidedBy = Estate.OperatorId, decidedAt = ask.At, stake = "low", notAuthorized = Array.Empty<string>(), answers = new[] { ask.Id },
                }));
            }
        }

        public void SetQuiet(QuietHoursSetting quiet)
        {
            WriteOutcome preference = Service.CommunicationSet(new(Estate.OperatorId, "person", new CommunicationValues { QuietHours = quiet }, Estate.OperatorId));
            Assert.True(preference.Ok, preference.Problem?.Message);
        }

        public Task WhenQuietTimerStarts()
        {
            TaskCompletionSource timer = TestTiming.Signal();
            Time.TimerCreated = due => { if (due == TimeSpan.FromSeconds(5)) timer.TrySetResult(); };
            return timer.Task;
        }

        public PendingEvent Notice(string category, char key) => new("sha256:" + new string(key, 64), "attention", "raised",
            new("estate", Estate.Estate.Id, Estate.Estate.ComputedHash), [], device.Principal, category, true, []);

        public PendingEvent[] Burst(string category, int count) => Enumerable.Range(0, count).Select(n => Notice(category, 'a') with
        {
            Key = "sha256:" + n.ToString("x64", CultureInfo.InvariantCulture),
            Subject = new("notice", n.ToString(CultureInfo.InvariantCulture)),
        }).ToArray();

        public void Append(params PendingEvent[] entries)
        {
            var journal = Assert.IsType<EventJournal>(typeof(EstateService).GetField("journal", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Service));
            journal.Commit(RecordParser.FormatTimestamp(Time.GetUtcNow()), entries, [], [], [], []);
        }

        public async Task<int> NoticeStatusAsync(string key, string? occurrence)
        {
            var context = new DefaultHttpContext { RequestServices = services, RequestAborted = TestContext.Current.CancellationToken };
            context.Request.Method = "GET";
            context.Request.Path = "/v1/events/" + key;
            context.Request.RouteValues["key"] = key;
            if (occurrence is not null) context.Request.QueryString = QueryString.Create("occurrence", occurrence);
            context.Items[RequestAuthenticator.DeviceItem] = device;
            using var output = new MemoryStream();
            context.Response.Body = output;
            await noticeEndpoint.RequestDelegate!(context);
            return context.Response.StatusCode;
        }

        public async IAsyncEnumerable<EventStreamItem> FollowAsync(string[] categories, [EnumeratorCancellation] CancellationToken cancellationToken,
            string? after = null, string? to = null, string? kind = null, AuthenticatedDevice? fromDevice = null)
        {
            var context = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
            context.Request.Method = "GET";
            context.Request.Path = "/v1/events";
            var query = new List<KeyValuePair<string, string?>> { new("delivery", "remote") };
            query.AddRange(categories.Select(category => new KeyValuePair<string, string?>("category", category)));
            if (after is not null) query.Add(new("after", after));
            if (to is not null) query.Add(new("to", to));
            if (kind is not null) query.Add(new("kind", kind));
            context.Request.QueryString = QueryString.Create(query);
            context.Request.Headers.Accept = EventVocabulary.StreamMediaType;
            context.Items[RequestAuthenticator.DeviceItem] = fromDevice ?? device;
            var body = new Pipe();
            using var output = body.Writer.AsStream(leaveOpen: true);
            context.Response.Body = output;

            Task serve = ServeAsync();
            try
            {
                using var reader = new StreamReader(body.Reader.AsStream());
                string? cursor = null;
                string? kindName = null;
                EventEnvelope? envelope = null;
                bool? unavailable = null;
                RemoteNotificationBacklog? backlog = null;
                while (await reader.ReadLineAsync(cancellationToken) is string line)
                {
                    Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
                    if (line.StartsWith("id: ", StringComparison.Ordinal)) cursor = line[4..];
                    else if (line.StartsWith("event: ", StringComparison.Ordinal)) kindName = line[7..];
                    else if (line.StartsWith("data: ", StringComparison.Ordinal))
                    {
                        if (kindName == "remote-delivery") unavailable = bool.Parse(line[6..]);
                        else if (kindName == "remote-backlog") backlog = JsonSerializer.Deserialize<RemoteNotificationBacklog>(line[6..], ProtocolJson.Options);
                        else if (kindName != "reset") envelope = JsonSerializer.Deserialize<EventEnvelope>(line[6..], ProtocolJson.Options);
                    }
                    else if (line.Length == 0 && cursor is not null)
                    {
                        yield return new EventStreamItem(cursor, envelope, kindName == "reset")
                        {
                            DeliveryUnavailable = unavailable,
                            NotificationBacklog = backlog,
                            NotificationPath = context.Response.Headers[EventVocabulary.RemotePathHeader].ToString(),
                        };
                        backlog = null;
                        cursor = null;
                        kindName = null;
                        envelope = null;
                        unavailable = null;
                    }
                }
            }
            finally
            {
                await serve;
            }

            async Task ServeAsync()
            {
                try { await endpoint.RequestDelegate!(context); }
                finally { await body.Writer.CompleteAsync(); }
            }

        }

        public async ValueTask DisposeAsync()
        {
            Service.Dispose();
            if (ownsEstate) Estate.Dispose();
            await services.DisposeAsync();
        }

        private sealed class MemoryRoutes(IServiceProvider services) : IEndpointRouteBuilder
        {
            public IServiceProvider ServiceProvider => services;
            public ICollection<EndpointDataSource> DataSources { get; } = [];
            public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
        }
    }
}
