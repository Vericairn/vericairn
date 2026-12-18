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
    public async Task CleanupReapsOnlyAChildThatMatchesTheLaunchReceipt()
    {
        string root = Seed.Temp("wb-cleanup-receipt");
        Seed.Init(root);
        Guid instanceId = Guid.NewGuid();
        string receiptPath = DaemonLaunchReceipt.PathFor(root, instanceId);

        // Keep a test-owned process live even on hosts where local daemon sockets are unavailable.
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardInput = true };
        start.ArgumentList.Add("hash-object");
        start.ArgumentList.Add("--stdin");
        ConfigureCliEnvironment(start);
        using Process child = Process.Start(start)!;
        try
        {
            DaemonLaunchReceipt.Publish(receiptPath, child, instanceId);
            DaemonLaunchReceipt receipt = Assert.IsType<DaemonLaunchReceipt>(DaemonLaunchReceipt.ReadFor(root, instanceId));
            Assert.True(receipt.Matches(child));

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            RuntimeOutcome result = await CreateRuntimeManager().StopAsync(root, stop.Token);
            Assert.True(result.Ok, result.Output);
            Assert.Contains("no daemon is serving this estate", result.Output, StringComparison.Ordinal);
            Assert.False(child.HasExited);

            // A live PID on its own is insufficient to authorize a signal.
            File.Delete(receiptPath);
            (receipt with { CreationMarker = receipt.CreationMarker + 1 }).Publish(receiptPath);
            Assert.False(await ReapRecordedDaemonAsync(root));
            Assert.False(child.HasExited);

            File.Delete(receiptPath);
            receipt.Publish(receiptPath);
            using var held = DaemonLaunchProcess.Open(receipt);
            Assert.NotNull(held);
            File.Delete(receiptPath);
            Assert.True(await ReapAsync(held), "Fallback must reap the child recorded by the launcher.");
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync(exit.Token);
            Assert.True(child.HasExited);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync(exit.Token);
        }
    }

    [Fact]
    public async Task NextUnixLaunchRetiresAHardKilledDaemonsReceiptAndLeavesItsSocket()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows releases named pipes with the last process handle.");
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();

        string root = Seed.Temp("wb-stale-launch");
        Seed.Init(root);
        CliRuntimeManager runtime = CreateRuntimeManager();
        string directory = Path.GetDirectoryName(DaemonDiscovery.EndpointFilePath(root))!;
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        startup.CancelAfter(TestTiming.HangTimeout);
        try
        {
            DaemonLaunchReceipt first = await StartAndReadReceiptAsync();
            string firstSocket = Assert.IsType<string>(first.SocketPath);
            string firstReceipt = DaemonLaunchReceipt.PathIn(directory, first.InstanceId);
            using DaemonLaunchProcess? process = DaemonLaunchProcess.Open(first);
            Assert.NotNull(process);
            Assert.True(File.Exists(firstSocket));
            Assert.True(await ReapAsync(process), "The first daemon must be hard-killed after it binds its own socket.");
            Assert.True(File.Exists(firstSocket), "A hard kill leaves the first daemon's socket behind.");
            Assert.True(File.Exists(firstReceipt));

            DaemonLaunchReceipt successor = await StartAndReadReceiptAsync();
            string successorSocket = Assert.IsType<string>(successor.SocketPath);
            Assert.NotEqual(firstSocket, successorSocket);
            // No operation on macOS or Linux removes exactly the socket the first daemon bound, so the successor leaves it.
            Assert.True(File.Exists(firstSocket), "The successor must leave the first daemon's socket in place.");
            // The first receipt is retired through the descriptor that verified it: emptied in place, never removed by name.
            Assert.True(File.Exists(firstReceipt), "The successor must not remove the first receipt by name.");
            Assert.Empty(File.ReadAllBytes(firstReceipt));
            Assert.Null(DaemonLaunchReceipt.ReadIn(directory, first.InstanceId));
            Assert.True(File.Exists(successorSocket));
        }
        finally
        {
            try
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await runtime.StopAsync(root, stop.Token);
            }
            catch (OperationCanceledException) { }
            finally
            {
                // Clean both attempted launches, including a failed successor with no publication.
                foreach (string path in LaunchReceiptPaths(root).ToArray())
                {
                    if (!Guid.TryParseExact(Path.GetFileName(path), "N", out Guid id)
                        || DaemonLaunchReceipt.ReadIn(directory, id) is not { } receipt) continue;
                    using DaemonLaunchProcess? process = DaemonLaunchProcess.Open(receipt);
                    if ((process is not null && await ReapAsync(process)) || DaemonLaunchProcess.IsProvenDead(receipt))
                        RemoveLaunchArtifacts(root, receipt);
                }
            }
        }

        async Task<DaemonLaunchReceipt> StartAndReadReceiptAsync()
        {
            RuntimeOutcome outcome = await runtime.StartAsync(root, startup.Token);
            Assert.True(outcome.Ok, outcome.Output);
            DaemonInstance launch = Assert.IsType<DaemonInstance>(outcome.Launch);
            return Assert.IsType<DaemonLaunchReceipt>(DaemonLaunchReceipt.ReadIn(directory, launch.InstanceId));
        }
    }

    private async Task OpenAndStopAsync(bool missStopDiscovery)
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        string root = Seed.Temp("wb-real-runtime");
        Seed.Init(root);
        CliRuntimeManager runtime = CreateRuntimeManager();
        DaemonEndpoint? missedEndpoint = null;
        int discoveries = 0;
        DaemonLaunchProcess? daemon = null;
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
            DaemonLaunchReceipt receipt = Assert.IsType<DaemonLaunchReceipt>(ReadOnlyTestLaunch(root));
            daemon = DaemonLaunchProcess.Open(receipt);
            Assert.True(daemon is { IsAlive: true }, "The CLI receipt must identify the live daemon across processes.");
            Assert.NotNull(missedEndpoint);
            Assert.Equal(receipt.ProcessId, missedEndpoint.ProcessId);
            using JsonDocument publication = JsonDocument.Parse(File.ReadAllText(DaemonDiscovery.EndpointFilePath(root)));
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
                await ReapAfterStopMissAsync(root, runtime, daemon!);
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
            try
            {
                // Let any in-flight launch finish canceling before reading the identity it wrote.
                using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await open.WaitAsync(settle.Token); }
                catch (OperationCanceledException) { }

                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await runtime.StopAsync(root, stop.Token); }
                catch (OperationCanceledException) { }
            }
            finally
            {
                using (daemon)
                {
                    if (daemon is null) await ReapRecordedDaemonAsync(root);
                    else if (await ReapAsync(daemon)) RemoveLaunchArtifacts(root, daemon.Receipt);
                }
            }
        }

        Assert.Contains("no daemon", Seed.Cli("--estate", root, "runtime", "status"), StringComparison.Ordinal);

        DaemonEndpoint? Discover(string estate)
        {
            DaemonEndpoint? endpoint = DaemonDiscovery.Discover(estate);
            // The first local read follows the initial status check. The second is Workbench's first read after CLI readiness.
            if (++discoveries != 2) return endpoint;
            missedEndpoint = endpoint;
            return null;
        }
    }

    internal static CliRuntimeManager CreateRuntimeManager()
    {
        string cli = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn");
        Assert.True(File.Exists(cli), "Missing prerequisite: the built vericairn CLI beside the Workbench tests.");
        return new CliRuntimeManager(start =>
        {
            start.FileName = cli;
            ConfigureCliEnvironment(start);
        });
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

    private static async Task ReapAfterStopMissAsync(string root, CliRuntimeManager runtime, DaemonLaunchProcess daemon)
    {
        string publication = DaemonDiscovery.EndpointFilePath(root);
        string hidden = publication + ".test-hidden";
        bool reaped = false;
        File.Move(publication, hidden);
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            RuntimeOutcome result = await runtime.StopAsync(root, stop.Token);
            Assert.True(result.Ok, result.Output);
            Assert.Contains("no daemon is serving this estate", result.Output, StringComparison.Ordinal);
            Assert.True(daemon.IsAlive, "The discovery miss must leave the recorded child live before fallback.");
            reaped = await ReapAsync(daemon);
            Assert.True(reaped, "Fallback must reap the child recorded by the launcher.");
            Assert.False(daemon.IsAlive);
        }
        finally
        {
            // If an assertion failed, restore discovery so the outer cleanup can also try normal shutdown.
            if (reaped || DaemonLaunchProcess.IsProvenDead(daemon.Receipt))
            {
                RemoveLaunchArtifacts(root, daemon.Receipt);
                File.Delete(hidden);
            }
            else File.Move(hidden, publication);
        }
    }

    // This isolated test estate starts at most one daemon. A failed opening may have only its receipt.
    private static DaemonLaunchReceipt? ReadOnlyTestLaunch(string root)
    {
        string? path = LaunchReceiptPaths(root).SingleOrDefault();
        return Guid.TryParseExact(Path.GetFileName(path), "N", out Guid id) ? DaemonLaunchReceipt.ReadFor(root, id) : null;
    }

    private static IEnumerable<string> LaunchReceiptPaths(string root)
    {
        string directory = DaemonLaunchReceipt.DirectoryFor(root);
        return Directory.Exists(directory) ? Directory.EnumerateFiles(directory)
            .Where(file => Guid.TryParseExact(Path.GetFileName(file), "N", out _)) : [];
    }

    private static void RemoveLaunchArtifacts(string root, DaemonLaunchReceipt receipt) =>
        receipt.RemoveArtifacts(Path.GetDirectoryName(DaemonDiscovery.EndpointFilePath(root))!);

    private static async Task<bool> ReapRecordedDaemonAsync(string root)
    {
        DaemonLaunchReceipt? receipt = ReadOnlyTestLaunch(root);
        if (receipt is null) return false;

        using DaemonLaunchProcess? daemon = DaemonLaunchProcess.Open(receipt);
        if (daemon is null || !await ReapAsync(daemon)) return false;
        RemoveLaunchArtifacts(root, receipt);
        return true;
    }

    private static async Task<bool> ReapAsync(DaemonLaunchProcess daemon)
    {
        if (!daemon.IsAlive || !daemon.TryKill()) return false;
        using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await daemon.WaitForExitAsync(exit.Token);
        return true;
    }
}
