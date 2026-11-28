// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task ReusedStreamsReportTheirOwnPathAndObserversCannotInterfereWithWrites()
    {
        using var client = new VericairnClient(new HttpClient());
        using var directBytes = new MemoryStream();
        using var relayedBytes = new MemoryStream();
        using Stream direct = client.TrackConnectionPath(directBytes, ConnectionPaths.Direct);
        using Stream relayed = client.TrackConnectionPath(relayedBytes, ConnectionPaths.Relayed);
        var changes = new List<string?>();
        client.ConnectionPathChanged += (_, _) => throw new InvalidOperationException("A failing path observer.");
        client.ConnectionPathChanged += (_, _) => changes.Add(client.ConnectionPath);

        await direct.WriteAsync("first"u8.ToArray(), TestStop);
        Assert.Equal(ConnectionPaths.Direct, client.Transport);
        await relayed.WriteAsync("second"u8.ToArray(), TestStop);
        Assert.Equal(ConnectionPaths.Relayed, client.Transport);
        direct.Write("third"u8);
        Assert.Equal(ConnectionPaths.Direct, client.Transport);

        Assert.Equal([ConnectionPaths.Direct, ConnectionPaths.Relayed, ConnectionPaths.Direct], changes);
        Assert.Equal("firstthird"u8.ToArray(), directBytes.ToArray());
        Assert.Equal("second"u8.ToArray(), relayedBytes.ToArray());
    }

    [Fact]
    public async Task ActivePairedClientsReportThePathsUsedByTheirRequests()
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LocalNetworkHarness runtime = await LocalNetworkHarness.StartAsync(systemClock: true,
            relay: new Uri("https://relay.invalid"), connectRelay: (_, _) => Task.FromResult(relay.Connect()),
            log: message => { if (message == "relay registration current") ready.TrySetResult(); });
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestStop);

        RuntimeConnection phone = runtime.Pair(runtime.Estate.BuilderId);
        Assert.NotNull(phone.Relay);
        var store = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys) { ConnectRelay = (_, _) => Task.FromResult(relay.Connect()) };
        using VericairnClient direct = store.Connect(phone);
        using VericairnClient relayed = store.Connect(phone with { Address = "127.0.0.1:1" });
        var changes = new List<string?>();
        relayed.ConnectionPathChanged += (_, _) => changes.Add(relayed.ConnectionPath);
        Assert.Null(direct.ConnectionPath);
        Assert.Null(relayed.ConnectionPath);

        Assert.Equal(phone.Estate, (await direct.HealthAsync(TestStop)).Estate);
        Assert.Equal(phone.Estate, (await relayed.HealthAsync(TestStop)).Estate);
        Assert.Equal(ConnectionPaths.Direct, direct.Transport);
        Assert.Equal(ConnectionPaths.Relayed, relayed.Transport);
        _ = await relayed.StatusAsync(TestStop);
        Assert.Equal([ConnectionPaths.Relayed], changes);

        (_, Problem? refusal) = await relayed.IssuePairingAsync(new PairingIssueRequest(phone.Principal, phone.Principal), TestStop);
        Assert.Contains("refused over the relay", Assert.IsType<Problem>(refusal).Message, StringComparison.Ordinal);
    }
}
