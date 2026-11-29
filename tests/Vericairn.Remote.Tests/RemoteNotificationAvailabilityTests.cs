// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Threading.Channels;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteNotificationAvailabilityTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task NotificationStatusFollowsTheStreamPathAfterTheActiveClientChanges()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = ConnectionPaths.Direct };
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        var messages = Channel.CreateUnbounded<string>();
        TimeSpan timeout = TimeSpan.FromSeconds(5);

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.NotificationMessage)) messages.Writer.TryWrite(model.NotificationMessage);
            };
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                await arrivals.Writer.WriteAsync(new("first") { NotificationPath = "relay" });
                Assert.Equal("Following notifications over the relay.", await messages.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                Assert.Contains("current · direct", model.StatusLine, StringComparison.Ordinal);
                IEstateApi? borrowed = connections.NotificationClient;

                connections.ConnectionPath = ConnectionPaths.Relayed;
                await model.RefreshCommand.ExecuteAsync();
                Assert.NotSame(borrowed, model.Selected!.Client);
                Assert.Contains("current · relayed", model.StatusLine, StringComparison.Ordinal);
                await arrivals.Writer.WriteAsync(new("next") { NotificationPath = "local-network" });
                Assert.Equal("Following notifications over the local network.", await messages.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                Assert.Same(borrowed, connections.NotificationClient);
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Fact]
    public async Task UnavailableDeliveryStaysVisibleThroughBreakthroughNoticesAndKeepAlives()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        var incident = new EventEnvelope(EventVocabulary.Format, "incident", "hold", "attention", "raised",
            "2026-11-23T00:00:00Z", new("subject", "attention-subject"), [], account.Principal, "incident");
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            var unavailable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.Notifications) && model.Notifications.Count > 0) delivered.TrySetResult();
                if (args.PropertyName != nameof(model.NotificationMessage)) return;
                if (model.NotificationMessage.Contains("cannot judge", StringComparison.Ordinal)) unavailable.TrySetResult();
                if (model.NotificationMessage == "Following notifications.") resumed.TrySetResult();
            };
            await model.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("hold") { DeliveryUnavailable = true });
            await unavailable.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await arrivals.Writer.WriteAsync(new("hold"));
            await arrivals.Writer.WriteAsync(new("hold", incident));
            await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("cannot judge", model.NotificationMessage, StringComparison.Ordinal);
            await arrivals.Writer.WriteAsync(new("release") { DeliveryUnavailable = false });
            await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("Following notifications.", model.NotificationMessage);
            model.Selected = null;
            return true;
        });
    }
}
