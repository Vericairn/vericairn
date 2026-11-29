// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Http;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

public sealed class PairedEstateConnectionTests
{
    [Fact]
    public async Task ShowsDirectAndRelayedRoutesAndLosingTheRuntimeClearsItsApi()
    {
        var target = new RuntimeConnection("connection", "runtime.invalid:7443", "estate", "Estate", "pin",
            "device", "key", "principal", null, ["local-network", "relay"], "");
        string state = ConnectionStates.Current;
        string path = ConnectionPaths.Direct;
        using var connection = new PairedEstateConnection(target, (paired, _) =>
        {
            var observation = new ConnectionObservation(state, "now", "checked") { Path = path };
            return Task.FromResult(new ConnectionStatus(paired with { Observed = observation }, state, "checked"));
        }, _ => new VericairnClient(new HttpClient { BaseAddress = new Uri("http://fixture.invalid") }));

        await connection.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("current · direct", connection.Label);
        Assert.NotNull(connection.Api);

        path = ConnectionPaths.Relayed;
        await connection.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("current · relayed", connection.Label);
        Assert.NotNull(connection.Api);

        state = ConnectionStates.Unavailable;
        await connection.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("unavailable · relayed", connection.Label);
        Assert.Equal("unavailable", connection.Mode);
        Assert.Null(connection.Api);
    }
}
