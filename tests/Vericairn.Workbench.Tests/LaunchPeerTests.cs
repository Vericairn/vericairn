// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

/// <summary>
/// Workbench trusts a launch's private address only through streams whose operating-system peer is the launched process. Another
/// process that answers there is refused, whatever it says, while the publication and the receipt stay exactly as the launch left them.
/// </summary>
public class LaunchPeerTests
{
    [Fact]
    public async Task ALaunchRefusesAnotherProcessThatAnswersItsPrivateAddress()
    {
        TestPrerequisites.RequireLocalIpc();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var estate = new TestEstate();
        // A live process this test owns stands for the launched daemon. It never listens anywhere.
        using Process launched = StartIdleChild();
        try
        {
            Launch launch = Publish(estate, launched);
            byte[] health = Json(new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced",
                estate.RecordFormat, launch.Endpoint.StartedAt, launched.Id));
            byte[] status = Json(new StatusResponse("Impostor Estate", JsonSerializer.SerializeToElement(new { estate = new { name = "Impostor Estate" } }), false));
            Func<string, byte[]?> answer = path => path switch { "/v1/health" => health, "/v1/status" => status, _ => null };
            // This test's own process answers the launch's address: a named pipe server instance on Windows, a socket elsewhere.
            using LocalResponder impostor = launch.Kind == "pipe"
                ? LocalResponder.OnPipe(launch.Address, answer)
                : LocalResponder.AtSocket(launch.Address, answer);
            try
            {
                using var connection = new DaemonConnection(estate.Root);

                LaunchReconnect result = await connection.ReconnectAsync(new DaemonInstance(launched.Id, launch.InstanceId), cancellationToken);

                Assert.Equal(LaunchReconnect.Mismatch, result);
                Assert.Null(connection.Api);
                Assert.Contains($"Process {Environment.ProcessId}, not launched daemon {launched.Id}, answered the launch's private address",
                    connection.Where, StringComparison.Ordinal);
                // The stream was refused before any request was written to it.
                Assert.True(await impostor.SettledAsync(1, TestTiming.HangTimeout, cancellationToken), "The impostor never saw the connection.");
                Assert.Empty(impostor.Requests);
                launch.AssertUnchanged();
            }
            finally
            {
                if (launch.Kind == "unix") File.Delete(launch.Address);
            }
        }
        finally
        {
            Stop(launched);
        }
    }

    [Fact]
    public async Task ALaunchRefusesADifferentProcessThatAnswersStatusAfterTheLaunchedProcessAnsweredHealth()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A named pipe's name cannot be handed to another server; a second pipe server is refused above.");
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var estate = new TestEstate();
        // The launched process is this test process: it answers health at the launch's private address itself.
        using Process current = Process.GetCurrentProcess();
        Launch launch = Publish(estate, current);
        byte[] health = Json(new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced",
            estate.RecordFormat, launch.Endpoint.StartedAt, current.Id));

        // The different process is a real daemon for another estate, started through the command line.
        await using OtherEstateDaemon other = await OtherEstateDaemon.StartAsync("wb-other-responder", cancellationToken);
        string aside = Path.Combine(Path.GetDirectoryName(launch.Address)!, "h" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            DaemonEndpoint different = other.Endpoint;
            Assert.Equal("unix", different.Kind);
            Assert.NotEqual(current.Id, different.ProcessId);

            using LocalResponder launchedResponder = LocalResponder.AtSocket(launch.Address, path =>
            {
                if (path != "/v1/health") return null;
                // Before this answer is written, the address is handed to the different process: this listener moves aside and the
                // name now leads to the other daemon's socket. The next stream to the address reaches that daemon.
                File.Move(launch.Address, aside);
                File.CreateSymbolicLink(launch.Address, different.Address);
                return health;
            });
            using var connection = new DaemonConnection(estate.Root);

            // The launched process's health confirms the launch; its first status is read after the launch window.
            Assert.Equal(LaunchReconnect.Connected, await connection.ReconnectAsync(new DaemonInstance(current.Id, launch.InstanceId), cancellationToken));
            (LaunchReconnect result, StatusResponse? read) = await connection.ReadLaunchStatusAsync(cancellationToken);

            Assert.Equal(["/v1/health"], launchedResponder.Requests);
            Assert.Equal(LaunchReconnect.Mismatch, result);
            Assert.Null(read);
            Assert.Null(connection.Api);
            Assert.Contains($"Process {different.ProcessId}, not launched daemon {current.Id}, answered the launch's private address",
                connection.Where, StringComparison.Ordinal);
            launch.AssertUnchanged();
        }
        finally
        {
            // The other estate's daemon is stopped and confirmed stopped when the fixture is disposed.
            foreach (string path in new[] { launch.Address, aside })
            {
                if (File.Exists(path) || new FileInfo(path).LinkTarget is not null) File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task ASignedRequestOnALaunchedConnectionRefusesADifferentProcessAtThePrivateAddress()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A named pipe's name cannot be handed to another server; a second pipe server is refused above.");
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var estate = new TestEstate();
        // The launched process is this test process: it answers health and the first status at the launch's private address itself.
        using Process current = Process.GetCurrentProcess();
        Launch launch = Publish(estate, current);
        byte[] health = Json(new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced",
            estate.RecordFormat, launch.Endpoint.StartedAt, current.Id));
        byte[] status = Json(new StatusResponse("Launched Estate", JsonSerializer.SerializeToElement(new { estate = new { name = "Launched Estate" } }), false));

        // The different process is a real daemon for another estate, started through the command line.
        await using OtherEstateDaemon other = await OtherEstateDaemon.StartAsync("wb-signed-responder", cancellationToken);
        string aside = Path.Combine(Path.GetDirectoryName(launch.Address)!, "h" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            DaemonEndpoint different = other.Endpoint;
            Assert.Equal("unix", different.Kind);
            Assert.NotEqual(current.Id, different.ProcessId);

            using LocalResponder launchedResponder = LocalResponder.AtSocket(launch.Address,
                path => path switch { "/v1/health" => health, "/v1/status" => status, _ => null });
            using var connection = new DaemonConnection(estate.Root);
            Assert.Equal(LaunchReconnect.Connected, await connection.ReconnectAsync(new DaemonInstance(current.Id, launch.InstanceId), cancellationToken));
            (LaunchReconnect result, StatusResponse? read) = await connection.ReadLaunchStatusAsync(cancellationToken);
            Assert.True(result == LaunchReconnect.Connected, connection.Where);
            Assert.NotNull(read);

            // After the first view the address is handed to the different process: the launched listener moves aside and the name
            // now leads to the other daemon's socket. An explicit desktop handoff signs its request with the acting device through a
            // client for the same address, which must refuse that process before it writes the signed request.
            File.Move(launch.Address, aside);
            File.CreateSymbolicLink(launch.Address, different.Address);
            using VericairnClient signed = DaemonConnection.Signing(Assert.IsType<VericairnClient>(connection.Api), new UnusedSigner());

            Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => signed.HealthAsync(cancellationToken));

            Assert.Contains($"Process {different.ProcessId}, not launched daemon {current.Id}, answered the launch's private address",
                Messages(refused), StringComparison.Ordinal);
            Assert.Equal(["/v1/health", "/v1/status"], launchedResponder.Requests);
            launch.AssertUnchanged();
        }
        finally
        {
            // The other estate's daemon is stopped and confirmed stopped when the fixture is disposed.
            foreach (string path in new[] { launch.Address, aside })
            {
                if (File.Exists(path) || new FileInfo(path).LinkTarget is not null) File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task AnotherEstatesDaemonIsConfirmedStoppedWhenItsRuntimeStopMisses()
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        // Disposed on every exit path from here on, so the daemon is confirmed stopped even when a line before the try throws.
        await using OtherEstateDaemon other = await OtherEstateDaemon.StartAsync("wb-missed-responder", TestContext.Current.CancellationToken);
        DaemonLaunchProcess? daemon = null;
        string publication = DaemonDiscovery.EndpointFilePath(other.Root);
        string hidden = publication + ".test-hidden";
        try
        {
            // This test's own reference to the daemon, opened from the single receipt its launch recorded.
            string recorded = Assert.Single(Directory.GetFiles(DaemonLaunchReceipt.DirectoryFor(other.Root)));
            DaemonLaunchReceipt receipt = Assert.IsType<DaemonLaunchReceipt>(
                DaemonLaunchReceipt.ReadFor(other.Root, Guid.ParseExact(Path.GetFileName(recorded), "N")));
            daemon = DaemonLaunchProcess.Open(receipt);
            Assert.True(daemon is { IsAlive: true }, "The other estate's launch receipt must identify its live daemon.");

            // Runtime stop finds no publication, as when its discovery misses the daemon.
            File.Move(publication, hidden);
            await other.DisposeAsync();

            Assert.False(daemon.IsAlive, $"Daemon {receipt.ProcessId} outlived its fixture after the runtime stop missed it.");
            Assert.Equal(1, other.Signaled);
        }
        finally
        {
            try
            {
                if (daemon is { IsAlive: true })
                {
                    daemon.TryKill();
                    using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await daemon.WaitForExitAsync(exit.Token);
                }
            }
            finally
            {
                daemon?.Dispose();
                await other.DisposeAsync();
                File.Delete(hidden);
            }
        }
    }

    // A real daemon for another estate, started through the command line. The daemon is held from the moment its launch receipt
    // names it; disposing stops it through the runtime, then confirms through that reference that it exited, signaling it first if
    // the runtime stop missed it.
    private sealed class OtherEstateDaemon : IAsyncDisposable
    {
        private readonly LaunchedDaemons daemons;

        private OtherEstateDaemon(LaunchedDaemons daemons, DaemonEndpoint endpoint)
        {
            this.daemons = daemons;
            Endpoint = endpoint;
        }

        internal string Root => daemons.Root;

        internal DaemonEndpoint Endpoint { get; }

        // How many times disposing signaled the daemon because the runtime stop missed it.
        internal int Signaled => daemons.Signaled;

        internal static async Task<OtherEstateDaemon> StartAsync(string name, CancellationToken cancellationToken)
        {
            string root = Seed.Temp(name);
            Seed.Init(root, "Other Estate");
            var daemons = new LaunchedDaemons(root);
            try
            {
                CliRuntimeManager runtime = RealRuntimeTests.CreateRuntimeManager(daemons);
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                startup.CancelAfter(TestTiming.HangTimeout);
                RuntimeOutcome started = await runtime.StartAsync(root, startup.Token);
                Assert.True(started.Ok, started.Output);
                return new OtherEstateDaemon(daemons, Assert.IsType<DaemonEndpoint>(DaemonDiscovery.Discover(root)));
            }
            catch (Exception failure)
            {
                try { await daemons.StopAsync(); }
                catch (InvalidOperationException stopped) { throw new AggregateException(failure, stopped); }
                throw;
            }
        }

        public ValueTask DisposeAsync() => daemons.DisposeAsync();
    }

    private sealed record Launch(Guid InstanceId, string Kind, string Address, DaemonEndpoint Endpoint,
        string ReceiptPath, byte[] Receipt, string PublicationPath, byte[] Publication)
    {
        internal void AssertUnchanged()
        {
            Assert.Equal(Receipt, File.ReadAllBytes(ReceiptPath));
            Assert.Equal(Publication, File.ReadAllBytes(PublicationPath));
        }
    }

    // The receipt a launcher records for its child, and the publication that child would write, both naming the given process.
    private static Launch Publish(TestEstate estate, Process process)
    {
        Guid instanceId = Guid.NewGuid();
        string kind = OperatingSystem.IsWindows() ? "pipe" : "unix";
        string ordinary = DaemonHost.DefaultEndpoint(estate.Root);
        string address = DaemonLaunchReceipt.LaunchAddress(kind, ordinary, instanceId)!;
        string receiptPath = DaemonLaunchReceipt.PathFor(estate.Root, instanceId);
        new DaemonLaunchReceipt(process.Id, DaemonLaunchReceipt.ReadCreationMarker(process), instanceId, kind == "unix" ? address : null)
            .Publish(receiptPath);
        var endpoint = new DaemonEndpoint(kind, ordinary, process.Id, DateTimeOffset.UtcNow.ToString("O"), estate.Root, ApiVersion.Current);
        string publication = DaemonDiscovery.EndpointFilePath(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(publication)!);
        File.WriteAllBytes(publication, JsonSerializer.SerializeToUtf8Bytes(endpoint, ProtocolJson.Options));
        return new Launch(instanceId, kind, address, endpoint, receiptPath, File.ReadAllBytes(receiptPath), publication, File.ReadAllBytes(publication));
    }

    private static byte[] Json<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, ProtocolJson.Options);

    // Every message along an exception's chain of causes.
    private static string Messages(Exception? exception)
    {
        var messages = new List<string>();
        for (; exception is not null; exception = exception.InnerException) messages.Add(exception.Message);
        return string.Join(" | ", messages);
    }

    // A device signer whose signatures nothing accepts: the request it signs must be refused before it is written.
    private sealed class UnusedSigner : IRequestSigner
    {
        public string DeviceId => "01M00000000000000000000000";

        public byte[] Sign(ReadOnlySpan<byte> digest) => new byte[64];
    }

    // A test-owned process that keeps the program it started with while it waits on its input. On macOS, git on the PATH can be a
    // shim that runs the real tool by exec after it starts, which gives the process a new identity, so a launch opened before that
    // exec rightly stops matching it. Windows has no exec, and a Windows launch holds a handle to its process.
    internal static Process StartIdleChild()
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git" : "/bin/cat") { UseShellExecute = false, RedirectStandardInput = true };
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("hash-object");
            start.ArgumentList.Add("--stdin");
        }
        RealRuntimeTests.ConfigureCliEnvironment(start);
        return Process.Start(start)!;
    }

    internal static void Stop(Process child)
    {
        if (!child.HasExited) child.Kill();
        child.WaitForExit(5000);
    }
}
