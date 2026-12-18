// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>
/// 'runtime start' takes a socket directory this user owns with a wider mode by restricting it through the descriptor that verified
/// its owner, instead of refusing it or changing the mode at its path.
/// </summary>
[Collection("cli")]
public class RuntimeSocketDirectoryTests
{
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AStartRestrictsASocketDirectoryThisUserOwnsWithAWiderMode()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows daemons serve named pipes.");
        CliHarness.RequireDaemonTransport();
        CliHarness.EnsureHome();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var estate = new TestEstate();
        string runtime = Path.Combine(Path.GetTempPath(), "w" + Guid.NewGuid().ToString("N")[..6]);
        string sockets = Path.Combine(runtime, "vericairn");
        Directory.CreateDirectory(sockets);
        const UnixFileMode Wide = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(sockets, Wide);
        // The runtime directory is the first candidate the daemon considers, and short enough for it to be chosen.
        Assert.True(Encoding.UTF8.GetByteCount(sockets) <= 80, sockets);
        var info = new ProcessStartInfo(CliHarness.BuiltExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in new[] { "--estate", estate.Root, "runtime", "start" })
            info.ArgumentList.Add(argument);
        RuntimeStartTests.IsolateRuntimeChild(info);
        info.Environment["XDG_RUNTIME_DIR"] = runtime;
        try
        {
            using Process start = Process.Start(info)!;
            Task<string> output = start.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = start.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await start.WaitForExitAsync(cancellationToken).WaitAsync(TestTiming.HangTimeout, cancellationToken);
                string said = await error;
                Assert.True(start.ExitCode == 0, $"runtime start exited {start.ExitCode}.{Environment.NewLine}{said}{await output}");
            }
            finally
            {
                if (!start.HasExited) start.Kill(entireProcessTree: true);
            }

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(sockets));
            DaemonEndpoint published = Assert.IsType<DaemonEndpoint>(DaemonHost.Discover(estate.Root));
            Assert.Equal(sockets, Path.GetDirectoryName(published.Address));
        }
        finally
        {
            CliHarness.Run("--estate", estate.Root, "runtime", "stop");
            Directory.Delete(runtime, recursive: true);
        }
    }
}
