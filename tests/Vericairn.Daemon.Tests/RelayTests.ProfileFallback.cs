// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARelayOnlyDeviceUsesTheRelayAtHomeAndAway(bool atHome)
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness runtime = await StartRelayRuntimeAsync(relay);
        RuntimeConnection device = runtime.Pair(runtime.Estate.BuilderId, "Agent", "relay");
        Assert.Equal(["relay"], device.Profiles);
        Assert.NotNull(device.Relay);
        if (!atHome) device = device with { Address = "127.0.0.1:1" };
        var connections = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys) { ConnectRelay = (_, _) => Task.FromResult(relay.Connect()) };

        ConnectionStatus status = await connections.ProbeAsync(device, cancellationToken: TestStop);
        Assert.Equal(ConnectionStates.Current, status.State);
        Assert.Equal(ConnectionPaths.Relayed, status.Path);

        using VericairnClient client = connections.Connect(device);
        Assert.Equal(device.Estate, (await client.HealthAsync(TestStop)).Estate);
        Assert.Equal(ConnectionPaths.Relayed, client.ConnectionPath);
    }
}
