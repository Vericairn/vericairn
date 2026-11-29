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

public sealed class RemoteNotificationsTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(ConnectionStates.Unavailable)]
    [InlineData(ConnectionStates.Denied)]
    [InlineData(ConnectionStates.Current)]
    public async Task AnUnusablePolicyReadPausesNotificationsUntilARefreshSucceeds(string probeState)
    {
        using var policy = new PolicyFixture();
        var seed = new RemotePolicySeed(policy);
        using var connections = new FakeConnections(policy.Estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscriptions = Channel.CreateUnbounded<CancellationToken>();
        connections.NotificationStream = (_, _, _, token) =>
        {
            subscriptions.Writer.TryWrite(token);
            return arrivals.Reader.ReadAllAsync(token);
        };
        var presenter = new TestPresenter();
        var notice = new EventEnvelope(EventVocabulary.Format, "before", "first", "attention", "raised",
            "2026-11-23T00:00:00Z", new("subject", "incident"), [], account.Principal, "incident");
        TimeSpan timeout = TimeSpan.FromSeconds(5);

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new InspectionClock(), presenter);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                CancellationToken oldWatch = await subscriptions.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                FakeConnections.CountingApi oldClient = connections.ActiveClient!;
                await arrivals.Writer.WriteAsync(new("first", notice));
                Assert.Equal("before", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                model.SelectedNotification = Assert.Single(model.Notifications);

                if (probeState == ConnectionStates.Current)
                    connections.ConnectOverride = () => throw new InvalidOperationException("The device key is missing.");
                else
                    connections.Checks.Enqueue((probeState, "Current access is unavailable."));
                model.SelectedAttention = Assert.Single(model.Attention, item => item.Notice?.Policy?.Finding.Policy.Id == seed.Due.Id);
                await model.OpenAttentionCommand.ExecuteAsync();

                Assert.True(oldWatch.IsCancellationRequested);
                Assert.Null(model.Selected!.Client);
                Assert.False(model.Selected.Current);
                Assert.Equal("Notifications pause until this account has a current connection.", model.NotificationMessage);
                Assert.Empty(model.Notifications);
                Assert.Null(model.SelectedNotification);
                Assert.Null(presenter.Latest);

                connections.ConnectOverride = null;
                await model.RefreshCommand.ExecuteAsync();
                CancellationToken currentWatch = await subscriptions.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                Assert.False(currentWatch.IsCancellationRequested);
                Assert.True(model.Selected.Current);
                Assert.NotSame(oldClient, connections.NotificationClient);
                Assert.Same(model.Selected.Client, connections.NotificationClient);
                Assert.Equal(1, oldClient.Disposals);
                Assert.Equal(0, connections.ActiveClient!.Disposals);
                await arrivals.Writer.WriteAsync(new("second", notice with { Key = "after", Cursor = "second" }));
                Assert.Equal("after", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                Assert.Equal("after", Assert.Single(model.Notifications).Key);
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Fact]
    public async Task CheckedNotificationsArePrivateAndAccountSwitchClearsViewsAndCancelsTheOldSubscription()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection first = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        RuntimeConnection second = first with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId };
        connections.Kept.Add(second);
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscribed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = new TestPresenter();
        connections.NotificationStream = (connection, _, categories, token) =>
        {
            Assert.Equal(first.Id, connection.Id);
            Assert.Equal(EventVocabulary.Categories, categories);
            subscribed.SetResult(token);
            return arrivals.Reader.ReadAllAsync(token);
        };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            Assert.False(subscribed.Task.IsCompleted);
            model.NotificationPrivacy = "Private";
            await model.SaveNotificationPreferencesCommand.ExecuteAsync();
            CancellationToken old = await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, presenter.Requests);

            EventEnvelope owned = new(EventVocabulary.Format, "owned", "cursor", "attention", "raised",
                "2026-11-23T00:00:00Z", new("subject", "sensitive-subject"), [], first.Principal, "information");
            await arrivals.Writer.WriteAsync(new("cursor", owned with { To = second.Principal, Key = "wrong-person" }));
            await arrivals.Writer.WriteAsync(new("cursor", owned));
            await arrivals.Writer.WriteAsync(new("cursor", owned));
            Assert.Equal("owned", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            RemoteNotification notice = Assert.Single(model.Notifications);
            Assert.Equal("Vericairn has an update.", notice.Text);

            var calls = new List<string>();
            connections.BeforeApiCall = calls.Add;
            model.SelectedNotification = notice;
            await model.OpenNotificationCommand.ExecuteAsync();
            Assert.Contains(nameof(IEstateApi.EventGetAsync), calls);
            Assert.Contains("no longer available", model.NotificationMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(IEstateApi.AttentionAcknowledgeAsync), calls);

            model.Selected = model.Estates[1];
            Assert.True(old.IsCancellationRequested);
            Assert.Empty(model.Notifications);
            Assert.Null(model.SelectedNotification);
            Assert.Equal("Off", model.NotificationPrivacy);
            Assert.Null(presenter.Latest);
            Assert.Equal("Private", connections.NotificationPreferences[first.Id].Privacy);
            return true;
        });
    }

    [Fact]
    public async Task ARelayedWatchKeepsItsClientUntilItEndsAfterRefreshReplacesIt()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = ConnectionPaths.Relayed };
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscribed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        connections.NotificationStream = (_, _, _, token) =>
        {
            subscribed.TrySetResult(token);
            return arrivals.Reader.ReadAllAsync(token);
        };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.NotificationMessage) &&
                    model.NotificationMessage.StartsWith("Notification delivery ended", StringComparison.Ordinal))
                    ended.TrySetResult();
            };
            await model.RefreshCommand.ExecuteAsync();
            CancellationToken watch = await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            FakeConnections.CountingApi original = connections.ActiveClient!;
            Assert.Same(original, connections.NotificationClient);
            Assert.Contains("current · relayed", model.StatusLine, StringComparison.Ordinal);

            await model.RefreshCommand.ExecuteAsync();
            Assert.NotSame(original, model.Selected!.Client);
            Assert.False(watch.IsCancellationRequested);
            Assert.Equal(0, original.Disposals);

            EventEnvelope notice = new(EventVocabulary.Format, "notice", "held", "attention", "raised",
                "2026-11-23T00:00:00Z", new("subject", "incident"), [], account.Principal, "incident");
            await arrivals.Writer.WriteAsync(new("held", notice));
            arrivals.Writer.Complete();
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("notice", Assert.Single(model.Notifications).Key);
            Assert.Equal(1, original.Disposals);
            Assert.Equal(0, connections.ActiveClient!.Disposals);
            return true;
        });
    }

    [Fact]
    public async Task DeliverySummaryShowsTheWaitingCountWithoutPostingASystemAlert()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident", "information"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, presenter: presenter);
            var report = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.NotificationMessage) &&
                    (model.NotificationMessage.Contains("more notification", StringComparison.Ordinal) ||
                    model.NotificationMessage.StartsWith("Notification delivery ended", StringComparison.Ordinal)))
                    report.TrySetResult(model.NotificationMessage);
            };
            await model.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held-checkpoint") { NotificationBacklog = new(600, 31) });
            arrivals.Writer.Complete();
            Assert.Contains("631 more notifications", await report.Task.WaitAsync(TimeSpan.FromSeconds(5)), StringComparison.Ordinal);
            Assert.Empty(model.Notifications);
            Assert.Null(presenter.Latest);
            model.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task DeliverySummaryClearsWhenTheBacklogDrains()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held") { NotificationBacklog = new(5, 0) });
            for (int index = 0; index < 6; index++)
            {
                if (index == 5)
                {
                    Assert.Equal("5 more notifications were held at the delivery limit.", model.NotificationMessage);
                    await arrivals.Writer.WriteAsync(new("drained") { NotificationBacklog = new(0, 0) });
                }

                string key = $"sha256:{index:x64}";
                string cursor = index < 5 ? "held" : "drained";
                var notice = new EventEnvelope(EventVocabulary.Format, key, cursor, "attention", "raised",
                    "2026-11-23T00:00:00Z", new("subject", "subject"), [], account.Principal, "information");
                await arrivals.Writer.WriteAsync(new(cursor, notice));
                Assert.Equal(key, await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            }

            Assert.Equal("Following notifications.", model.NotificationMessage);
            model.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task SignOutReviewsOutstandingWorkAndRequiresFreshPairing()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        _ = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            model.ConfirmSignOut = true;
            Assert.False(model.SignOutCommand.CanExecute(null));
            await model.ReviewSignOutCommand.ExecuteAsync();
            Assert.Contains("0 decision submission", model.AccessMessage, StringComparison.Ordinal);
            Assert.Contains("Remote work continues", model.AccessMessage, StringComparison.Ordinal);
            model.ConfirmSignOut = true;
            await model.SignOutCommand.ExecuteAsync();
            Assert.Empty(model.Estates);
            Assert.Null(model.Selected);
            Assert.True(model.Pairing);
            Assert.Contains("new code", model.PairingMessage!, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public async Task PreferencesBindToTheExactPairedDeviceAndSignOutForgetsItsAppData()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var fake = new FakeConnections(estate.Root);
        RuntimeConnection connection = await fake.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-notifications-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            _ = keys.Create(connection.Device);
            DirectoryInfo saved = home.CreateSubdirectory("connections");
            File.WriteAllText(Path.Combine(saved.FullName, connection.Id + ".json"), JsonSerializer.Serialize(connection, ProtocolJson.Options));
            var storage = new LocalNetworkConnections(home.FullName, keys);
            storage.SaveNotificationPreferences(connection, new("Show category", ["incident"]));
            var restarted = new LocalNetworkConnections(home.FullName, keys);
            Assert.Equal("Show category", restarted.LoadNotificationPreferences(connection).Privacy);
            Assert.Equal(["incident"], restarted.LoadNotificationPreferences(connection).Categories);
            Assert.Equal("Off", restarted.LoadNotificationPreferences(connection with { Principal = estate.BuilderId }).Privacy);
            Assert.Equal("Off", restarted.LoadNotificationPreferences(connection with { Device = Ulid.NewUlid().Value }).Privacy);
            restarted.SignOut();
            Assert.False(keys.Has(connection.Device));
            Assert.Empty(restarted.List());
            Assert.Equal("Off", restarted.LoadNotificationPreferences(connection).Privacy);
        }
        finally { home.Delete(recursive: true); }
    }

    private sealed class TestPresenter : IRemoteNotificationPresenter
    {
        public Channel<string> Deliveries { get; } = Channel.CreateUnbounded<string>();
        public int Requests { get; private set; }
        public string? Latest { get; private set; }
        public void RequestPermission() => Requests++;
        public void Show(RemoteNotificationTap tap)
        {
            Latest = tap.Key;
            Deliveries.Writer.TryWrite(tap.Key);
        }
        public void Clear() => Latest = null;
    }
}
