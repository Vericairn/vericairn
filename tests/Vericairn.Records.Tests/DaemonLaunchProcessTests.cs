// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class DaemonLaunchProcessTests
{
    [Fact]
    public void AReleasedLaunchIdentifiesNoLiveProcess()
    {
        using Process current = Process.GetCurrentProcess();
        DaemonLaunchProcess launch = DaemonLaunchProcess.Capture(current, Guid.NewGuid());
        Assert.True(launch.IsAlive);

        launch.Dispose();

        // A client can check a stream against this launch after its connection released it. The launch must then identify no
        // process at all, rather than judge one through a reference that was closed and whose number another file may hold.
        Assert.False(launch.IsAlive);
    }

    [Fact]
    public void AHostWithoutALifetimeBoundReferenceRefusesToSignalByProcessNumber()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A Windows launch always holds its process handle.");
        var start = new ProcessStartInfo("/bin/cat") { UseShellExecute = false, RedirectStandardInput = true };
        start.Environment.Clear();
        start.Environment["VERICAIRN_TEST_MARKER"] = "numeric signal";
        using Process child = Assert.IsType<Process>(Process.Start(start));
        try
        {
            var receipt = new DaemonLaunchReceipt(child.Id, DaemonLaunchReceipt.ReadCreationMarker(child), Guid.NewGuid());
            // A launch on a host that offers neither a Linux process descriptor nor a macOS process version: only the number remains.
            using var launch = new DaemonLaunchProcess(child, receipt, descriptor: null, macIdentity: null, ownsProcess: false);
            Assert.True(launch.IsAlive);

            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => launch.TryKill());

            Assert.Contains($"daemon {child.Id}", refused.Message, StringComparison.Ordinal);
            Assert.False(child.WaitForExit(500), "A numeric signal reached the process.");
            Assert.True(launch.IsAlive);
        }
        finally
        {
            child.StandardInput.Close();
            if (!child.WaitForExit(5000)) child.Kill();
        }
    }

    [Fact]
    public async Task MacSignalHonorsThePidVersionCapturedForTheLaunch()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && DaemonLaunchProcess.MacSignalIdentity.IsAvailable,
            "This case requires macOS with audit-token signaling.");
        var start = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("printf '%s\\n' waiting; IFS= read -r input && exec /bin/cat");
        start.Environment.Clear();
        start.Environment["VERICAIRN_TEST_MARKER"] = "launch identity";
        using Process child = Assert.IsType<Process>(Process.Start(start));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TestTiming.HangTimeout);
        try
        {
            Assert.Equal("waiting", await child.StandardOutput.ReadLineAsync(deadline.Token));
            using DaemonLaunchProcess original = DaemonLaunchProcess.Capture(child, Guid.NewGuid());
            Assert.True(original.IsAlive);

            await child.StandardInput.WriteLineAsync("go\nrunning".AsMemory(), deadline.Token);
            await child.StandardInput.FlushAsync(deadline.Token);
            Assert.Equal("running", await child.StandardOutput.ReadLineAsync(deadline.Token));
            using Process current = Process.GetProcessById(child.Id);
            Assert.True(original.Receipt.Matches(current));

            // The shell's exec retains the PID and creation time and changes its PID version.
            Assert.False(original.TryKill());
            using DaemonLaunchProcess replacement = DaemonLaunchProcess.Capture(child, Guid.NewGuid());
            Assert.True(replacement.TryKill());
        }
        finally
        {
            child.StandardInput.Close();
            using var exit = new CancellationTokenSource(TestTiming.HangTimeout);
            await child.WaitForExitAsync(exit.Token);
        }
    }
}
