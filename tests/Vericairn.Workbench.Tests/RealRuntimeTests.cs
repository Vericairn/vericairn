// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Vericairn.Cli;
using Vericairn.Records.Signing;

namespace Vericairn.Workbench.Tests;

/// <summary>
/// The production path on a first launch: no daemon serves the estate, so Workbench starts one through the real command line
/// beside it (not a stand-in), connects over the real transport and opens the estate. Release 0.3.0 waited here forever.
/// </summary>
[Collection("workbench")]
public class RealRuntimeTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task OnAFirstLaunchWorkbenchStartsTheDaemonThroughTheCommandLineAndOpensTheEstate()
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        string root = Seed.Temp("wb-real-runtime");
        Seed.Init(root);
        string cli = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn");
        Assert.True(File.Exists(cli), "Missing prerequisite: the built vericairn CLI beside the Workbench tests.");
        string? previous = Environment.GetEnvironmentVariable("VERICAIRN_CLI");
        Environment.SetEnvironmentVariable("VERICAIRN_CLI", cli);
        var runtime = new CliRuntimeManager();
        var shell = new ShellViewModel(r => new DaemonConnection(r), runtime, new Preferences(Seed.Temp("wb-prefs-real-runtime")));
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task open = Task.CompletedTask;
        try
        {
            Assert.Equal(0, Seed.Run("--estate", root, "runtime", "status"));
            open = fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: opening.Token));
            bool opened = await TestTiming.CompletesAsync(open, TestContext.Current.CancellationToken);
            Assert.True(opened, $"Workbench did not finish opening the estate within 120 seconds; status: {shell.Status}; activity: {string.Join(" / ", shell.Activity)}");
            await open;
            Assert.True(shell.HasEstate, shell.Status);
            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode was {shell.RuntimeMode}; status: {shell.Status}; activity: {string.Join(" / ", shell.Activity)}");
            using Process? daemon = StartedDaemon(root);
            Assert.NotNull(daemon);
            Assert.Contains($"process {daemon.Id},", shell.RuntimeWhere, StringComparison.Ordinal);
            Assert.Equal("Example Estate", shell.EstateName);

            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await fixture.UiAsync(() => shell.OpenReleaseAsync(cancellationToken: TestContext.Current.CancellationToken)));
            Assert.Same(page, shell.SelectedDocument);

            // Stopping goes through the same runtime manager and the real command line.
            await fixture.UiAsync(shell.StopRuntimeAsync);
            Assert.Equal("unavailable", shell.RuntimeMode);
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
                try
                {
                    // Even a clean "runtime stop" may mean discovery found nothing. Use this launch's PID.
                    using Process? daemon = StartedDaemon(root);
                    if (daemon is not null)
                    {
                        try { daemon.Kill(entireProcessTree: true); }
                        catch (Exception exception) when (exception is (InvalidOperationException or Win32Exception) && daemon.HasExited) { }
                        using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await daemon.WaitForExitAsync(exit.Token);
                    }
                }
                finally { Environment.SetEnvironmentVariable("VERICAIRN_CLI", previous); }
            }
        }

        Assert.Contains("no daemon", Seed.Cli("--estate", root, "runtime", "status"), StringComparison.Ordinal);
    }

    private static Process? StartedDaemon(string root)
    {
        string receipt = DaemonLifecycle.DaemonLaunchPath(root);
        if (!File.Exists(receipt)) return null;
        string[] identity = File.ReadAllText(receipt).Split(' ');
        if (identity is not [string processId, string startedAt]
            || !int.TryParse(processId, CultureInfo.InvariantCulture, out int pid)
            || !long.TryParse(startedAt, CultureInfo.InvariantCulture, out long started)) return null;

        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == started) return process;
        }
        catch (ArgumentException) { } // The PID is no longer running.
        catch (InvalidOperationException) when (process?.HasExited == true) { }
        process?.Dispose();
        return null;
    }
}
