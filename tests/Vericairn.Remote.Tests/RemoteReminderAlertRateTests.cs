// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Threading.Channels;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteReminderAlertRateTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task ReminderCatchUpAndLiveAlertsShareThePersonsAllowanceAcrossRestart()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var clock = new TestClock();
        var opened = Channel.CreateUnbounded<ChannelWriter<EventStreamItem>>();
        connections.NotificationStream = (_, _, _, token) =>
        {
            var stream = Channel.CreateUnbounded<EventStreamItem>();
            opened.Writer.TryWrite(stream.Writer);
            return stream.Reader.ReadAllAsync(token);
        };

        int limit = EventVocabulary.RemoteNoticesPerWindow;
        AttentionNotice[] due = Enumerable.Range(1, limit + 1).Select(id => Due(id)).ToArray();
        connections.NotificationAttention = Attention(due);

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var first = new RemoteViewModel(connections, clock, presenter);
            await first.RefreshCommand.ExecuteAsync();
            ChannelWriter<EventStreamItem> live = await NextWatchAsync();
            foreach (AttentionNotice reminder in due.Take(limit))
                Assert.Equal(reminder.Reminder!.EventKey, await presenter.NextAsync());
            Assert.Equal(0, presenter.Posted.Reader.Count);
            string overflow = due[^1].Reminder!.EventKey;
            Assert.Contains(first.Attention, row => row.Notice?.Reminder?.EventKey == overflow);

            await live.WriteAsync(new("held", Event(limit + 2, "information")));
            await live.WriteAsync(new("held", Event(limit + 3, "incident")));
            Assert.Equal(Key(limit + 3), await presenter.NextAsync());
            Assert.Equal(0, presenter.Posted.Reader.Count);
            first.Selected = null;

            var newPresenter = new TestPresenter();
            var restarted = new RemoteViewModel(connections, clock, newPresenter);
            connections.NotificationAttention = Attention([Due(limit + 4)]);
            await restarted.RefreshCommand.ExecuteAsync();
            live = await NextWatchAsync();
            await live.WriteAsync(new("expired", Reset: true));
            live = await NextWatchAsync();
            Assert.Equal(0, newPresenter.Posted.Reader.Count);

            clock.Elapse(EventVocabulary.RemoteNoticeWindow);
            await live.WriteAsync(new("open", Event(limit + 5, "information")));
            Assert.Equal(Key(limit + 5), await newPresenter.NextAsync());
            restarted.Selected = null;
            return true;
        });

        AttentionResponse Attention(IReadOnlyList<AttentionNotice> items) => new(phone.Principal, "2026-11-23T19:00:00Z", items)
        {
            EventsCursor = "current",
        };

        EventEnvelope Event(int id, string category) => new(EventVocabulary.Format, Key(id), "held", "attention", "raised",
            "2026-11-23T19:00:00Z", new("test-subject", Key(id)), [], phone.Principal, category);

        Task<ChannelWriter<EventStreamItem>> NextWatchAsync() =>
            opened.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CatchUpClaimsMissedAndNewestRemindersBeforeOlderInformation()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var clock = new TestClock();
        var opened = Channel.CreateUnbounded<ChannelWriter<EventStreamItem>>();
        connections.NotificationStream = (_, _, _, token) =>
        {
            var stream = Channel.CreateUnbounded<EventStreamItem>();
            opened.Writer.TryWrite(stream.Writer);
            return stream.Reader.ReadAllAsync(token);
        };

        int limit = EventVocabulary.RemoteNoticesPerWindow;
        AttentionNotice[] information = Enumerable.Range(1, limit)
            .Select(id => Due(id, due: $"2026-11-23T18:{id:00}:00Z")).ToArray();
        // All information reminders are newer; the missed reminder still claims the first ordinary slot.
        AttentionNotice missed = Due(99, "reminder-missed", "2026-11-23T18:00:00Z");
        missed = missed with { Reminder = missed.Reminder! with { Opening = "2026-11-23T17:30:00Z", Closing = missed.Reminder!.Due } };
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [.. information, missed]) { EventsCursor = "current" };

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                ChannelWriter<EventStreamItem> stream = await opened.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(Key(99), await presenter.NextAsync());
                for (int id = limit; id > 1; id--)
                    Assert.Equal(Key(id), await presenter.NextAsync());
                Assert.Equal(0, presenter.Posted.Reader.Count);
                Assert.Contains(model.Attention, row => row.Notice?.Reminder?.EventKey == Key(1));

                clock.Now += TimeSpan.FromMinutes(10);
                EventEnvelope retried = LiveEvent(phone, 1, "information") with
                {
                    Kind = "due",
                    Subject = new("reminder-start", "occurrence-1"),
                };
                await stream.WriteAsync(new("current", retried));
                await stream.WriteAsync(new("current", LiveEvent(phone, 100, "incident")));
                Assert.Equal(Key(1), await presenter.NextAsync());
                Assert.Equal(Key(100), await presenter.NextAsync());
                Assert.Single(model.Notifications, item => item.Key == Key(1));

                await stream.WriteAsync(new("expired", Reset: true));
                _ = await opened.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(0, presenter.Posted.Reader.Count);
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Fact]
    public async Task CatchUpKeepsUrgentAndNewestRowsWhenTheNotificationsListFills()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var watchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) =>
        {
            watchStarted.TrySetResult();
            return stream.Reader.ReadAllAsync(token);
        };

        AttentionNotice[] information = Enumerable.Range(1, 36)
            .Select(id => Due(id, due: $"2026-11-23T18:{id:00}:00Z")).ToArray();
        AttentionNotice missed = Due(99, "reminder-missed", "2026-11-23T18:45:00Z");
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [.. information, missed])
        {
            EventsCursor = "current",
        };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                await watchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                string[] expected = [Key(99), .. Enumerable.Range(6, 31).Reverse().Select(Key)];
                Assert.Equal(expected, model.Notifications.Select(item => item.Key));
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Fact]
    public async Task ReminderCatchUpIsBoundedWhenAllCategoriesBreakThrough()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var quiet = new QuietHoursSetting("UTC", [new(["mon"], "18:00", "22:00")], EventVocabulary.Categories);
        estate.Add("communication-setting", estate.OperatorId, JsonSerializer.Serialize(new
        {
            scope = "person",
            recipient = estate.OperatorId,
            values = new { quietHours = quiet },
        }, ProtocolJson.Options));
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var clock = new TestClock();
        var watchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) =>
        {
            watchStarted.TrySetResult();
            return stream.Reader.ReadAllAsync(token);
        };

        int limit = EventVocabulary.RemoteBreakthroughNoticesPerWindow;
        AttentionNotice[] due = Enumerable.Range(1, limit + 1).Select(id => Due(id)).ToArray();
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", due) { EventsCursor = "current" };

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var view = new RemoteViewModel(connections, clock, presenter);
            await view.RefreshCommand.ExecuteAsync();
            await watchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(limit, presenter.Posted.Reader.Count);
            Assert.Contains(view.Attention, row => row.Notice?.Reminder?.EventKey == due[^1].Reminder!.EventKey);
            view.Selected = null;
            return true;
        });
    }

    [Theory]
    [InlineData(50)]
    [InlineData(150)]
    [InlineData(2000)]
    public async Task AnEarlyRuntimeBatchWaitsForItsPhoneAllowance(int millisecondsEarly)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var clock = new TestClock();
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                int limit = EventVocabulary.RemoteNoticesPerWindow;
                for (int id = 1; id <= limit; id++)
                {
                    await stream.Writer.WriteAsync(new("first", LiveEvent(phone, id, "information")));
                    Assert.Equal(Key(id), await presenter.NextAsync());
                }

                TimeSpan early = TimeSpan.FromMilliseconds(millisecondsEarly);
                clock.Elapse(EventVocabulary.RemoteNoticeWindow - early);
                for (int id = 101; id < 101 + limit; id++)
                    await stream.Writer.WriteAsync(new("early", LiveEvent(phone, id, "blocked")));
                await stream.Writer.WriteAsync(new("second", LiveEvent(phone, 200, "incident")));
                Assert.Equal(Key(200), await presenter.NextAsync());
                Assert.DoesNotContain(connections.LoadPhoneAlertTimes(phone), at => at == clock.Now);
                Assert.Equal("second", connections.LoadNotificationCheckpoint(phone));

                clock.Elapse(early);
                for (int id = 101; id < 101 + limit; id++)
                    Assert.Equal(Key(id), await presenter.NextAsync());
                Assert.Equal("second", connections.LoadNotificationCheckpoint(phone));
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQueuedLiveMissChecksCurrentAttentionWhenItsPhoneSlotFrees(bool acknowledged)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", []) { EventsCursor = "current" };
        var clock = new TestClock();
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                int limit = EventVocabulary.RemoteNoticesPerWindow;
                for (int id = 1; id <= limit; id++)
                {
                    await stream.Writer.WriteAsync(new("first", LiveEvent(phone, id, "information")));
                    Assert.Equal(Key(id), await presenter.NextAsync());
                }

                clock.Elapse(EventVocabulary.RemoteNoticeWindow - TimeSpan.FromSeconds(2));
                AttentionNotice missed = Due(99, "reminder-missed", "2026-11-23T18:30:00Z");
                connections.NotificationAttention = connections.NotificationAttention with { Items = [missed] };
                await stream.Writer.WriteAsync(new("missed", LiveEvent(phone, 99, "blocked") with
                {
                    Kind = "due",
                    Subject = new("reminder-missed", "occurrence-99"),
                }));
                await stream.Writer.WriteAsync(new("next", LiveEvent(phone, 100, "information")));
                await stream.Writer.WriteAsync(new("sentinel", LiveEvent(phone, 200, "incident")));
                Assert.Equal(Key(200), await presenter.NextAsync());
                Assert.Contains(model.Notifications, item => item.Key == Key(99));
                Assert.Equal("sentinel", connections.LoadNotificationCheckpoint(phone));

                if (acknowledged)
                    connections.NotificationAttention = connections.NotificationAttention with
                    {
                        Items = [missed with { AcknowledgedAt = "2026-11-23T19:01:58Z" }],
                    };

                // Advance the phone allowance without any new frame from the runtime.
                clock.Elapse(TimeSpan.FromSeconds(2));
                if (!acknowledged) Assert.Equal(Key(99), await presenter.NextAsync());
                Assert.Equal(Key(100), await presenter.NextAsync());
                Assert.Equal(acknowledged ? 0 : 1, model.Notifications.Count(item => item.Key == Key(99)));
                Assert.Equal("sentinel", connections.LoadNotificationCheckpoint(phone));
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Theory]
    [InlineData("load")]
    [InlineData("resume")]
    [InlineData("system")]
    public async Task BackwardClockChangesClampAtObservationBeforeNoticesArrive(string observedBy)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var clock = new TestClock();
        var opened = Channel.CreateUnbounded<ChannelWriter<EventStreamItem>>();
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", []) { EventsCursor = "current" };
        connections.NotificationStream = (_, _, _, token) =>
        {
            var stream = Channel.CreateUnbounded<EventStreamItem>();
            opened.Writer.TryWrite(stream.Writer);
            return stream.Reader.ReadAllAsync(token);
        };

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                ChannelWriter<EventStreamItem> stream = await OpenedAsync();
                int limit = EventVocabulary.RemoteNoticesPerWindow;
                for (int id = 1; id <= limit; id++)
                {
                    await stream.WriteAsync(new("first", LiveEvent(phone, id, "information")));
                    Assert.Equal(Key(id), await presenter.NextAsync());
                }

                await stream.WriteAsync(new("first", LiveEvent(phone, 90, "incident")));
                Assert.Equal(Key(90), await presenter.NextAsync());
                clock.Now -= TimeSpan.FromHours(6);
                switch (observedBy)
                {
                    case "load":
                        model.Selected = null;
                        model = new RemoteViewModel(connections, clock, presenter);
                        // A launch without runtime access must already have clamped the saved allowances.
                        Assert.All(connections.LoadPhoneAlertTimes(phone), at => Assert.Equal(clock.Now, at));
                        Assert.Equal(clock.Now, Assert.Single(connections.LoadPhoneAlertTimes(phone, breakthrough: true)));
                        await model.RefreshCommand.ExecuteAsync();
                        stream = await OpenedAsync();
                        break;
                    case "resume":
                        model.ResumeNotifications();
                        break;
                    default:
                        model.ObserveNotificationClockChange();
                        break;
                }

                Assert.Equal(limit, connections.LoadPhoneAlertTimes(phone).Count);
                Assert.All(connections.LoadPhoneAlertTimes(phone), at => Assert.Equal(clock.Now, at));
                Assert.Equal(clock.Now, Assert.Single(connections.LoadPhoneAlertTimes(phone, breakthrough: true)));

                clock.Elapse(TimeSpan.FromHours(3));
                await stream.WriteAsync(new("after-correction", LiveEvent(phone, 91, "blocked")));
                await stream.WriteAsync(new("after-correction", LiveEvent(phone, 92, "incident")));
                Assert.Equal(Key(91), await presenter.NextAsync());
                Assert.Equal(Key(92), await presenter.NextAsync());
                return true;
            }
            finally { model.Selected = null; }
        });

        Task<ChannelWriter<EventStreamItem>> OpenedAsync() =>
            opened.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PhoneAllowanceStorageIsScopedToTheEstateAndPersonAndClearedOnSignOut()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var fake = new FakeConnections(estate.Root);
        RuntimeConnection connection = await fake.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-allowance-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            var original = new LocalNetworkConnections(home.FullName, keys);
            DateTimeOffset sent = new TestClock().Now;
            original.SavePhoneAlertTimes(connection, [sent]);
            original.SavePhoneAlertTimes(connection, [sent.AddSeconds(1)], breakthrough: true);
            var queued = new RemotePendingPhoneAlert(Key(1), "queued-occurrence", "information", null, JournalOccurrence: true);
            original.SavePendingPhoneAlerts(connection, [queued]);

            var restarted = new LocalNetworkConnections(home.FullName, keys);
            Assert.Equal([sent], restarted.LoadPhoneAlertTimes(connection));
            RuntimeConnection replaced = connection with { Id = Ulid.NewUlid().Value, Device = Ulid.NewUlid().Value };
            Assert.Equal([sent], restarted.LoadPhoneAlertTimes(replaced));
            Assert.Equal([sent.AddSeconds(1)], restarted.LoadPhoneAlertTimes(replaced, breakthrough: true));
            Assert.Equal([queued], restarted.LoadPendingPhoneAlerts(connection));
            Assert.Empty(restarted.LoadPendingPhoneAlerts(replaced));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection with { Principal = estate.BuilderId }, breakthrough: true));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection with { Principal = estate.BuilderId }));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection with { Estate = Ulid.NewUlid().Value }));
            restarted.SignOut();
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection, breakthrough: true));
            Assert.Empty(restarted.LoadPendingPhoneAlerts(connection));
        }
        finally { home.Delete(recursive: true); }
    }

    private static EventEnvelope LiveEvent(RuntimeConnection phone, int id, string category) => new(EventVocabulary.Format,
        Key(id), "held", "attention", "raised", "2026-11-23T19:00:00Z", new("test-subject", Key(id)), [], phone.Principal, category);

    private static string Key(int id) => $"sha256:{id:x64}";

    private static AttentionNotice Due(int id, string kind = "reminder-start", string due = "2026-11-23T18:00:00Z")
    {
        bool missed = kind == "reminder-missed";
        return new(missed ? "blocker" : "information", "Supervised step", "Exact UTC window",
            missed ? "missed" : "reminder", due, "Inspect", "reminder", Key(id), Key(id))
        {
            Reminder = new($"occurrence-{id}", kind, "2026-11-23T18:00:00Z", "2026-11-23T18:30:00Z", "UTC", due, Key(id), true, [due]),
        };
    }

    private sealed class TestPresenter : IRemoteNotificationPresenter
    {
        public Channel<string> Posted { get; } = Channel.CreateUnbounded<string>();
        public Task<string> NextAsync() => Posted.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public void RequestPermission() { }
        public void Show(RemoteNotificationTap tap) => Posted.Writer.TryWrite(tap.Key);
        public void Clear() { }
    }

    private sealed class TestClock : TimeProvider
    {
        private readonly ClientClock timers = new();
        public DateTimeOffset Now { get; set; } = new(2026, 11, 23, 19, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            timers.CreateTimer(callback, state, dueTime, period);
        public void Elapse(TimeSpan elapsed)
        {
            Now += elapsed;
            timers.Elapse(elapsed);
        }
    }
}
