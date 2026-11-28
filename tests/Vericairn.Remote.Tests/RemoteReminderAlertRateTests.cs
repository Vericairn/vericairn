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
        AttentionNotice[] due = Enumerable.Range(1, limit + 1).Select(Due).ToArray();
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

            clock.Now += EventVocabulary.RemoteNoticeWindow;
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
        AttentionNotice[] due = Enumerable.Range(1, limit + 1).Select(Due).ToArray();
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

            var restarted = new LocalNetworkConnections(home.FullName, keys);
            Assert.Equal([sent], restarted.LoadPhoneAlertTimes(connection));
            RuntimeConnection replaced = connection with { Id = Ulid.NewUlid().Value, Device = Ulid.NewUlid().Value };
            Assert.Equal([sent], restarted.LoadPhoneAlertTimes(replaced));
            Assert.Equal([sent.AddSeconds(1)], restarted.LoadPhoneAlertTimes(replaced, breakthrough: true));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection with { Principal = estate.BuilderId }, breakthrough: true));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection with { Principal = estate.BuilderId }));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection with { Estate = Ulid.NewUlid().Value }));
            restarted.SignOut();
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection));
            Assert.Empty(restarted.LoadPhoneAlertTimes(connection, breakthrough: true));
        }
        finally { home.Delete(recursive: true); }
    }

    private static string Key(int id) => $"sha256:{id:x64}";

    private static AttentionNotice Due(int id) => new("information", "Supervised step", "Exact UTC window",
        "reminder", "2026-11-23T18:00:00Z", "Inspect", "reminder", Key(id), Key(id))
    {
        Reminder = new("occurrence", "reminder-start", "2026-11-23T18:00:00Z", "2026-11-23T19:00:00Z", "UTC", "2026-11-23T18:00:00Z",
            Key(id), true, ["2026-11-23T18:00:00Z"]),
    };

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
        public DateTimeOffset Now { get; set; } = new(2026, 11, 23, 19, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
