// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>
/// 'runtime start' trusts the launch's private address only through streams whose operating-system peer is the daemon it launched.
/// </summary>
[Collection("cli")]
public class RuntimeStartPeerTests
{
    [Fact]
    public async Task AStartRefusesAnotherProcessThatAnswersTheLaunchsPrivateAddress()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A named pipe's name cannot be handed to another server; the pipe server check is covered below.");
        CliHarness.RequireDaemonTransport();
        CliHarness.EnsureHome();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        for (int attempt = 1; ; attempt++)
        {
            Impersonation outcome = await StartBesideAnImpostorAsync(cancellationToken);
            // The impostor takes the address as soon as the daemon binds it, long before the daemon publishes its endpoint. A start
            // that still reached the daemon first lost that race; try again rather than conclude anything from it.
            if (outcome.ImpostorConnections == 0 && attempt < 3) continue;

            Assert.True(outcome.ImpostorConnections > 0, $"The start never reached the impostor in {attempt} attempts.{Environment.NewLine}{outcome.Error}");
            Assert.True(outcome.ExitCode != 0, $"'runtime start' accepted the impostor's answer.{Environment.NewLine}{outcome.Output}{outcome.Error}");
            Assert.Contains($"Daemon {outcome.Daemon}'s start was refused at the ", outcome.Error, StringComparison.Ordinal);
            Assert.Contains($"Process {Environment.ProcessId}, not launched daemon {outcome.Daemon}, answered the launch's private address.",
                outcome.Error, StringComparison.Ordinal);
            // No request reached the impostor: each stream is refused before anything is written to it.
            Assert.Empty(outcome.Requests);
            Assert.True(outcome.DaemonExited, $"The refused daemon {outcome.Daemon} was left running.");
            Assert.Empty(outcome.Receipt);
            return;
        }
    }

    private sealed record Impersonation(int ExitCode, string Output, string Error, int Daemon, bool DaemonExited,
        int ImpostorConnections, string[] Requests, byte[] Receipt);

    private static async Task<Impersonation> StartBesideAnImpostorAsync(CancellationToken cancellationToken)
    {
        using var estate = new TestEstate();
        var info = new ProcessStartInfo(CliHarness.BuiltExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in new[] { "--estate", estate.Root, "runtime", "start" })
            info.ArgumentList.Add(argument);
        RuntimeStartTests.IsolateRuntimeChild(info);
        // The launched daemon is held from the moment its receipt names it, and confirmed stopped however this attempt ends.
        await using LaunchedDaemons daemons = RuntimeStartTests.HoldLaunches(estate.Root);
        Guid instanceId = daemons.Request(info);

        using Process start = Process.Start(info)!;
        Task<string> output = start.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = start.StandardError.ReadToEndAsync(cancellationToken);
        DaemonLaunchReceipt? receipt = null;
        LocalResponder? impostor = null;
        string? aside = null;
        try
        {
            // The command line records its child before releasing it, so the receipt names the address before the daemon binds it.
            using var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            watch.CancelAfter(TestTiming.HangTimeout);
            while ((receipt = DaemonLaunchReceipt.ReadFor(estate.Root, instanceId)) is null && !start.HasExited)
                await Task.Delay(5, watch.Token);
            Assert.NotNull(receipt);
            string launchAddress = Assert.IsType<string>(receipt.SocketPath);
            string directory = Path.GetDirectoryName(launchAddress)!;
            string waiting = Path.Combine(directory, "i" + Guid.NewGuid().ToString("N")[..10]);
            aside = Path.Combine(directory, "d" + Guid.NewGuid().ToString("N")[..10]);
            int daemon = receipt.ProcessId;
            byte[] health = JsonSerializer.SerializeToUtf8Bytes(new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root,
                "repository-synced", estate.RecordFormat, DateTimeOffset.UtcNow.ToString("O"), daemon), ProtocolJson.Options);
            impostor = LocalResponder.AtSocket(waiting, path => path == "/v1/health" ? health : null);

            // As soon as the daemon binds its private address, this test process takes the name: the daemon's socket moves aside.
            while (!File.Exists(launchAddress) && !start.HasExited)
                await Task.Delay(1, watch.Token);
            if (!start.HasExited)
            {
                File.Move(launchAddress, aside);
                File.Move(waiting, launchAddress);
            }

            await start.WaitForExitAsync(watch.Token);
            string said = await error.WaitAsync(watch.Token);
            string wrote = await output.WaitAsync(watch.Token);
            await impostor.SettledAsync(impostor.Connections, TimeSpan.FromSeconds(5), cancellationToken);
            return new Impersonation(start.ExitCode, wrote, said, daemon, HasExited(daemon), impostor.Connections,
                [.. impostor.Requests], File.ReadAllBytes(DaemonLaunchReceipt.PathFor(estate.Root, instanceId)));
        }
        finally
        {
            if (!start.HasExited) start.Kill(entireProcessTree: true);
            impostor?.Dispose();
            try
            {
                // A start that accepted the impostor's answer left its daemon serving at the ordinary address.
                await daemons.StopAsync();
            }
            finally
            {
                foreach (string? path in new[] { receipt?.SocketPath, aside })
                {
                    if (path is not null && File.Exists(path)) File.Delete(path);
                }
            }
        }
    }

    private static bool HasExited(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
