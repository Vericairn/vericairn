// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

/// <summary>
/// The production path on a first launch: no daemon serves the estate, so Workbench starts one through the real command line
/// beside it, connects over the real transport and opens the estate.
/// </summary>
[Collection("workbench")]
public class RealRuntimeTests(HeadlessFixture fixture)
{
    [Fact]
    public Task OnAFirstLaunchWorkbenchStartsTheDaemonThroughTheCommandLineAndOpensTheEstate() =>
        OpenAndStopAsync(missStopDiscovery: false);

    [Fact]
    public Task CleanupReapsTheRecordedDaemonWhenRuntimeStopCannotDiscoverIt() =>
        OpenAndStopAsync(missStopDiscovery: true);

    [Fact]
    public async Task AStartThatFindsADaemonAlreadyServingConnectsWithoutRefresh()
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        string root = Seed.Temp("wb-already-serving");
        Seed.Init(root);
        // Every daemon a start launches here is held from the moment its receipt names it, and confirmed stopped on every exit path.
        await using var daemons = new LaunchedDaemons(root);
        CliRuntimeManager runtime = CreateRuntimeManager(daemons);
        int discoveries = 0;
        var connected = new List<(DaemonEndpoint Endpoint, DaemonLaunchProcess? Launch)>();
        // The production publication read and transport; only Workbench's first read is made to miss.
        using var connection = new DaemonConnection(root, Discover, (endpoint, launch) =>
        {
            connected.Add((endpoint, launch));
            return DaemonConnection.Connect(endpoint, launch);
        });
        var shell = new ShellViewModel(_ => connection, runtime, new Preferences(Seed.Temp("wb-prefs-already-serving")));
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task open = Task.CompletedTask;
        try
        {
            // Another start brings up the estate's daemon after Workbench looked for one: Workbench's first read of the publication
            // misses it, so Workbench's own start finds the daemon already serving and launches nothing.
            using (var starting = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
            {
                starting.CancelAfter(TestTiming.HangTimeout);
                RuntimeOutcome earlier = await runtime.StartAsync(root, starting.Token);
                Assert.True(earlier.Ok, earlier.Output);
            }
            DaemonLaunchProcess serving = Assert.IsType<DaemonLaunchProcess>(daemons.Held(Assert.Single(daemons.Requests)));

            open = fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: opening.Token));
            bool opened = await TestTiming.CompletesAsync(open, TestContext.Current.CancellationToken);
            Assert.True(opened, $"Workbench did not finish opening the estate within 120 seconds. Status {shell.Status}. Activity {string.Join(" / ", shell.Activity)}");
            await open;

            // Workbench's start launched nothing, so no receipt exists for its request.
            Assert.Equal(2, daemons.Requests.Count);
            Guid request = daemons.Requests[1];
            Assert.Null(daemons.Held(request));
            Assert.Null(DaemonLaunchReceipt.ReadFor(root, request));

            // Without Refresh, Workbench is connected through ordinary discovery to the daemon that was already serving.
            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode was {shell.RuntimeMode}. Status {shell.Status}. Activity {string.Join(" / ", shell.Activity)}");
            Assert.Equal("Example Estate", shell.EstateName);
            Assert.Equal(2, discoveries);
            (DaemonEndpoint endpoint, DaemonLaunchProcess? launch) = Assert.Single(connected);
            Assert.Null(launch);
            Assert.Equal(serving.Receipt.ProcessId, endpoint.ProcessId);
            IEstateApi accepted = Assert.IsAssignableFrom<IEstateApi>(connection.Api);
            Assert.Equal(serving.Receipt.ProcessId, (await accepted.HealthAsync(TestContext.Current.CancellationToken)).ProcessId);
            Assert.DoesNotContain("could not connect to a daemon from its start request", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            opening.Cancel();
            // Let any in-flight opening finish canceling, then stop what was launched and confirm that it exited.
            using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await open.WaitAsync(settle.Token); }
            catch (OperationCanceledException) { }
            await daemons.StopAsync();
        }

        Assert.Contains("no daemon", Seed.Cli("--estate", root, "runtime", "status"), StringComparison.Ordinal);

        DaemonEndpoint? Discover(string estate) => ++discoveries == 1 ? null : DaemonConnection.ReadPublication(estate);
    }

    [Fact]
    public async Task CleanupReapsOnlyAChildThatMatchesTheLaunchReceipt()
    {
        string root = Seed.Temp("wb-cleanup-receipt");
        Seed.Init(root);

        // A test-owned process stands for a launched daemon, so this runs even where local daemon sockets are unavailable.
        using Process child = LaunchPeerTests.StartIdleChild();
        try
        {
            long marker = DaemonLaunchReceipt.ReadCreationMarker(child);
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                RuntimeOutcome result = await CreateRuntimeManager().StopAsync(root, stop.Token);
                Assert.True(result.Ok, result.Output);
                Assert.Contains("no daemon is serving this estate", result.Output, StringComparison.Ordinal);
            }
            Assert.False(child.HasExited);

            // A live PID on its own is insufficient to authorize a signal: a receipt with another creation marker is never held.
            await using (var mismatched = new LaunchedDaemons(root))
            {
                Guid request = mismatched.NextRequest();
                new DaemonLaunchReceipt(child.Id, marker + 1, request).Publish(DaemonLaunchReceipt.PathFor(root, request));
                Assert.Null(mismatched.Held(request));
                await mismatched.StopAsync();
                Assert.Equal(0, mismatched.Signaled);
            }
            Assert.False(child.HasExited);

            // The child its receipt names is held, signaled when nothing else stops it, and confirmed stopped.
            await using (var matched = new LaunchedDaemons(root))
            {
                Guid request = matched.NextRequest();
                var receipt = new DaemonLaunchReceipt(child.Id, marker, request);
                receipt.Publish(DaemonLaunchReceipt.PathFor(root, request));
                Assert.True(matched.Held(request) is { IsAlive: true }, "The receipt must identify the live child.");
                await matched.StopAsync();
                Assert.Equal(1, matched.Signaled);
                Assert.True(DaemonLaunchProcess.IsProvenDead(receipt), "Cleanup must confirm that the child it signaled exited.");
            }
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync(exit.Token);
        }
        finally
        {
            LaunchPeerTests.Stop(child);
        }
    }

    private async Task OpenAndStopAsync(bool missStopDiscovery)
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        string root = Seed.Temp("wb-real-runtime");
        Seed.Init(root);
        // Every daemon this opening launches is held from the moment its receipt names it, and confirmed stopped on every exit path.
        await using var daemons = new LaunchedDaemons(root);
        CliRuntimeManager runtime = CreateRuntimeManager(daemons);
        DaemonEndpoint? missedEndpoint = null;
        int discoveries = 0;
        DaemonEndpoint? connectedEndpoint = null;
        // The production transport, so every stream to the launch address is checked against the real daemon process.
        using var connection = new DaemonConnection(root, Discover, (endpoint, launch) =>
        {
            connectedEndpoint = endpoint;
            return DaemonConnection.Connect(endpoint, launch);
        });
        var shell = new ShellViewModel(_ => connection, runtime, new Preferences(Seed.Temp("wb-prefs-real-runtime")));
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task open = Task.CompletedTask;
        try
        {
            Assert.Contains("no daemon", Seed.Cli("--estate", root, "runtime", "status"), StringComparison.Ordinal);
            open = fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: opening.Token));
            bool opened = await TestTiming.CompletesAsync(open, TestContext.Current.CancellationToken);
            Assert.True(opened, $"Workbench did not finish opening the estate within 120 seconds. Status {shell.Status}. Activity {string.Join(" / ", shell.Activity)}");
            await open;

            Assert.True(shell.HasEstate, shell.Status);
            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode was {shell.RuntimeMode}. Status {shell.Status}. Activity {string.Join(" / ", shell.Activity)}");
            DaemonLaunchProcess? daemon = daemons.Held(Assert.Single(daemons.Requests));
            Assert.True(daemon is { IsAlive: true }, "The CLI receipt must identify the live daemon across processes.");
            DaemonLaunchReceipt receipt = daemon.Receipt;
            Assert.NotNull(missedEndpoint);
            Assert.Equal(receipt.ProcessId, missedEndpoint.ProcessId);
            using (JsonDocument publication = JsonDocument.Parse(File.ReadAllText(DaemonDiscovery.EndpointFilePath(root))))
                Assert.False(publication.RootElement.TryGetProperty("instanceId", out _));
            IEstateApi? accepted = connection.Api;
            Assert.NotNull(accepted);
            HealthResponse health = await accepted.HealthAsync(TestContext.Current.CancellationToken);
            Assert.Equal(receipt.ProcessId, health.ProcessId);
            Assert.Equal(DaemonLaunchReceipt.LaunchAddress(missedEndpoint.Kind, missedEndpoint.Address, receipt.InstanceId), connectedEndpoint?.Address);
            Assert.NotEqual(missedEndpoint.Address, connectedEndpoint?.Address);
            Assert.Contains($"process {receipt.ProcessId},", shell.RuntimeWhere, StringComparison.Ordinal);
            Assert.Equal("Example Estate", shell.EstateName);

            if (missStopDiscovery)
            {
                // Runtime stop cannot discover the daemon, so only the reference held since its launch can stop it.
                string publication = DaemonDiscovery.EndpointFilePath(root);
                string hidden = publication + ".test-hidden";
                File.Move(publication, hidden);
                using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    RuntimeOutcome result = await runtime.StopAsync(root, stop.Token);
                    Assert.True(result.Ok, result.Output);
                    Assert.Contains("no daemon is serving this estate", result.Output, StringComparison.Ordinal);
                }
                Assert.True(daemon.IsAlive, "The discovery miss must leave the launched daemon live before cleanup.");

                await daemons.StopAsync();
                Assert.Equal(1, daemons.Signaled);
                Assert.True(DaemonLaunchProcess.IsProvenDead(receipt), "Cleanup must confirm that the daemon it signaled exited.");
                File.Delete(hidden);
            }
            else
            {
                ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await fixture.UiAsync(() => shell.OpenReleaseAsync(cancellationToken: TestContext.Current.CancellationToken)));
                Assert.Same(page, shell.SelectedDocument);

                // Stopping goes through the same runtime manager and the real command line.
                using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                stopping.CancelAfter(TestTiming.HangTimeout);
                await fixture.UiAsync(() => shell.StopRuntimeAsync(stopping.Token));
                Assert.Equal("unavailable", shell.RuntimeMode);
            }
        }
        finally
        {
            opening.Cancel();
            // Let any in-flight launch finish canceling, then stop what was launched and confirm that it exited.
            using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await open.WaitAsync(settle.Token); }
            catch (OperationCanceledException) { }
            await daemons.StopAsync();
        }

        Assert.Contains("no daemon", Seed.Cli("--estate", root, "runtime", "status"), StringComparison.Ordinal);

        DaemonEndpoint? Discover(string estate)
        {
            DaemonEndpoint? endpoint = DaemonConnection.ReadPublication(estate);
            // The first local read follows the initial status check. The second is Workbench's first read after CLI readiness.
            if (++discoveries != 2) return endpoint;
            missedEndpoint = endpoint;
            return null;
        }
    }

    internal static CliRuntimeManager CreateRuntimeManager() => CreateRuntimeManager(null);

    /// <summary>
    /// The real command line beside these tests, in an isolated environment. With <paramref name="daemons"/>, each start carries a
    /// launch request from it, so it holds each daemon launched, and stopping it runs this manager's ordinary stop first.
    /// </summary>
    internal static CliRuntimeManager CreateRuntimeManager(LaunchedDaemons? daemons)
    {
        string cli = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn");
        Assert.True(File.Exists(cli), "Missing prerequisite: the built vericairn CLI beside the Workbench tests.");
        Func<Guid>? requests = daemons is null ? null : daemons.NextRequest;
        var runtime = new CliRuntimeManager(start =>
        {
            start.FileName = cli;
            ConfigureCliEnvironment(start);
        }, requests);
        if (daemons is { } launched) launched.StopWith(token => runtime.StopAsync(launched.Root, token));
        return runtime;
    }

    internal static void ConfigureCliEnvironment(ProcessStartInfo start)
    {
        string[] names =
        [
            "PATH", "HOME", "TMPDIR", "TMP", "TEMP", "USERPROFILE", "SYSTEMROOT", "WINDIR", "SystemDrive",
            "LOCALAPPDATA", "APPDATA", "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64",
            "XDG_RUNTIME_DIR", "VERICAIRN_HOME",
        ];
        start.Environment.Clear();
        foreach (string name in names)
        {
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        }
        start.Environment["VERICAIRN_TEST_MARKER"] = "workbench-real-runtime";
    }
}
