// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task ReusedStreamsReportTheirOwnPathAndObserversCannotInterfereWithWrites()
    {
        using var home = new Scratch(Directory.CreateTempSubdirectory("vericairn-client-path-"));
        var keys = new FileKeyStore(home.Path);
        string device = Ulid.NewUlid().Value;
        string publicKey = Base64Url.EncodeToString(keys.Create(device));
        var connection = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", Ulid.NewUlid().Value, null,
            publicKey, device, publicKey, Ulid.NewUlid().Value, null, ["local-network", "relay"], "");
        using var client = VericairnClient.LocalNetwork(connection, new DeviceRequestSigner(keys, device));
        using var directBytes = new MemoryStream();
        using var relayedBytes = new MemoryStream();
        using Stream direct = client.TrackConnectionPath(directBytes, ConnectionPaths.Direct);
        using Stream relayed = client.TrackConnectionPath(relayedBytes, ConnectionPaths.Relayed);
        var changes = new List<string?>();
        client.ConnectionPathChanged += (_, _) => throw new InvalidOperationException("A failing path observer.");
        client.ConnectionPathChanged += (_, _) => changes.Add(client.ConnectionPath);

        Assert.Equal("local-network", client.Transport);
        Assert.Null(client.ConnectionPath);
        await direct.WriteAsync("first"u8.ToArray(), TestStop);
        Assert.Equal("local-network", client.Transport);
        Assert.Equal(ConnectionPaths.Direct, client.ConnectionPath);
        await relayed.WriteAsync("second"u8.ToArray(), TestStop);
        Assert.Equal("local-network", client.Transport);
        Assert.Equal(ConnectionPaths.Relayed, client.ConnectionPath);
        direct.Write("third"u8);
        Assert.Equal("local-network", client.Transport);
        Assert.Equal(ConnectionPaths.Direct, client.ConnectionPath);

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
        // The registration's own log line is the signal. The ceiling only stops a hung test and never decides readiness.
        await ready.Task.WaitAsync(TestTiming.HangTimeout, TestStop);

        RuntimeConnection phone = runtime.Pair(runtime.Estate.BuilderId);
        Assert.NotNull(phone.Relay);
        // A client that holds a relay route gives its direct connection two seconds on its clock, then turns to the relay.
        // A loaded machine takes longer than that to connect directly. These clients' clock reads the system's time and
        // fires its timers only when moved, so the address decides each client's path, not the machine's load.
        var store = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys)
        {
            Clock = new ManualTime(DateTimeOffset.UtcNow, running: true),
            ConnectRelay = (_, _) => Task.FromResult(relay.Connect()),
        };
        using VericairnClient direct = store.Connect(phone);
        using VericairnClient relayed = store.Connect(phone with { Address = "127.0.0.1:1" });
        var changes = new List<string?>();
        relayed.ConnectionPathChanged += (_, _) => changes.Add(relayed.ConnectionPath);
        Assert.Null(direct.ConnectionPath);
        Assert.Null(relayed.ConnectionPath);

        Assert.Equal(phone.Estate, (await direct.HealthAsync(TestStop)).Estate);
        Assert.Equal(phone.Estate, (await relayed.HealthAsync(TestStop)).Estate);
        Assert.Equal("local-network", direct.Transport);
        Assert.Equal("local-network", relayed.Transport);
        Assert.Equal(ConnectionPaths.Direct, direct.ConnectionPath);
        Assert.Equal(ConnectionPaths.Relayed, relayed.ConnectionPath);
        _ = await relayed.StatusAsync(TestStop);
        Assert.Equal([ConnectionPaths.Relayed], changes);

        (_, Problem? refusal) = await relayed.IssuePairingAsync(new PairingIssueRequest(phone.Principal, phone.Principal), TestStop);
        Assert.Contains("refused over the relay", Assert.IsType<Problem>(refusal).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APhoneWithASkewedClockCanProbeAndReadOverTheRelay()
    {
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness runtime = await StartRelayRuntimeAsync(relay, systemClock: false);
        RuntimeConnection phone = runtime.Pair(runtime.Estate.BuilderId) with { Address = "127.0.0.1:1" };
        Assert.NotNull(phone.Relay);
        runtime.Time.Advance(RequestSigning.MaxSkew + TimeSpan.FromMinutes(1));
        var store = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys)
        {
            UseRuntimeTime = true,
            ConnectRelay = (_, _) => Task.FromResult(relay.Connect()),
        };

        ConnectionStatus probe = await store.ProbeAsync(phone, cancellationToken: TestStop);
        Assert.Equal(ConnectionStates.Current, probe.State);
        Assert.Equal(ConnectionPaths.Relayed, probe.Path);

        using VericairnClient client = store.Connect(probe.Connection);
        Assert.Equal(phone.Estate, (await client.HealthAsync(TestStop)).Estate);
        Assert.False((await client.StatusAsync(TestStop)).HasErrors);
        Assert.Equal(ConnectionPaths.Relayed, client.ConnectionPath);
    }

    [Theory]
    [InlineData(960, "16 minutes ahead of")]
    [InlineData(-86460, "24 hours behind")]
    public async Task ARelayCapablePhoneAtHomeReportsSkewBeyondTheCredentialWindow(int seconds, string estimate)
    {
        // Kestrel's Date on a credential refusal comes from the system clock.
        await using var relay = new InProcessRelay(TimeProvider.System);
        await using LocalNetworkHarness runtime = await StartRelayRuntimeAsync(relay);
        RuntimeConnection phone = runtime.Pair(runtime.Estate.BuilderId);
        Assert.NotNull(phone.Relay);
        // Let the phone keep its real UTC offset for the TLS Date comparison. Hold its SDK timers so
        // a slow direct connection can finish its clock proof without hitting the fallback deadline.
        // A wall-clock hang guard still bounds the network calls.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        stop.CancelAfter(TestTiming.HangTimeout);
        var directStore = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys)
        {
            Clock = SkewJourneyPhoneClock(0),
        };
        using (VericairnClient direct = directStore.Connect(phone, Timeout.InfiniteTimeSpan))
        {
            Assert.Equal(phone.Estate, (await direct.HealthAsync(stop.Token)).Estate);
            Assert.Equal(ConnectionPaths.Direct, direct.ConnectionPath);
        }

        var store = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys)
        {
            Clock = SkewJourneyPhoneClock(seconds),
            UseRuntimeTime = true,
            ConnectRelay = (_, _) => Task.FromResult(relay.Connect()),
        };

        ConnectionStatus probe = await store.ProbeAsync(phone, Timeout.InfiniteTimeSpan, cancellationToken: stop.Token);
        Assert.Equal(ConnectionStates.Unavailable, probe.State);
        Assert.Contains("The phone's clock may be wrong", probe.Message, StringComparison.Ordinal);
        Assert.Contains(estimate, probe.Message, StringComparison.Ordinal);
        Assert.Equal(ConnectionPaths.Direct, probe.Path);

        using VericairnClient client = store.Connect(phone, Timeout.InfiniteTimeSpan);
        ClientUnavailableException unavailable = await Assert.ThrowsAsync<ClientUnavailableException>(() => client.HealthAsync(stop.Token));
        Assert.Contains("The phone's clock may be wrong", unavailable.Message, StringComparison.Ordinal);
        Assert.Contains(estimate, unavailable.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AColdProbeReadAndSignedWriteFitInOneRelayJoinWindow()
    {
        var relayClock = new ManualTime(DateTimeOffset.UtcNow);
        await using var relay = new InProcessRelay(relayClock);
        await using LocalNetworkHarness runtime = await StartRelayRuntimeAsync(relay);
        RuntimeConnection phone = runtime.Pair(runtime.Estate.BuilderId) with { Address = "127.0.0.1:1" };
        Assert.NotNull(phone.Relay);
        // Hold the relay within one ten-second rate window even if startup or the client operations run slowly.
        relayClock.Advance(DateTimeOffset.UtcNow - relayClock.GetUtcNow());
        int joins = 0;
        var store = new RuntimeConnections(runtime.DeviceHome, runtime.DeviceKeys)
        {
            Clock = new SkewedPhoneClock(TimeSpan.FromMinutes(-6)),
            UseRuntimeTime = true,
            ConnectRelay = (_, _) =>
            {
                Interlocked.Increment(ref joins);
                return Task.FromResult(relay.Connect());
            },
        };

        ConnectionStatus probe = await store.ProbeAsync(phone, cancellationToken: TestStop);
        Assert.Equal(ConnectionStates.Current, probe.State);
        Assert.Equal(ConnectionPaths.Relayed, probe.Path);

        using VericairnClient reader = store.Connect(probe.Connection);
        Assert.Equal(phone.Estate, (await reader.HealthAsync(TestStop)).Estate);
        Assert.False((await reader.StatusAsync(TestStop)).HasErrors);
        Assert.Equal(ConnectionPaths.Relayed, reader.ConnectionPath);

        using VericairnClient writer = store.Connect(probe.Connection);
        using JsonDocument body = JsonDocument.Parse("""
            {"key":"RELAY-SIGNED","kind":"ordinary","title":"Signed over the relay","intent":"Exercise a signed relay write.",
             "scope":["tests"],"exitQuestion":"Signed?","inputs":[],"deliverables":["evidence"]}
            """);
        var request = new NewRecordRequest("work-order", phone.Principal, body.RootElement);
        WriteOutcome outcome = await DeviceSignedRecords.WriteAsync(writer, request, runtime.DeviceKeys, phone.Device, cancellationToken: TestStop);
        Assert.True(outcome.Ok, outcome.Problem?.Message);
        Assert.Equal(ConnectionPaths.Relayed, writer.ConnectionPath);
        Assert.Equal(phone.Device, Assert.Single(runtime.Estate.Load().ById[outcome.Written!.Id].Signatures).Device);
        Assert.Equal(3, Volatile.Read(ref joins));
    }

    private static ManualTime SkewJourneyPhoneClock(int seconds)
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow, running: true);
        clock.Advance(TimeSpan.FromSeconds(seconds));
        return clock;
    }

    private sealed class SkewedPhoneClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + offset;
    }
}
