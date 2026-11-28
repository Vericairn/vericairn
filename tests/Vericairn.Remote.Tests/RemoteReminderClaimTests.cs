// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteReminderClaimTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task CheckedAttentionPrunesRetiredClaimsAndKeepsCurrentClaimsAcrossRepair()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-reminder-claims-");
        try
        {
            var storage = new LocalNetworkConnections(home.FullName, new FileKeyStore(home.FullName));
            connections.ReminderStorage = storage;
            RuntimeConnection another = phone with { Principal = estate.BuilderId };
            const int current = 1, retired = 2, legacyCurrent = 3, legacyRetired = 4;
            Assert.True(storage.RememberReminder(phone, Key(current)));
            Assert.True(storage.RememberReminder(phone, Key(retired)));
            Assert.True(storage.RememberReminder(another, Key(retired)));

            DirectoryInfo legacy = LegacyClaimDirectory(home, phone);
            File.WriteAllText(Path.Combine(legacy.FullName, Key(legacyCurrent)[7..]), string.Empty);
            File.WriteAllText(Path.Combine(legacy.FullName, Key(legacyRetired)[7..]), string.Empty);

            var followed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stream = Channel.CreateUnbounded<EventStreamItem>();
            connections.NotificationStream = (_, _, _, token) =>
            {
                followed.TrySetResult();
                return stream.Reader.ReadAllAsync(token);
            };
            connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [Reminder(current), Reminder(legacyCurrent)])
            {
                EventsCursor = "current",
                RetainedMissedReminderKeys = [Key(current), Key(legacyCurrent)],
            };

            await fixture.UiAsync(async () =>
            {
                var model = new RemoteViewModel(connections);
                await model.RefreshCommand.ExecuteAsync();
                try
                {
                    await followed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    var restarted = new LocalNetworkConnections(home.FullName, new FileKeyStore(home.FullName));
                    Assert.True(restarted.RememberReminder(phone, Key(retired)));
                    Assert.Empty(legacy.EnumerateFiles());
                    RuntimeConnection replaced = phone with { Id = Ulid.NewUlid().Value, Device = Ulid.NewUlid().Value };
                    Assert.False(restarted.RememberReminder(replaced, Key(current)));
                    Assert.False(restarted.RememberReminder(replaced, Key(legacyCurrent)));
                    Assert.False(restarted.RememberReminder(another, Key(retired)));
                    return true;
                }
                finally { model.Selected = null; }
            });
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task ClaimsForAbsentOpenWindowsSurviveUntilClosingWhileExpiredClaimsArePruned()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-reminder-expiry-");
        try
        {
            var storage = new LocalNetworkConnections(home.FullName, new FileKeyStore(home.FullName));
            connections.ReminderStorage = storage;
            AttentionNotice future = Reminder(11);
            future = future with
            {
                Kind = "information",
                State = "reminder",
                Reminder = future.Reminder! with { Kind = "reminder-start", Closing = "2026-11-23T20:00:00Z" },
            };
            AttentionNotice past = Reminder(12);
            connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [future, past]) { EventsCursor = "current" };
            var stream = Channel.CreateUnbounded<EventStreamItem>();
            connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);
            var clock = new TestClock();

            await fixture.UiAsync(async () =>
            {
                var presenter = new TestPresenter();
                var model = new RemoteViewModel(connections, clock, presenter);
                await model.RefreshCommand.ExecuteAsync();
                try
                {
                    Assert.Equal(Key(12), await presenter.NextAsync());
                    Assert.Equal(Key(11), await presenter.NextAsync());
                    connections.NotificationAttention = connections.NotificationAttention with
                    {
                        Items = [past with { Reminder = past.Reminder! with { Deliverable = false } }],
                    };

                    await ObserveClaimsAsync(20);
                    Assert.False(storage.RememberReminder(phone, Key(12)));
                    Assert.False(storage.RememberReminder(phone, Key(11)));

                    clock.Now += TimeSpan.FromHours(2);
                    await ObserveClaimsAsync(21);
                    Assert.True(storage.RememberReminder(phone, Key(11)));
                    return true;
                }
                finally { model.Selected = null; }

                async Task ObserveClaimsAsync(int sentinel)
                {
                    EventEnvelope reminder = new(EventVocabulary.Format, Key(12), "current", "due", "raised", "2026-11-23T19:00:00Z",
                        new("reminder-missed", "same-window"), [], phone.Principal, "blocked");
                    await stream.Writer.WriteAsync(new("current", reminder));
                    await stream.Writer.WriteAsync(new("current", reminder with
                    {
                        Kind = "attention",
                        Key = Key(sentinel),
                        Category = "incident",
                    }));
                    Assert.Equal(Key(sentinel), await presenter.NextAsync());
                }
            });
        }
        finally { home.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACheckedReadKeepsAnOmittedMissClaimUntilTheRuntimeRetiresIt(bool completeInventory)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-missed-claims-");
        try
        {
            var storage = new LocalNetworkConnections(home.FullName, new FileKeyStore(home.FullName));
            connections.ReminderStorage = storage;
            AttentionNotice missed = Reminder(1);
            string missKey = missed.Reminder!.EventKey;
            var stream = Channel.CreateUnbounded<EventStreamItem>();
            connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);
            connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [missed]) { EventsCursor = "current" };
            var clock = new TestClock();

            await fixture.UiAsync(async () =>
            {
                var presenter = new TestPresenter();
                var model = new RemoteViewModel(connections, clock, presenter);
                await model.RefreshCommand.ExecuteAsync();
                try
                {
                    Assert.Equal(missKey, await presenter.NextAsync());
                    clock.Now += TimeSpan.FromHours(26);
                    connections.NotificationAttention = connections.NotificationAttention with
                    {
                        Items = [],
                        RetainedMissedReminderKeys = completeInventory ? [missKey] : null,
                    };
                    await FollowMissAndWaitForMarkerAsync(10);
                    Assert.DoesNotContain(model.Notifications, item => item.Key == missKey);
                    Assert.False(storage.RememberReminder(phone, missed.Reminder));

                    connections.NotificationAttention = connections.NotificationAttention with { Items = [missed] };
                    await FollowMissAndWaitForMarkerAsync(11);

                    connections.NotificationAttention = connections.NotificationAttention with { Items = [], RetainedMissedReminderKeys = [] };
                    await FollowMissAndWaitForMarkerAsync(12);
                    Assert.True(storage.RememberReminder(phone, missed.Reminder));
                    return true;
                }
                finally { model.Selected = null; }

                async Task FollowMissAndWaitForMarkerAsync(int marker)
                {
                    EventEnvelope due = new(EventVocabulary.Format, missKey, "current", "due", "raised", missed.AsOf,
                        new("reminder-missed", "same-window"), [], phone.Principal, "blocked");
                    await stream.Writer.WriteAsync(new("current", due));
                    await stream.Writer.WriteAsync(new("current", due with { Kind = "attention", Key = Key(marker), Category = "incident" }));
                    Assert.Equal(Key(marker), await presenter.NextAsync());
                }
            });
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task ALegacyReminderClaimSuppressesARetryBeforeMigration()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-legacy-claims-");
        try
        {
            var storage = new LocalNetworkConnections(home.FullName, new FileKeyStore(home.FullName));
            WindowReminder alreadyClaimed = Reminder(1).Reminder!;
            DirectoryInfo legacy = LegacyClaimDirectory(home, phone);
            File.WriteAllText(Path.Combine(legacy.FullName, alreadyClaimed.EventKey[7..]), string.Empty);

            Assert.False(storage.RememberReminder(phone, alreadyClaimed));
            Assert.True(storage.RememberReminder(phone, Reminder(2).Reminder!));
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task ACheckedReadWithoutAnInventoryKeepsLegacyClaimsAcrossRepair()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-legacy-claims-");
        try
        {
            var storage = new LocalNetworkConnections(home.FullName, new FileKeyStore(home.FullName));
            Assert.True(storage.RememberReminder(phone, Key(1)));

            DirectoryInfo legacy = LegacyClaimDirectory(home, phone);
            File.WriteAllText(Path.Combine(legacy.FullName, Key(2)[7..]), string.Empty);

            DateTimeOffset now = new TestClock().Now;
            storage.PruneReminderClaims(phone, [], now);
            RuntimeConnection repaired = phone with { Id = Ulid.NewUlid().Value, Device = Ulid.NewUlid().Value };
            Assert.False(storage.RememberReminder(repaired, Key(1)));
            Assert.False(storage.RememberReminder(repaired, Key(2)));

            storage.PruneReminderClaims(repaired, [], now, []);
            Assert.True(storage.RememberReminder(repaired, Key(1)));
            Assert.True(storage.RememberReminder(repaired, Key(2)));
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task ACheckedReminderReadWithdrawsTheStaleMissFromTheNotificationsList()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [Reminder(1)]) { EventsCursor = "current" };
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                Assert.Equal(Key(1), await presenter.NextAsync());
                connections.NotificationAttention = connections.NotificationAttention with { Items = [Reminder(2)] };
                var genuineMiss = new EventEnvelope(EventVocabulary.Format, Key(2), "correction", "due", "raised",
                    "2026-11-23T19:01:00Z", new("reminder-missed", "same-window"), [], phone.Principal, "blocked");
                await stream.Writer.WriteAsync(new("correction", genuineMiss));
                Assert.Equal(Key(2), await presenter.NextAsync());
                Assert.Equal(Key(2), Assert.Single(model.Notifications).Key);
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    private static DirectoryInfo LegacyClaimDirectory(DirectoryInfo home, RuntimeConnection phone)
    {
        byte[] pairing = JsonSerializer.SerializeToUtf8Bytes(
            new { phone.Id, phone.Estate, phone.Principal, phone.Identity, phone.Device }, ProtocolJson.Options);
        return home.CreateSubdirectory(Path.Combine("remote-notifications", Convert.ToHexStringLower(SHA256.HashData(pairing))));
    }

    private static string Key(int id) => $"sha256:{id:x64}";

    private static AttentionNotice Reminder(int id) => new("blocker", "Supervised step", "Exact UTC window", "missed",
        "2026-11-23T18:30:00Z", "Inspect", "reminder", Key(id), Key(id))
    {
        Reminder = new("same-window", "reminder-missed", "2026-11-23T18:00:00Z", "2026-11-23T18:30:00Z", "UTC",
            "2026-11-23T18:30:00Z", Key(id), true, ["2026-11-23T19:00:00Z"]),
    };

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 23, 19, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestPresenter : IRemoteNotificationPresenter
    {
        private readonly Channel<string> posted = Channel.CreateUnbounded<string>();

        public Task<string> NextAsync() => posted.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public void RequestPermission() { }
        public void Show(RemoteNotificationTap tap) => posted.Writer.TryWrite(tap.Key);
        public void Clear() { }
    }
}
