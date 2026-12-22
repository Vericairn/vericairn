// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;

namespace Vericairn.Records.Tests;

public sealed class CiWindowsHangCheckTests
{
    [Fact]
    public async Task StaysRunningUntilTheCiWatchdogStopsTheHostAndItsChild()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("VERICAIRN_CI_HANG_CHECK") != "1")
        {
            return;
        }

        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        using var child = Process.Start(new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-Command", "Start-Sleep -Seconds 600" },
        }) ?? throw new InvalidOperationException("The hang-check child did not start.");
        var path = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "ci-22-hang-pids.txt");
        File.WriteAllLines(path, [Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            child.Id.ToString(CultureInfo.InvariantCulture)]);
        await Task.Delay(Timeout.InfiniteTimeSpan, TestContext.Current.CancellationToken);
    }
}
