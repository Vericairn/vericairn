// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using Avalonia.Controls;
using Vericairn.Protocol;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteRelayTimerTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Fact]
    public async Task TheAttachedViewChecksADueTicketOnItsFifteenMinuteTimer()
    {
        using var connections = new FakeConnections(estate.Root);
        var clock = new InspectionClock();
        DateTimeOffset now = clock.GetUtcNow();
        await connections.PairAsync("192.168.1.20:7443", "ABCD-EFGH", "Phone", TestContext.Current.CancellationToken);
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        connections.Kept[0] = connections.Kept[0] with
        {
            Profiles = ["local-network", "relay"],
            Relay = new RelayRoute("https://relay.invalid",
                RelayProtocol.Issue(key, RelayProtocol.RandomId(), connections.Kept[0].Device, now.ToUnixTimeSeconds(), 1)),
        };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, clock);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Assert.Equal(TimeSpan.FromMinutes(15), view.TicketTimer.Interval);
                Assert.True(view.TicketTimer.IsEnabled);
                var freshTick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                view.TicketTimer.Tick += (_, _) => freshTick.TrySetResult();
                view.TicketTimer.Interval = TimeSpan.FromMilliseconds(10);
                await freshTick.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(0, connections.ConnectionsMade);

                var checkedTicket = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName != nameof(RemoteViewModel.Busy) || model.Busy || connections.ConnectionsMade == 0) return;
                    // The short interval triggers the probe. Restore the normal cadence before a second accelerated tick.
                    view.TicketTimer.Interval = TimeSpan.FromMinutes(15);
                    checkedTicket.TrySetResult();
                };
                clock.Advance(TimeSpan.FromHours(10));
                await checkedTicket.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(1, connections.ConnectionsMade);

                window.Content = null;
                Assert.False(view.TicketTimer.IsEnabled);
                return true;
            }
            finally { window.Close(); }
        });
    }

    public void Dispose() => estate.Dispose();
}
