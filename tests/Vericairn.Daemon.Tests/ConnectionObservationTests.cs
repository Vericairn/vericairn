// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed class ConnectionObservationTests
{
    [Fact]
    public async Task ConcurrentChecksOfAReachableRuntimeReportCurrentOnTheDirectPath()
    {
        CancellationToken stop = TestContext.Current.CancellationToken;
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(systemClock: true);
        RuntimeConnection paired = harness.Pair(harness.Estate.BuilderId);
        for (int round = 0; round < 5; round++)
        {
            Task<ConnectionStatus>[] calls = [.. Enumerable.Range(0, 8)
                .Select(_ => harness.Connections.ProbeAsync(paired, cancellationToken: stop))];
            Assert.All(await Task.WhenAll(calls), status =>
            {
                Assert.Equal(ConnectionStates.Current, status.State);
                Assert.Equal(ConnectionPaths.Direct, status.Path);
            });
        }
    }

    [Fact]
    public async Task FortyConcurrentProbesWaitForTheConnectionsLockAndReturnAnObservation()
    {
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-connections-");
        try
        {
            (RuntimeConnections store, RuntimeConnection paired, string lockPath) = await KeepWithoutKey(home);

            for (int round = 0; round < 5; round++)
            {
                Task<ConnectionStatus>[] calls;
                using (var writer = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    calls = [.. Enumerable.Range(0, 8).Select(_ => store.ProbeAsync(paired, cancellationToken: TestContext.Current.CancellationToken))];
                    Assert.All(calls, call => Assert.False(call.IsCompleted));
                }

                Assert.All(await Task.WhenAll(calls), status =>
                {
                    Assert.Equal(ConnectionStates.Unavailable, status.State);
                    Assert.Contains("no longer holds the key", status.Message, StringComparison.Ordinal);
                });
            }

            Assert.Equal(ConnectionStates.Unavailable, store.Find(paired.Id)?.Observed?.State);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AProbeReportsWhenItCouldNotSaveItsObservationAndAnyRenewedTicket()
    {
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-connections-");
        try
        {
            (RuntimeConnections store, RuntimeConnection paired, string lockPath) = await KeepWithoutKey(home);
            using var writer = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            ConnectionStatus status = await store.ProbeAsync(paired, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(ConnectionStates.Unavailable, status.State);
            Assert.Contains("no longer holds the key", status.Message, StringComparison.Ordinal);
            Assert.Contains("Timed out waiting for connections.lock", status.Message, StringComparison.Ordinal);
            Assert.Contains("could not save its observation or any renewed relay ticket", status.Message, StringComparison.Ordinal);
            Assert.Equal(status.Message, status.Connection.Observed?.Message);
            Assert.Null(Assert.IsType<RuntimeConnection>(store.Find(paired.Id)).Observed);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    private static async Task<(RuntimeConnections Store, RuntimeConnection Paired, string LockPath)> KeepWithoutKey(DirectoryInfo home)
    {
        DirectoryInfo connections = home.CreateSubdirectory("connections");
        var store = new RuntimeConnections(home.FullName, new FileKeyStore(home.FullName));
        string id = Ulid.NewUlid().Value;
        var paired = new RuntimeConnection(id, "runtime.invalid:7443", "estate", null, "pin", id, "key", "principal", null,
            ["local-network"], "");
        await File.WriteAllBytesAsync(Path.Combine(connections.FullName, id + ".json"),
            JsonSerializer.SerializeToUtf8Bytes(paired, ProtocolJson.Options), TestContext.Current.CancellationToken);
        return (store, paired, Path.Combine(connections.FullName, "connections.lock"));
    }
}
