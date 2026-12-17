// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Vericairn.Cli;
using Vericairn.Protocol;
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
        string receiptPath = DaemonLifecycle.DaemonLaunchPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(receiptPath)!);

        // Keep a test-owned process live even on hosts where local daemon sockets are unavailable.
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardInput = true };
        start.ArgumentList.Add("hash-object");
        start.ArgumentList.Add("--stdin");
        ConfigureCliEnvironment(start);
        using Process child = Process.Start(start)!;
        try
        {
            Guid instanceId = Guid.NewGuid();
            DaemonLaunchReceipt.Publish(receiptPath, child, instanceId);
            DaemonLaunchReceipt receipt = Assert.IsType<DaemonLaunchReceipt>(DaemonLaunchReceipt.Read(receiptPath));
            Assert.True(receipt.Matches(child));

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            RuntimeOutcome result = await CreateRuntimeManager().StopAsync(root, stop.Token);
            Assert.True(result.Ok, result.Output);
            Assert.Contains("no daemon is serving this estate", result.Output, StringComparison.Ordinal);
            Assert.False(child.HasExited);

            // A live PID on its own is insufficient to authorize a signal.
            File.WriteAllText(receiptPath, FormattableString.Invariant($"{receipt.ProcessId} {receipt.CreationMarker ^ 1} {instanceId:N}"));
            Assert.False(await ReapRecordedDaemonAsync(root));
            Assert.False(child.HasExited);

            DaemonLaunchReceipt.Publish(receiptPath, child, instanceId);
            Assert.True(await ReapRecordedDaemonAsync(root), "Fallback must reap the child recorded by the launcher.");
            Assert.True(child.HasExited);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync(exit.Token);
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
        using var connection = new DaemonConnection(root, Discover, endpoint => new VericairnClient(endpoint));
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
            DaemonLaunchReceipt receipt = Assert.IsType<DaemonLaunchReceipt>(DaemonLaunchReceipt.Read(DaemonLifecycle.DaemonLaunchPath(root)));
            using Process daemon = Process.GetProcessById(receipt.ProcessId);
            Assert.True(receipt.Matches(daemon), "The CLI receipt must identify the live daemon across processes.");
            Assert.NotNull(missedEndpoint);
            Assert.Equal(receipt.ProcessId, missedEndpoint.ProcessId);
            Assert.Equal(receipt.InstanceId, missedEndpoint.InstanceId);
            IEstateApi? accepted = connection.Api;
            Assert.NotNull(accepted);
            HealthResponse health = await accepted.HealthAsync(TestContext.Current.CancellationToken);
            Assert.Equal(receipt.ProcessId, health.ProcessId);
            Assert.Equal(receipt.InstanceId, health.InstanceId);
            Assert.Contains($"process {receipt.ProcessId},", shell.RuntimeWhere, StringComparison.Ordinal);
            Assert.Equal("Example Estate", shell.EstateName);

            if (missStopDiscovery)
            {
                await ReapAfterStopMissAsync(root, runtime, daemon);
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
                await ReapRecordedDaemonAsync(root);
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

    private static CliRuntimeManager CreateRuntimeManager()
    {
        string cli = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn");
        Assert.True(File.Exists(cli), "Missing prerequisite: the built vericairn CLI beside the Workbench tests.");
        return new CliRuntimeManager(start =>
        {
            start.FileName = cli;
            ConfigureCliEnvironment(start);
        });
    }

    private static void ConfigureCliEnvironment(ProcessStartInfo start)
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

    private static async Task ReapAfterStopMissAsync(string root, CliRuntimeManager runtime, Process daemon)
    {
        string publication = DaemonDiscovery.EndpointFilePath(root);
        string hidden = publication + ".test-hidden";
        File.Move(publication, hidden);
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            RuntimeOutcome result = await runtime.StopAsync(root, stop.Token);
            Assert.True(result.Ok, result.Output);
            Assert.Contains("no daemon is serving this estate", result.Output, StringComparison.Ordinal);
            Assert.False(daemon.HasExited, "The discovery miss must leave the recorded child live before fallback.");
            Assert.True(await ReapRecordedDaemonAsync(root), "Fallback must reap the child recorded by the launcher.");
            Assert.True(daemon.HasExited);
        }
        finally
        {
            // If an assertion failed, restore discovery so the outer cleanup can also try normal shutdown.
            if (daemon.HasExited) File.Delete(hidden);
            else File.Move(hidden, publication);
        }
    }

    private static async Task<bool> ReapRecordedDaemonAsync(string root)
    {
        DaemonLaunchReceipt? receipt = DaemonLaunchReceipt.Read(DaemonLifecycle.DaemonLaunchPath(root));
        if (receipt is null) return false;

        Process process;
        try { process = Process.GetProcessById(receipt.ProcessId); }
        catch (ArgumentException) { return false; } // The PID has already gone.

        using (process)
        {
            try
            {
                // Attach to the Windows kernel process object before reading its creation timestamp.
                if (OperatingSystem.IsWindows()) _ = process.SafeHandle;

                bool? signaled = OperatingSystem.IsLinux() ? TrySignalByLinuxDescriptor(process, receipt) : null;
                if (signaled == false) return false;
                if (signaled is null)
                {
                    if (!receipt.Matches(process)) return false;
                    process.Kill();
                }
            }
            catch (Exception exception) when (exception is (InvalidOperationException or Win32Exception) && process.HasExited)
            {
                return false;
            }

            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(exit.Token);
            return true;
        }
    }

    private static bool? TrySignalByLinuxDescriptor(Process process, DaemonLaunchReceipt receipt)
    {
        const int noSuchProcess = 3, notImplemented = 38, killSignal = 9;
        try
        {
            // A pidfd targets the original process even if it exits and its PID is reassigned before the signal.
            int descriptor = OpenPidFileDescriptor(receipt.ProcessId, 0);
            if (descriptor < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == noSuchProcess) return false;
                if (error == notImplemented) return null;
                throw new Win32Exception(error);
            }

            using var handle = new SafeFileHandle(descriptor, ownsHandle: true);
            if (!receipt.Matches(process)) return false;
            if (SendSignalToPidFileDescriptor(handle, killSignal, 0, 0) == 0) return true;
            int signalError = Marshal.GetLastPInvokeError();
            if (signalError == noSuchProcess) return false;
            if (signalError == notImplemented) return null;
            throw new Win32Exception(signalError);
        }
        catch (EntryPointNotFoundException)
        {
            // Older libc versions lack the pidfd wrappers. Recheck the creation marker before a PID-based signal.
            return null;
        }
    }

    [DllImport("libc", EntryPoint = "pidfd_open", SetLastError = true)]
    private static extern int OpenPidFileDescriptor(int pid, uint flags);

    [DllImport("libc", EntryPoint = "pidfd_send_signal", SetLastError = true)]
    private static extern int SendSignalToPidFileDescriptor(SafeFileHandle descriptor, int signal, nint info, uint flags);
}
