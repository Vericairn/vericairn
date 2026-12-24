// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>
/// The launcher's readiness probes reach the launch's private address only through streams whose operating-system peer is the
/// launched process: Unix socket peer credentials on macOS and Linux, the named pipe's server process on Windows.
/// </summary>
public class LaunchProbeTests
{
    [Fact]
    public async Task TheLaunchProbesRefuseAnotherProcessAtThePrivateAddress()
    {
        CliHarness.RequireDaemonTransport(tls: false);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        // The launcher asks an address that answers nothing again and again until its startup ends, so this startup has the suite's ceiling.
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(TestTiming.HangTimeout);
        using var estate = new TestEstate();
        using Process child = StartIdleChild();
        try
        {
            Guid instanceId = Guid.NewGuid();
            string kind = OperatingSystem.IsWindows() ? "pipe" : "unix";
            string address = DaemonLaunchReceipt.LaunchAddress(kind, DaemonHost.DefaultEndpoint(estate.Root), instanceId)!;
            using DaemonLaunchProcess launch = DaemonLaunchProcess.Capture(child, instanceId, kind == "unix" ? address : null);
            byte[] health = JsonSerializer.SerializeToUtf8Bytes(new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root,
                "repository-synced", estate.RecordFormat, DateTimeOffset.UtcNow.ToString("O"), child.Id), ProtocolJson.Options);
            Func<string, byte[]?> answer = path => path == "/v1/health" ? health : null;
            using LocalResponder impostor = kind == "pipe" ? LocalResponder.OnPipe(address, answer) : LocalResponder.AtSocket(address, answer);
            try
            {
                var launched = new DaemonEndpoint(kind, address, child.Id, "2026-12-18T00:00:00Z", estate.Root, ApiVersion.Current);
                string refusal = $"Process {Environment.ProcessId}, not launched daemon {child.Id}, answered the launch's private address";

                LocalPeerException accepting = Assert.Throws<LocalPeerException>(
                    () => DaemonLifecycle.AcceptsLaunchConnection(launched, launch, startup.Token));
                Assert.Equal(refusal, accepting.Message);
                Exception? reading = Record.Exception(() => DaemonLifecycle.ReadLaunchHealth(launched, launch, startup.Token));
                Assert.Equal(refusal, LocalPeerException.Find(reading)?.Message);

                // The launcher's wait reports the refusal at once; it neither retries the address nor times out.
                using var output = new StringWriter();
                using var error = new StringWriter();
                var lifecycle = new DaemonLifecycle(new CommandContext(output, error, cancellationToken));
                var publication = launched with { Address = "ordinary" };
                string? failure = null;
                (DaemonEndpoint Endpoint, HealthResponse Health)? ready = null;
                Exception? unfinished = Record.Exception(() =>
                {
                    failure = lifecycle.WaitForLaunch(launch, "ordinary", kind, address, () => publication,
                        (endpoint, token) => DaemonLifecycle.AcceptsLaunchConnection(endpoint, launch, token),
                        (endpoint, token) => DaemonLifecycle.ReadLaunchHealth(endpoint, launch, token),
                        () => null, out ready, startup.Token);
                });

                Assert.True(unfinished is null, $"The launcher's wait gave no refusal. {error}{unfinished?.Message}");
                Assert.Null(ready);
                string stage = kind == "pipe" ? "pipe accepting" : "socket accepting";
                Assert.Equal($"Daemon {child.Id}'s start was refused at the {stage} stage: {refusal}.", failure);
                Assert.True(await impostor.SettledAsync(3, TestTiming.HangTimeout, cancellationToken), "The impostor did not see each stream.");
                Assert.Empty(impostor.Requests);
            }
            finally
            {
                if (kind == "unix") File.Delete(address);
            }
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            child.WaitForExit(5000);
        }
    }

    // A test-owned process that keeps the program it started with while it waits on its input. On macOS, git on the PATH can be a
    // shim that runs the real tool by exec after it starts, which gives the process a new identity, so a launch captured before that
    // exec rightly stops matching it. Windows has no exec, and a Windows launch holds a handle to its process.
    private static Process StartIdleChild()
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git" : "/bin/cat") { UseShellExecute = false, RedirectStandardInput = true };
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("hash-object");
            start.ArgumentList.Add("--stdin");
        }
        start.Environment.Clear();
        foreach (string name in new[] { "PATH", "SystemRoot", "WINDIR", "ComSpec", "PATHEXT", "TMPDIR", "TEMP", "TMP", "HOME", "USERPROFILE" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        }
        start.Environment["VERICAIRN_TEST_MARKER"] = "runtime-start-peer";
        return Process.Start(start)!;
    }
}
