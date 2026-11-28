// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Threading.Channels;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteReminderWithdrawalTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task AWithdrawalRemovesTheOldMissWithoutPostingAnotherAlert()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var stream = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => stream.Reader.ReadAllAsync(token);
        string falseMiss = "sha256:" + new string('1', 64);
        string realMiss = "sha256:" + new string('2', 64);
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [Missed(falseMiss)]) { EventsCursor = "current" };

        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            try
            {
                Assert.Equal(falseMiss, await presenter.NextAsync());
                model.SelectedNotification = Assert.Single(model.Notifications);
                // Keep the old Attention snapshot until after this frame; the explicit clear must remove the row.
                await stream.Writer.WriteAsync(new("corrected", MissedEvent(falseMiss, "cleared")));
                await stream.Writer.WriteAsync(new("corrected", MissedEvent("unrelated", "raised") with { Kind = "attention", Category = "incident" }));
                Assert.Equal("unrelated", await presenter.NextAsync());
                Assert.Equal("unrelated", Assert.Single(model.Notifications).Key);
                Assert.Null(model.SelectedNotification);

                connections.NotificationAttention = connections.NotificationAttention with { Items = [Missed(realMiss)] };
                await stream.Writer.WriteAsync(new("actual", MissedEvent(realMiss, "raised")));
                Assert.Equal(realMiss, await presenter.NextAsync());
                Assert.Equal(0, presenter.Posted.Reader.Count);
                return true;
            }
            finally { model.Selected = null; }
        });

        EventEnvelope MissedEvent(string key, string change) => new(EventVocabulary.Format, key, "corrected", "due", change,
            "2026-11-23T18:30:00Z", new("reminder-missed", "same-window"), [], phone.Principal, "blocked");

        static AttentionNotice Missed(string key) => new("blocker", "Supervised step", "Exact UTC window", "missed",
            "2026-11-23T18:30:00Z", "Inspect", "reminder", key, key)
        {
            Reminder = new("same-window", "reminder-missed", "2026-11-23T18:00:00Z", "2026-11-23T18:30:00Z", "UTC",
                "2026-11-23T18:30:00Z", key, true, ["2026-11-23T19:00:00Z"]),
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
}
