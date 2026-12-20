// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

/// <summary>
/// 'runtime start' run the way Workbench and scripts run it: as a separate process whose output is read to the end. The daemon
/// it starts must not hold that output open, or every caller waits for as long as the daemon serves (the 0.3.0 first-launch hang).
/// </summary>
[Collection("cli")]
public class RuntimeStartTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void AStartReportsTheReadinessItObservedWhenASecondLookupWouldMiss()
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var lifecycle = new DaemonLifecycle(new CommandContext(output, error, TestContext.Current.CancellationToken));
        var endpoint = new DaemonEndpoint(OperatingSystem.IsWindows() ? "pipe" : "unix", "fixture-address",
            12345, "2026-12-05T18:00:00Z", estate.Root, ApiVersion.Current)
        {
            VericairnHome = VericairnHome.Path(),
        };
        var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced",
            estate.RecordFormat, endpoint.StartedAt, endpoint.ProcessId);

        string? LaunchAndLosePublication(string root, Action launched, out (DaemonEndpoint Endpoint, HealthResponse Health)? ready)
        {
            launched();
            string publication = DaemonHost.EndpointFilePath(root);
            Directory.CreateDirectory(Path.GetDirectoryName(publication)!);
            File.WriteAllBytes(publication, JsonSerializer.SerializeToUtf8Bytes(endpoint, ProtocolJson.Options));
            ready = (Assert.IsType<DaemonEndpoint>(DaemonHost.Discover(root)), health);
            File.Delete(publication);
            Assert.Null(DaemonHost.Discover(root));
            return null;
        }

        int code = lifecycle.RuntimeStart(estate.Root, json: true, LaunchAndLosePublication);

        Assert.Equal(CommandContext.Clean, code);
        Assert.Empty(error.ToString());
        using JsonDocument result = JsonDocument.Parse(output.ToString());
        Assert.Equal("daemon", result.RootElement.GetProperty("mode").GetString());
        Assert.Equal(endpoint.ProcessId, result.RootElement.GetProperty("daemon").GetProperty("processId").GetInt32());
        Assert.False(result.RootElement.TryGetProperty("launch", out _));
    }

    [Theory]
    [InlineData(false, false, "endpoint published")]
    [InlineData(true, false, "pipe accepting")]
    [InlineData(true, true, "first status read (daemon health)")]
    public void AReadinessTimeoutReportsTheStageThatWasWaiting(bool published, bool accepting, string stage)
    {
        using var timeout = new CancellationTokenSource();
        using var process = Process.GetCurrentProcess();
        using var launch = DaemonLaunchProcess.Capture(process, Guid.NewGuid());
        using var output = new StringWriter();
        using var error = new StringWriter();
        var lifecycle = new DaemonLifecycle(new CommandContext(output, error, TestContext.Current.CancellationToken));
        var publication = new DaemonEndpoint("pipe", "ordinary", process.Id, "2026-12-05T18:00:00Z",
            "fixture", ApiVersion.Current);

        Assert.Throws<ClientTimeoutException>(() => lifecycle.WaitForLaunch(launch, "ordinary", "pipe", "launch-only",
            () =>
            {
                if (published) return publication;
                timeout.Cancel();
                return null;
            },
            (endpoint, _) =>
            {
                Assert.Equal("launch-only", endpoint.Address);
                if (!accepting) timeout.Cancel();
                return accepting;
            },
            (_, _) =>
            {
                timeout.Cancel();
                return null;
            }, () => null, out _, timeout.Token));

        Assert.Contains($"startup timed out at the {stage} stage", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullLoopbackListenerLeavesTheLocalSocketAndRuntimeStopAvailable()
    {
        CliHarness.RequireDaemonTransport();
        using var estate = new TestEstate();
        CancellationToken stop = TestContext.Current.CancellationToken;
        await using DaemonHost host = await DaemonHost.StartAsync(estate.Root, cancellationToken: stop);
        int port = host.Endpoint.Loopback!.Port;
        TcpClient[] idle = Enumerable.Range(0, DaemonHost.ConcurrentConnections)
            .Select(_ => new TcpClient(AddressFamily.InterNetwork)).ToArray();
        var allAccepted = TestTiming.Signal();
        int remaining = idle.Length;
        host.ConnectionAccepted = () =>
        {
            if (Interlocked.Decrement(ref remaining) == 0) allAccepted.TrySetResult();
        };
        try
        {
            // These connections hold the loopback transport slots without completing TLS.
            await Task.WhenAll(idle.Select(client => client.ConnectAsync(IPAddress.Loopback, port, stop).AsTask()));
            await allAccepted.Task.WaitAsync(TestTiming.HangTimeout, stop);

            using (var owner = new VericairnClient(host.Endpoint))
            {
                Assert.Equal(estate.Estate.Id, (await owner.HealthAsync(stop)).Estate);
            }

            CliHarness.Outcome stopped = CliHarness.Ok("--estate", estate.Root, "--json", "runtime", "stop");
            Assert.Equal(host.Endpoint.ProcessId, stopped.Json.GetProperty("stopped").GetInt32());
            await host.StopAsync().WaitAsync(TestTiming.HangTimeout, stop);
            Assert.Null(DaemonHost.Discover(estate.Root));
        }
        finally
        {
            host.ConnectionAccepted = null;
            foreach (TcpClient client in idle) client.Dispose();
        }
    }

    [Fact]
    public async Task StartingTheDaemonReleasesTheCallersOutputWhileTheDaemonServes()
    {
        string root = CliHarness.TempDirectory("runtime-start");
        try
        {
            CliHarness.RequireDaemonTransport();
            CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runtime start.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit);
            string executable = CliHarness.BuiltExecutable;
            Assert.True(File.Exists(executable), "Missing prerequisite: the built vericairn CLI executable.");

            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in new[] { "--estate", root, "runtime", "start" })
            {
                info.ArgumentList.Add(argument);
            }

            IsolateRuntimeChild(info);
            await using LaunchedDaemons daemons = HoldLaunches(root);
            daemons.Request(info);
            Process? process = null;
            try
            {
                process = Process.Start(info)!;
                Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                Task both = Task.WhenAll(output, error);
                bool finished = await TestTiming.CompletesAsync(both, TestContext.Current.CancellationToken);
                Assert.True(finished, "The output of 'runtime start' did not end before the hang guard."
                    + (error.IsCompletedSuccessfully ? Environment.NewLine + await error : " The diagnostic stream is still open."));
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.True(process.ExitCode == 0, $"runtime start exited {process.ExitCode}.{Environment.NewLine}{await error}{await output}");
                Assert.Contains("serves", await output, StringComparison.Ordinal);
                Assert.Contains("daemon", CliHarness.Ok("--estate", root, "runtime", "status").Out, StringComparison.Ordinal);
            }
            finally
            {
                await EndLaunchAsync(process, daemons);
            }

            Assert.Contains("no daemon", CliHarness.Ok("--estate", root, "runtime", "status").Out, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public async Task AStartRecordsItsLaunchWhenTheVericairnHomeIsReachedThroughALink()
    {
        CliHarness.RequireDaemonTransport();
        // The Vericairn home is reached through a link inside this test's own folder, as a home under a linked folder is.
        string scratch = CliHarness.TempDirectory("linked-home");
        string target = Directory.CreateDirectory(Path.Combine(scratch, "target")).FullName;
        string home = Path.Combine(scratch, "home");
        string root = Directory.CreateDirectory(Path.Combine(scratch, "estate")).FullName;
        string? previousHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        try
        {
            try { Directory.CreateSymbolicLink(home, target); }
            catch (Exception failure) when (OperatingSystem.IsWindows()
                && (failure is UnauthorizedAccessException || (failure.HResult & 0xffff) == 1314))
            {
                Assert.Skip("Creating a symbolic link requires Windows Developer Mode or symbolic link privileges.");
            }

            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, home);
            new ReleaseUpdateStore(home).Configure(false);
            CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runtime start.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit);
            var info = new ProcessStartInfo(CliHarness.BuiltExecutable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string argument in new[] { "--estate", root, "runtime", "start" })
                info.ArgumentList.Add(argument);

            IsolateRuntimeChild(info);
            Assert.Equal(home, info.Environment[VericairnHome.EnvironmentVariable]);
            await using LaunchedDaemons daemons = HoldLaunches(root);
            Guid request = daemons.Request(info);
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            Process? process = null;
            try
            {
                process = Process.Start(info)!;
                Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
                Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken).WaitAsync(TestTiming.HangTimeout, cancellationToken);
                string said = await error.WaitAsync(TestTiming.HangTimeout, cancellationToken);
                Assert.True(process.ExitCode == 0, $"runtime start exited {process.ExitCode}.{Environment.NewLine}{said}{await output}");

                // The launch is recorded under the home the link names, and its receipt identifies the live daemon.
                string receipt = DaemonLaunchReceipt.PathFor(root, request);
                Assert.StartsWith(home + Path.DirectorySeparatorChar, receipt, StringComparison.Ordinal);
                Assert.True(File.Exists(Path.Combine(target, Path.GetRelativePath(home, receipt))), receipt);
                DaemonLaunchProcess launched = Assert.IsType<DaemonLaunchProcess>(daemons.Held(request));
                Assert.True(launched.IsAlive, "The launch receipt must identify the live daemon.");
                JsonElement status = CliHarness.Ok("--estate", root, "--json", "runtime", "status").Json;
                Assert.Equal("daemon", status.GetProperty("mode").GetString());
                Assert.Equal(launched.Receipt.ProcessId, status.GetProperty("daemon").GetProperty("processId").GetInt32());
            }
            finally
            {
                await EndLaunchAsync(process, daemons);
            }

            Assert.Contains("no daemon", CliHarness.Ok("--estate", root, "runtime", "status").Out, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, previousHome);
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void DetachedDaemonRedactsItsStartupDiagnostic()
    {
        string scratch = CliHarness.TempDirectory("detached-daemon-log");
        string? previousHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        using var estate = new TestEstate(2);
        try
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, Path.Combine(scratch, "state"));
            string token = "sk-ant-" + "oat01-" + RandomNumberGenerator.GetHexString(202);
            string fragment = token[50..62];
            new WorkerConfigurationStore().ImportClaudeSetupToken(token, "max");

            // The invalid local address is quoted in a startup diagnostic before the daemon binds any listener.
            string log = DaemonLifecycle.DaemonLogPath(estate.Root);
            new RuntimeSettings("test-" + fragment).Save(Path.GetDirectoryName(log)!);

            CliHarness.Outcome serve = CliHarness.Run("--estate", estate.Root, "runtime", "serve", "--detached", "--no-loopback");

            Assert.Equal(2, serve.Code);
            string contents = File.ReadAllText(log);
            Assert.False(contents.Contains(fragment, StringComparison.Ordinal), "The detached daemon wrote a provision fragment to its log.");
            Assert.Contains("<secret>", contents, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, previousHome);
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public async Task AStartStopsWhenItCannotPublishTheLaunchReceipt()
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate();
        string receipts = DaemonLaunchReceipt.DirectoryFor(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(receipts)!);
        File.WriteAllText(receipts, "receipt directory blocked by test fixture");
        var info = new ProcessStartInfo(CliHarness.BuiltExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in new[] { "--estate", estate.Root, "runtime", "start" })
            info.ArgumentList.Add(argument);

        IsolateRuntimeChild(info);
        await using LaunchedDaemons daemons = HoldLaunches(estate.Root);
        daemons.Request(info);
        using Process process = Process.Start(info)!;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).WaitAsync(TestTiming.HangTimeout, cancellationToken);
            string diagnostic = await error.WaitAsync(TestTiming.HangTimeout, cancellationToken);

            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains("Could not record daemon ", diagnostic, StringComparison.Ordinal);
            const string prefix = "Could not record daemon ";
            int marker = diagnostic.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
            int end = diagnostic.IndexOf("'s launch:", marker, StringComparison.Ordinal);
            Assert.True(end > marker, diagnostic);
            int childId = int.Parse(diagnostic.AsSpan(marker, end - marker), CultureInfo.InvariantCulture);
            Process? rejected;
            try { rejected = Process.GetProcessById(childId); }
            catch (ArgumentException) { rejected = null; }
            using (rejected)
                Assert.True(rejected is null || rejected.HasExited, $"The unrecorded daemon process {childId} was still live.");
            Assert.Null(ServingRuntime.Read(estate.Root, cancellationToken));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TestTiming.HangTimeout, CancellationToken.None);
            }

            try
            {
                await output.WaitAsync(TestTiming.HangTimeout, CancellationToken.None);
                // A daemon whose receipt was published after all is held and confirmed stopped.
                await daemons.StopAsync();
            }
            finally
            {
                File.Delete(receipts);
            }
        }
    }

    [Fact]
    public async Task AStartThatFailsSaysWhyAndWhereTheDaemonsLogIs()
    {
        string root = CliHarness.TempDirectory("runtime-start-fails");
        try
        {
            CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runtime start.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit);
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "estate", "manifest.json")));
            string live = EstateSession.LiveStorePath(root, manifest.RootElement.GetProperty("estate").GetString()!, manifest.RootElement.GetProperty("profile").GetString()!);

            // A directory where the live store's file belongs: the daemon cannot open its store and stops before it serves.
            Directory.CreateDirectory(live);
            string executable = CliHarness.BuiltExecutable;
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in new[] { "--estate", root, "runtime", "start" })
            {
                info.ArgumentList.Add(argument);
            }

            IsolateRuntimeChild(info);
            await using LaunchedDaemons daemons = HoldLaunches(root);
            daemons.Request(info);
            Process? process = null;
            try
            {
                process = Process.Start(info)!;
                Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                Task both = Task.WhenAll(output, error);
                bool finished = await TestTiming.CompletesAsync(both, TestContext.Current.CancellationToken);
                Assert.True(finished, "The output of a failed 'runtime start' did not end before the hang guard.");
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                string log = Path.Combine(Path.GetDirectoryName(live)!, "daemon.log");
                string said = await error;
                Assert.True(process.ExitCode != 0, await output + said);
                Assert.Contains("before serving: ", said, StringComparison.Ordinal);
                Assert.Contains($"Its log is {log}.", said, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(File.ReadAllText(log)), "The daemon wrote nothing to its log.");
            }
            finally
            {
                // A daemon that served after all is held and confirmed stopped.
                await EndLaunchAsync(process, daemons);
            }

            Assert.Contains("no daemon", CliHarness.Ok("--estate", root, "runtime", "status").Out, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    /// <summary>
    /// Ends a test's launch on every exit path. The launcher, if it started and still runs, is killed and its exit awaited first,
    /// so that no receipt it publishes and no daemon it releases can follow the fixture's last read; then every daemon the fixture
    /// holds is stopped and confirmed stopped.
    /// </summary>
    private static async Task EndLaunchAsync(Process? launcher, LaunchedDaemons daemons)
    {
        try
        {
            if (launcher is not null)
            {
                using (launcher)
                {
                    if (!launcher.HasExited) launcher.Kill(entireProcessTree: true);
                    await launcher.WaitForExitAsync(CancellationToken.None).WaitAsync(TestTiming.HangTimeout, CancellationToken.None);
                }
            }
        }
        finally
        {
            await daemons.StopAsync();
        }
    }

    /// <summary>
    /// Holds each daemon the built command line launches for the estate from the moment its receipt names it. Stopping runs
    /// 'runtime stop' in this process first, then confirms through each held reference that the daemon exited.
    /// </summary>
    internal static LaunchedDaemons HoldLaunches(string root)
    {
        var daemons = new LaunchedDaemons(root);
        daemons.StopWith(_ =>
        {
            CliHarness.Run("--estate", root, "runtime", "stop");
            return Task.CompletedTask;
        });
        return daemons;
    }

    internal static void IsolateRuntimeChild(ProcessStartInfo info)
    {
            info.Environment.Clear();
            foreach (string name in new[] { "PATH", "SystemRoot", "WINDIR", "ComSpec", "PATHEXT", "TMPDIR", "TEMP", "TMP", "DOTNET_ROOT", "VERICAIRN_HOME" })
            {
                if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
            }

            info.Environment["VERICAIRN_TEST_MARKER"] = "runtime-start";
            CliChildCustody.Isolate(info);
    }

}
