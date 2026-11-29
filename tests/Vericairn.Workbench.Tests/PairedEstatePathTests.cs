// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Avalonia.Threading;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Updates;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class PairedEstatePathTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task OpeningAKeptEstateShowsTheActiveClientsPathBetweenChecks()
    {
        string root = Seed.Temp("wb-paired-estate");
        string principal = Seed.Init(root);
        using var service = new ServiceConnection(root);
        var target = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", "estate", "Example Estate",
            "pin", Ulid.NewUlid().Value, "key", principal, "Operator", ["local-network", "relay"], "");
        RuntimeConnections store = Keep(target);
        var runtime = new FakeRuntimeManager();
        IEstateApi client = DispatchProxy.Create<IEstateApi, PairedApi>();
        var pairedApi = (PairedApi)client;
        pairedApi.Target = service.Api!;
        var probeCount = 0;
        using var shell = new ShellViewModel(_ => throw new InvalidOperationException("Do not open a local runtime."), runtime,
            new Preferences(Seed.Temp("wb-paired-preferences")), new ReleaseUpdates(new RecordedReleaseSource(null)), store,
            paired => new PairedEstateConnection(paired, (connection, _) =>
            {
                probeCount++;
                return Task.FromResult(Observation(connection));
            }, _ => client));

        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell);
            window.Show();
            try
            {
                Assert.Contains(shell.PairedEstates, estate => estate.Id == target.Id);
                await shell.OpenPairedEstateAsync(target.Id, TestContext.Current.CancellationToken);
                Assert.True(shell.HasEstate, shell.Status);
                Assert.Equal(target.EstateName, shell.EstateName);
                Assert.Equal(principal, shell.ActingPrincipalId);
                Assert.False(shell.CanManageRuntime);
                Assert.Equal("current · direct", window.RuntimeText.Text);

                await Task.Run(() => pairedApi.ChangeConnectionPath(ConnectionPaths.Relayed), TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("current · relayed", window.RuntimeText.Text);

                pairedApi.ChangeConnectionPath(ConnectionPaths.Direct);
                Assert.Equal("current · direct", window.RuntimeText.Text);
                Assert.Equal(1, probeCount);
                Assert.Empty(runtime.Calls);
            }
            finally { window.Close(); }
        });
    }

    internal static RuntimeConnections Keep(RuntimeConnection target, TimeProvider? clock = null)
    {
        string home = Seed.Temp("wb-paired-home");
        string directory = Directory.CreateDirectory(Path.Combine(home, "connections")).FullName;
        File.WriteAllBytes(Path.Combine(directory, target.Id + ".json"), JsonSerializer.SerializeToUtf8Bytes(target, ProtocolJson.Options));
        return new RuntimeConnections(home) { Clock = clock ?? TimeProvider.System };
    }

    internal static ConnectionStatus Observation(RuntimeConnection connection)
    {
        var observed = new ConnectionObservation(ConnectionStates.Current, "now", "checked") { Path = ConnectionPaths.Direct };
        return new ConnectionStatus(connection with { Observed = observed }, observed.State, observed.Message);
    }

    public class PairedApi : FirstLaunchTests.ApiMeter, IPairedConnectionPath
    {
        public string? ConnectionPath { get; private set; }
        public event EventHandler? ConnectionPathChanged;

        public void ChangeConnectionPath(string path)
        {
            ConnectionPath = path;
            ConnectionPathChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
