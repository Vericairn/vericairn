// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;
using Vericairn.TestSupport;

namespace Vericairn.Remote.Tests;

public sealed class RemoteNotificationResumeTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task HeldCheckpointSurvivesPreferenceSaveAccountSwitchAndRestart()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.Kept.Add(account with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId });
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        var opened = Channel.CreateUnbounded<OpenedWatch>();
        connections.NotificationStream = (connection, after, _, token) =>
        {
            var arrivals = Channel.CreateUnbounded<EventStreamItem>();
            opened.Writer.TryWrite(new(connection.Id, after, arrivals.Writer));
            return arrivals.Reader.ReadAllAsync(token);
        };

        await fixture.UiAsync(async () =>
        {
            var original = new RemoteViewModel(connections);
            await original.RefreshCommand.ExecuteAsync();
            OpenedWatch watch = await OpenedAsync(opened);
            var following = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            original.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(original.NotificationMessage) && original.NotificationMessage == "Following local-network notifications.")
                    following.TrySetResult();
            };
            await watch.Arrivals.WriteAsync(new("held-checkpoint"));
            await following.Task.WaitAsync(TimeSpan.FromSeconds(5));

            original.NotificationPrivacy = "Show category";
            await original.SaveNotificationPreferencesCommand.ExecuteAsync();
            watch = await OpenedAsync(opened);
            Assert.Equal("held-checkpoint", watch.After);

            original.Selected = original.Estates[1];
            await original.RefreshCommand.ExecuteAsync();
            original.Selected = original.Estates[0];
            await original.RefreshCommand.ExecuteAsync();
            watch = await OpenedAsync(opened);
            Assert.Equal(account.Id, watch.Account);
            Assert.Equal("held-checkpoint", watch.After);
            original.Selected = null;

            var restarted = new RemoteViewModel(connections);
            var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            restarted.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(restarted.Notifications) && restarted.Notifications.Count > 0) delivered.TrySetResult();
            };
            await restarted.RefreshCommand.ExecuteAsync();
            watch = await OpenedAsync(opened);
            Assert.Equal("held-checkpoint", watch.After);
            await watch.Arrivals.WriteAsync(new("held-checkpoint", Notice("held-event", account)));
            await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("held-event", Assert.Single(restarted.Notifications).Key);
            restarted.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task PhoneTapRetrievesTheEventUnderTheRecipientAfterRestart()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection first = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        RuntimeConnection second = first with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId };
        connections.Kept.Add(second);
        connections.SaveNotificationPreferences(first, new("Private", ["information"]));
        connections.SaveNotificationPreferences(second, new("Private", ["information"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        string key = "sha256:" + new string('e', 64);
        EventEnvelope notice = Notice(key, second);
        connections.EventToRetrieve = notice;
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var previous = new RemoteViewModel(connections, presenter: presenter) { Selected = null };
            previous.Selected = previous.Estates[1];
            await previous.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new(notice.Cursor, notice));
            RemoteNotificationTap tap = await PostedAsync(presenter);
            Assert.Equal(key, tap.Key);
            previous.Selected = null;

            var restarted = new RemoteViewModel(connections);
            Assert.Equal(first.Id, restarted.Selected!.Connection.Id);
            await restarted.OpenPhoneNotificationAsync(tap with { Id = Guid.NewGuid().ToString("N") });
            Assert.Empty(connections.NotificationReads);
            await restarted.OpenPhoneNotificationAsync(tap);
            Assert.Equal(second.Id, Assert.Single(connections.NotificationReads));
            Assert.Equal(second.Id, restarted.Selected!.Connection.Id);
            restarted.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task AReplayAfterHundredsOfAlertsDoesNotPostAgainOnRestart()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        string[] keys = Enumerable.Range(0, 401).Select(i => $"sha256:{i:x64}").ToArray();
        var clock = new InspectionClock();
        await fixture.UiAsync(async () =>
        {
            var firstPresenter = new TestPresenter();
            var original = new RemoteViewModel(connections, clock, firstPresenter);
            await original.RefreshCommand.ExecuteAsync();
            foreach (string[] window in keys.Take(400).Chunk(EventVocabulary.RemoteBreakthroughNoticesPerWindow))
            {
                foreach (string key in window)
                {
                    await arrivals.Writer.WriteAsync(new("held-checkpoint", Notice(key, account) with { Category = "incident" }));
                    Assert.Equal(key, (await PostedAsync(firstPresenter)).Key);
                }

                clock.Advance(EventVocabulary.RemoteNoticeWindow);
            }

            original.Selected = null;
            var newPresenter = new TestPresenter();
            var restarted = new RemoteViewModel(connections, clock, newPresenter);
            await restarted.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held-checkpoint", Notice(keys[0], account) with { Category = "incident" }));
            await arrivals.Writer.WriteAsync(new("held-checkpoint", Notice(keys[400], account) with { Category = "incident" }));
            Assert.Equal(keys[400], (await PostedAsync(newPresenter)).Key);
            Assert.Equal(keys[400], Assert.Single(restarted.Notifications).Key);
            restarted.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task FifteenHundredReplaysAtTheHeldCheckpointDoNotAlertOnANewFollow()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-replay-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            connections.PhoneNotifications = new LocalNetworkConnections(home.FullName, keys);
            connections.SaveNotificationPreferences(account, new("Private", ["information"]));
            var opened = Channel.CreateUnbounded<OpenedWatch>();
            connections.NotificationStream = (connection, after, _, token) =>
            {
                var arrivals = Channel.CreateUnbounded<EventStreamItem>();
                opened.Writer.TryWrite(new(connection.Id, after, arrivals.Writer));
                return arrivals.Reader.ReadAllAsync(token);
            };
            var clock = new InspectionClock();
            const string checkpoint = "held-checkpoint";
            var notices = Enumerable.Range(0, 1500).Select(index => Notice($"sha256:{index:x64}", account) with
            {
                Occurrence = $"hmac-sha256:{index:x64}",
            }).ToArray();

            await fixture.UiAsync(async () =>
            {
                var originalPresenter = new TestPresenter();
                var original = new RemoteViewModel(connections, clock, originalPresenter);
                await original.RefreshCommand.ExecuteAsync();
                OpenedWatch first = await OpenedAsync(opened);
                await first.Arrivals.WriteAsync(new(checkpoint));
                foreach (EventEnvelope notice in notices)
                {
                    await first.Arrivals.WriteAsync(new(checkpoint, notice));
                    Assert.Equal(notice.Key, (await PostedAsync(originalPresenter)).Key);
                    clock.Advance(TimeSpan.FromSeconds(10));
                }
                original.Selected = null;

                connections.PhoneNotifications = new LocalNetworkConnections(home.FullName, keys);
                var presenter = new TestPresenter();
                var restarted = new RemoteViewModel(connections, clock, presenter);
                await restarted.RefreshCommand.ExecuteAsync();
                OpenedWatch next = await OpenedAsync(opened);
                Assert.Equal(checkpoint, next.After);
                await next.Arrivals.WriteAsync(new(checkpoint));
                foreach (EventEnvelope notice in notices)
                    await next.Arrivals.WriteAsync(new(checkpoint, notice));

                EventEnvelope fresh = Notice($"sha256:{notices.Length:x64}", account);
                await next.Arrivals.WriteAsync(new(checkpoint, fresh));
                Assert.Equal(fresh.Key, (await PostedAsync(presenter)).Key);
                Assert.Equal(fresh.Key, Assert.Single(restarted.Notifications).Key);
                restarted.Selected = null;
                return true;
            });
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task AQueuedJournalNoticeRechecksItsExactOccurrenceBeforePosting()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);
        var clock = new ClientClock(new DateTimeOffset(2026, 11, 23, 19, 0, 0, TimeSpan.Zero));
        const string checkpoint = "checkpoint";
        EventEnvelope outdated = Notice("sha256:" + new string('a', 64), account) with { Occurrence = "old" };
        EventEnvelope current = outdated with { Occurrence = "current" };
        var checkedOccurrences = new List<string>();
        connections.CurrentPhoneNotification = (checkedAccount, key, occurrence) =>
        {
            Assert.Equal(account.Id, checkedAccount.Id);
            Assert.Equal(account.Principal, checkedAccount.Principal);
            Assert.Equal(current.Key, key);
            checkedOccurrences.Add(occurrence);
            return occurrence == current.Occurrence;
        };

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                for (int index = 0; index < EventVocabulary.RemoteNoticesPerWindow; index++)
                {
                    EventEnvelope fill = Notice($"sha256:{index:x64}", account);
                    await stream.Writer.WriteAsync(new(checkpoint, fill));
                    Assert.Equal(fill.Key, (await PostedAsync(presenter)).Key);
                }

                var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(model.NotificationMessage) &&
                        model.NotificationMessage == "1 more notification was held at the delivery limit.")
                        processed.TrySetResult();
                };
                await stream.Writer.WriteAsync(new(checkpoint, outdated));
                await stream.Writer.WriteAsync(new(checkpoint, current));
                await stream.Writer.WriteAsync(new("advanced") { NotificationBacklog = new(1, 0) });
                await processed.Task.WaitAsync(TimeSpan.FromSeconds(10));

                clock.Elapse(EventVocabulary.RemoteNoticeWindow);
                Assert.Equal(current.Key, (await PostedAsync(presenter)).Key);
                Assert.Equal(["old", "current"], checkedOccurrences);
                Assert.DoesNotContain(model.Notifications, notice => notice.Occurrence == outdated.Occurrence);
                Assert.False(presenter.Posted.Reader.TryRead(out _));
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Theory]
    [InlineData("network", null)]
    [InlineData("revoked", "This phone was revoked.")]
    [InlineData("unauthorized", "Notification delivery is unavailable. Refresh to check current access.")]
    [InlineData("not-found", "Notification delivery is unavailable. Refresh to check current access.")]
    public async Task AQueuedJournalRecheckRecoversUnlessTheRuntimeRefuses(string failure, string? refusalMessage)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        string phoneHome = Path.Combine(estate.Root, "test-phone");
        connections.PhoneNotifications = new LocalNetworkConnections(phoneHome, new FileKeyStore(phoneHome));
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        var clock = new ClientClock(new DateTimeOffset(2026, 11, 23, 19, 0, 0, TimeSpan.Zero));
        connections.SavePhoneAlertTimes(account, Enumerable.Repeat(clock.GetUtcNow(), EventVocabulary.RemoteNoticesPerWindow).ToArray());
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        CancellationToken watchToken = default;
        connections.NotificationStream = (_, _, _, token) =>
        {
            watchToken = token;
            return stream.Reader.ReadAllAsync(token);
        };
        EventEnvelope queued = Notice("sha256:" + new string('a', 64), account) with { Occurrence = "queued" };
        var rechecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        connections.CurrentPhoneNotification = (_, key, occurrence) =>
        {
            Assert.Equal((queued.Key, queued.Occurrence), (key, occurrence));
            if (++attempts != 1) return true;
            rechecked.TrySetResult();
            throw failure switch
            {
                "revoked" => new ClientRefusedException(refusalMessage!),
                "unauthorized" => new HttpRequestException("Unauthorized.", null, HttpStatusCode.Unauthorized),
                "not-found" => new HttpRequestException("Runtime not found.", null, HttpStatusCode.NotFound),
                _ => new HttpRequestException("The runtime could not be reached."),
            };
        };

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(model.NotificationMessage) &&
                        model.NotificationMessage == "1 more notification was held at the delivery limit.")
                        processed.TrySetResult();
                };
                await stream.Writer.WriteAsync(new("queued-checkpoint", queued));
                await stream.Writer.WriteAsync(new("advanced") { NotificationBacklog = new(1, 0) });
                await processed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(queued.Key, Assert.Single(connections.LoadPendingPhoneAlerts(account)).Key);

                clock.Elapse(EventVocabulary.RemoteNoticeWindow);
                await rechecked.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(presenter.Posted.Reader.TryRead(out _));
                Assert.Equal(1, attempts);
                if (refusalMessage is not null)
                {
                    Assert.True(watchToken.IsCancellationRequested);
                    Assert.Equal(refusalMessage, model.NotificationMessage);
                    Assert.Empty(model.Notifications);
                    return true;
                }

                Assert.False(watchToken.IsCancellationRequested);
                Assert.Equal(queued.Key, Assert.Single(connections.LoadPendingPhoneAlerts(account)).Key);
                Assert.Equal(queued.Key, Assert.Single(model.Notifications).Key);
                clock.Elapse(TimeSpan.FromSeconds(5));
                Assert.Equal(queued.Key, (await PostedAsync(presenter)).Key);
                Assert.Equal(2, attempts);

                EventEnvelope later = Notice("sha256:" + new string('b', 64), account) with { Occurrence = "later" };
                await stream.Writer.WriteAsync(new("later-checkpoint", later));
                Assert.Equal(later.Key, (await PostedAsync(presenter)).Key);
                Assert.False(presenter.Posted.Reader.TryRead(out _));
                Assert.Empty(connections.LoadPendingPhoneAlerts(account));
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Theory]
    [InlineData(20)]
    [InlineData(1100)]
    public async Task QueuedAlertsSurviveRestartAfterTheCheckpointAdvances(int count)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-replay-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            connections.PhoneNotifications = new LocalNetworkConnections(home.FullName, keys);
            connections.SaveNotificationPreferences(account, new("Private", ["information"]));
            var opened = Channel.CreateUnbounded<OpenedWatch>();
            connections.NotificationStream = (connection, after, _, token) =>
            {
                var arrivals = Channel.CreateUnbounded<EventStreamItem>();
                opened.Writer.TryWrite(new(connection.Id, after, arrivals.Writer));
                return arrivals.Reader.ReadAllAsync(token);
            };
            const string held = "held-checkpoint";
            const string advanced = "advanced-checkpoint";
            var clock = new ClientClock(new DateTimeOffset(2026, 11, 23, 19, 0, 0, TimeSpan.Zero));
            EventEnvelope[] notices = Enumerable.Range(0, count).Select(index => Notice($"sha256:{index:x64}", account) with
            {
                Occurrence = $"hmac-sha256:{index:x64}",
                Subject = new("subject", "notice-" + index),
            }).ToArray();
            int allowance = EventVocabulary.RemoteNoticesPerWindow;
            int beforeRestart = count / allowance * allowance;

            await fixture.UiAsync(async () =>
            {
                var firstPresenter = new TestPresenter();
                var first = new RemoteViewModel(connections, clock, firstPresenter);
                try
                {
                    await first.RefreshCommand.ExecuteAsync();
                    OpenedWatch watch = await OpenedAsync(opened);
                    await QueueNoticesAsync(watch, first);
                    for (int index = 0; index < beforeRestart; index++)
                    {
                        if (index > 0 && index % allowance == 0)
                            clock.Elapse(EventVocabulary.RemoteNoticeWindow);
                        Assert.Equal(notices[index].Key, (await PostedAsync(firstPresenter)).Key);
                    }
                    Assert.False(firstPresenter.Posted.Reader.TryRead(out _));
                    Assert.Equal(advanced, connections.LoadNotificationCheckpoint(account));
                }
                finally { first.Selected = null; }

                connections.PhoneNotifications = new LocalNetworkConnections(home.FullName, keys);
                var restartedPresenter = new TestPresenter();
                var restarted = new RemoteViewModel(connections, clock, restartedPresenter);
                try
                {
                    await restarted.RefreshCommand.ExecuteAsync();
                    OpenedWatch watch = await OpenedAsync(opened);
                    Assert.Equal(advanced, watch.After);
                    Assert.False(restartedPresenter.Posted.Reader.TryRead(out _));
                    Assert.Equal(advanced, connections.LoadNotificationCheckpoint(account));

                    clock.Elapse(EventVocabulary.RemoteNoticeWindow);
                    foreach (EventEnvelope notice in notices.Skip(beforeRestart))
                        Assert.Equal(notice.Key, (await PostedAsync(restartedPresenter)).Key);
                    Assert.False(restartedPresenter.Posted.Reader.TryRead(out _));
                    Assert.Equal(advanced, connections.LoadNotificationCheckpoint(account));
                    return true;
                }
                finally { restarted.Selected = null; }
            });

            async Task QueueNoticesAsync(OpenedWatch watch, RemoteViewModel view)
            {
                var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                view.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(view.NotificationMessage) &&
                        view.NotificationMessage == "1 more notification was held at the delivery limit.")
                        processed.TrySetResult();
                };
                await watch.Arrivals.WriteAsync(new(held));
                foreach (EventEnvelope notice in notices)
                    await watch.Arrivals.WriteAsync(new(held, notice));
                await watch.Arrivals.WriteAsync(new(advanced) { NotificationBacklog = new(1, 0) });
                await processed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
        finally { home.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnIncidentThatClearsAndReturnsWithTheSameKeyAlertsAgain(bool hasOpaqueOccurrence)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        string key = "sha256:" + new string('e', 64);
        EventEnvelope raised = Notice(key, account) with { Category = "incident", Occurrence = hasOpaqueOccurrence ? "first" : null };
        EventEnvelope recurring = hasOpaqueOccurrence
            ? raised with { Occurrence = "second" }
            : raised with { At = "2026-11-23T00:00:02Z" };
        await fixture.UiAsync(async () =>
        {
            var firstPresenter = new TestPresenter();
            var original = new RemoteViewModel(connections, presenter: firstPresenter);
            await original.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised));
            Assert.Equal(key, (await PostedAsync(firstPresenter)).Key);
            original.Selected = null;

            var presenter = new TestPresenter();
            var restarted = new RemoteViewModel(connections, presenter: presenter);
            await restarted.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised with { Cursor = "replay" }));
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised with { Change = "cleared", Category = null, At = "2026-11-23T00:00:01Z" }));
            await arrivals.Writer.WriteAsync(new("after-clear"));
            await arrivals.Writer.WriteAsync(new("after-clear", recurring));
            string marker = "sha256:" + new string('f', 64);
            await arrivals.Writer.WriteAsync(new("after-clear", raised with { Key = marker }));
            Assert.Equal(key, (await PostedAsync(presenter)).Key);
            Assert.Equal(marker, (await PostedAsync(presenter)).Key);
            Assert.Equal([marker, key], restarted.Notifications.Select(notice => notice.Key));
            restarted.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task ARememberedOccurrenceExpiresWhileTheStreamIsHeld()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        string key = "sha256:" + new string('e', 64);
        string marker = "sha256:" + new string('f', 64);
        EventEnvelope raised = Notice(key, account) with { Category = "incident" };
        var clock = new InspectionClock();
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            await model.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised));
            Assert.Equal(key, (await PostedAsync(presenter)).Key);

            clock.Advance(TimeSpan.FromHours(23));
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised));
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised with { Key = marker }));
            Assert.Equal(marker, (await PostedAsync(presenter)).Key);

            clock.Advance(TimeSpan.FromHours(1));
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised));
            await arrivals.Writer.WriteAsync(new("held-checkpoint", raised with { Key = "sha256:" + new string('d', 64) }));
            Assert.Equal(key, (await PostedAsync(presenter)).Key);
            model.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task CheckpointAndTapBindingArePrivateToTheExactPairing()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var fake = new FakeConnections(estate.Root);
        RuntimeConnection account = await fake.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-checkpoint-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            var phone = new LocalNetworkConnections(home.FullName, keys);
            string key = "sha256:" + new string('e', 64);
            phone.SaveNotificationCheckpoint(account, "held-checkpoint");
            var tap = new RemoteNotificationTap(key, Guid.NewGuid().ToString("N"));
            var receipt = new RemoteNotificationReceipt(key, "opaque-occurrence", new InspectionClock().GetUtcNow().AddHours(24));
            phone.RememberPhoneNotification(account, tap, [receipt]);

            var restarted = new LocalNetworkConnections(home.FullName, keys);
            Assert.Equal("held-checkpoint", restarted.LoadNotificationCheckpoint(account));
            Assert.True(restarted.ReceivedPhoneNotification(account, tap));
            Assert.Equal(receipt, Assert.Single(restarted.LoadRecentPhoneNotifications(account)));
            RuntimeConnection other = account with { Principal = estate.BuilderId };
            Assert.Null(restarted.LoadNotificationCheckpoint(other));
            Assert.False(restarted.ReceivedPhoneNotification(other, tap));
            Assert.Empty(restarted.LoadRecentPhoneNotifications(other));
            string history = Assert.Single(Directory.GetFiles(Path.Combine(home.FullName, "remote-notifications"), "*.history"));
            File.WriteAllText(history, key + "\n");
            Assert.Empty(restarted.LoadRecentPhoneNotifications(account));
            Assert.True(restarted.ReceivedPhoneNotification(account, tap));
            phone.RememberPhoneNotification(account, tap, [receipt]);
            restarted.SignOut();
            Assert.Null(restarted.LoadNotificationCheckpoint(account));
            Assert.False(restarted.ReceivedPhoneNotification(account, tap));
            Assert.Empty(restarted.LoadRecentPhoneNotifications(account));
        }
        finally { home.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("truncated", 1, 1)]
    [InlineData("number", 0, 0)]
    [InlineData("null", 0, 0)]
    [InlineData("mixed", 1, 1)]
    [InlineData("oversize", 1025, 1024)]
    public async Task DamagedHistoryKeepsReadableReceiptsAndRepairsOnce(string shape, int written, int retained)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-history-");
        var clock = new InspectionClock();
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        try
        {
            var keys = new FileKeyStore(home.FullName);
            var phone = new LocalNetworkConnections(home.FullName, keys);
            RemoteNotificationReceipt[] receipts = Enumerable.Range(0, written)
                .Select(index => new RemoteNotificationReceipt($"sha256:{index:x64}", "occurrence", clock.GetUtcNow().AddHours(24))).ToArray();
            string json = JsonSerializer.Serialize(receipts, ProtocolJson.Options);
            string content = shape switch
            {
                "truncated" => json[..^1] + ",{",
                "number" => "[1]",
                "null" => "[null]",
                "mixed" => "[1," + json[1..^1] + ",null]",
                _ => json,
            };
            var originalTap = new RemoteNotificationTap("sha256:" + new string('d', 64), Guid.NewGuid().ToString("N"));
            phone.RememberPhoneNotification(account, originalTap, []);
            string path = Assert.Single(Directory.GetFiles(Path.Combine(home.FullName, "remote-notifications"), "*.history"));
            File.WriteAllText(path, content);

            await fixture.UiAsync(async () =>
            {
                connections.PhoneNotifications = phone;
                var presenter = new TestPresenter();
                var previous = new RemoteViewModel(connections, clock, presenter);
                var initialMessage = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                previous.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(previous.NotificationMessage) &&
                        !string.IsNullOrEmpty(previous.NotificationMessage))
                        initialMessage.TrySetResult(previous.NotificationMessage);
                };
                await previous.RefreshCommand.ExecuteAsync();
                await arrivals.Writer.WriteAsync(new("held"));
                const string recovery = "Notification replay history was reset.";
                Assert.Contains(recovery, await initialMessage.Task.WaitAsync(TimeSpan.FromSeconds(5)), StringComparison.Ordinal);
                Assert.Equal(receipts.TakeLast(retained),
                    JsonSerializer.Deserialize<RemoteNotificationReceipt[]>(File.ReadAllText(path), ProtocolJson.Options));
                Assert.True(phone.ReceivedPhoneNotification(account, originalTap));
                Assert.Empty(Directory.GetFiles(home.FullName, "*.tmp", SearchOption.AllDirectories));

                if (retained > 0)
                    await arrivals.Writer.WriteAsync(new("held", Notice(receipts[^1].Key, account) with { Occurrence = receipts[^1].Occurrence }));
                EventEnvelope first = Notice("sha256:" + new string('a', 64), account) with { Occurrence = "first" };
                await arrivals.Writer.WriteAsync(new("held", first));
                Assert.Equal(first.Key, (await PostedAsync(presenter)).Key);
                Assert.Contains(recovery, previous.NotificationMessage, StringComparison.Ordinal);
                previous.Selected = null;

                connections.PhoneNotifications = new LocalNetworkConnections(home.FullName, keys);
                var newPresenter = new TestPresenter();
                var restarted = new RemoteViewModel(connections, clock, newPresenter);
                await restarted.RefreshCommand.ExecuteAsync();
                await arrivals.Writer.WriteAsync(new("held", first));
                EventEnvelope next = Notice("sha256:" + new string('b', 64), account) with { Occurrence = "second" };
                await arrivals.Writer.WriteAsync(new("held", next));
                Assert.Equal(next.Key, (await PostedAsync(newPresenter)).Key);
                Assert.Equal("Following local-network notifications.", restarted.NotificationMessage);
                restarted.Selected = null;
                return true;
            });
        }
        finally { home.Delete(recursive: true); }
    }

    private static Task<RemoteNotificationTap> PostedAsync(TestPresenter presenter) =>
        presenter.Posted.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    private static Task<OpenedWatch> OpenedAsync(Channel<OpenedWatch> subscriptions) =>
        subscriptions.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    private static EventEnvelope Notice(string key, RuntimeConnection account) => new(EventVocabulary.Format, key, "held-checkpoint", "attention", "raised",
        "2026-11-23T00:00:00Z", new("subject", "subject"), [], account.Principal, "information");

    private sealed record OpenedWatch(string Account, string? After, ChannelWriter<EventStreamItem> Arrivals);

    private sealed class TestPresenter : IRemoteNotificationPresenter
    {
        public Channel<RemoteNotificationTap> Posted { get; } = Channel.CreateUnbounded<RemoteNotificationTap>();
        public void RequestPermission() { }
        public void Show(RemoteNotificationTap tap) => Posted.Writer.TryWrite(tap);
        public void Clear() { }
    }
}
