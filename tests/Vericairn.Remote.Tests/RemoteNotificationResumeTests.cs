// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Threading.Channels;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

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
        await fixture.UiAsync(async () =>
        {
            var firstPresenter = new TestPresenter();
            var original = new RemoteViewModel(connections, presenter: firstPresenter);
            await original.RefreshCommand.ExecuteAsync();
            foreach (string key in keys.Take(400))
            {
                await arrivals.Writer.WriteAsync(new("held-checkpoint", Notice(key, account) with { Category = "incident" }));
                Assert.Equal(key, (await PostedAsync(firstPresenter)).Key);
            }

            original.Selected = null;
            var newPresenter = new TestPresenter();
            var restarted = new RemoteViewModel(connections, presenter: newPresenter);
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
            phone.RememberPhoneNotification(account, tap);

            var restarted = new LocalNetworkConnections(home.FullName, keys);
            Assert.Equal("held-checkpoint", restarted.LoadNotificationCheckpoint(account));
            Assert.True(restarted.ReceivedPhoneNotification(account, tap));
            Assert.Equal(key, Assert.Single(restarted.LoadRecentPhoneNotificationKeys(account)));
            RuntimeConnection other = account with { Principal = estate.BuilderId };
            Assert.Null(restarted.LoadNotificationCheckpoint(other));
            Assert.False(restarted.ReceivedPhoneNotification(other, tap));
            restarted.SignOut();
            Assert.Null(restarted.LoadNotificationCheckpoint(account));
            Assert.False(restarted.ReceivedPhoneNotification(account, tap));
            Assert.Empty(restarted.LoadRecentPhoneNotificationKeys(account));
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
