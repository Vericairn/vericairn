// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.Threading;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemotePairedPathTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Fact]
    public async Task ScreenFollowsTheActiveClientAcrossPathsBetweenChecks()
    {
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = ConnectionPaths.Direct };
        await connections.PairAsync("192.168.1.20:7443", "ABCD-EFGH", "Phone", TestContext.Current.CancellationToken);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                TextBlock status = view.FindControl<TextBlock>("StatusText")!;
                Assert.Contains("current · direct", status.Text, StringComparison.Ordinal);
                FakeConnections.CountingApi client = Assert.IsType<FakeConnections.CountingApi>(connections.ActiveClient, exactMatch: false);

                await Task.Run(() => client.ChangeConnectionPath(ConnectionPaths.Relayed), TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("current · relayed", status.Text, StringComparison.Ordinal);
                Assert.Equal("current · relayed", model.Node!.State);

                client.ChangeConnectionPath(ConnectionPaths.Direct);
                Assert.Contains("current · direct", status.Text, StringComparison.Ordinal);
                Assert.Equal(1, connections.ConnectionsMade);
                return true;
            }
            finally { window.Close(); }
        });
    }

    public void Dispose() => estate.Dispose();
}
