// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

/// <summary>The real fixture runtime behind a metered connection; only daemon process/transport startup is replaced.</summary>
[Collection("workbench")]
public class FirstLaunchTests(HeadlessFixture fixture, ITestOutputHelper output)
{
    [Fact]
    public async Task FirstLaunchReconnectsWhenTheDaemonMissesTheFirstProbeAfterStart()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-reconnect");
        using var connection = new MeteredConnection(estate.Root) { ProbesBeforeReady = 2 };
        using var shell = new ShellViewModel(_ => connection, StartMetered(connection), new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("daemon", shell.RuntimeMode);
            Assert.Equal("Test Estate", shell.EstateName);
            Assert.Equal([connection.Launch, connection.Launch], connection.ReconnectAttempts);
            Assert.Single(connection.Meter.Calls, call => call.Name == "Status");
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Fact]
    public async Task FirstLaunchRefusesAHealthAnswerFromAnotherInstanceAtThePublishedEndpoint()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-foreign-health");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch });
        int foreignProcess = launch.ProcessId + 1;
        var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced", 3, "now", foreignProcess);
        using var connection = TestConnection(estate.Root, manager, launch, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(health, options: ProtocolJson.Options),
        }));
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Contains("A different daemon answered", shell.Status, StringComparison.Ordinal);
            Assert.Contains($"Expected process {launch.ProcessId}", shell.Status, StringComparison.Ordinal);
            Assert.Contains($"answered health from process {foreignProcess}", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Fact]
    public async Task FirstLaunchFindsItsOwnReceiptWhenAnotherStartAlsoPublishesOne()
    {
        using var estate = new TestEstate();
        DaemonInstance launch = RecordLaunch(estate.Root);
        RecordLaunch(estate.Root);
        DaemonEndpoint published = PublishedEndpoint(estate.Root, launch);
        var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced", 3, "now", launch.ProcessId);
        var status = new StatusResponse("Launched estate", JsonSerializer.SerializeToElement(new { estate = new { name = "Launched estate" } }), false);
        using var connection = new DaemonConnection(estate.Root, _ => published, endpoint =>
        {
            Assert.Equal("vericairn-launch-" + launch.InstanceId.ToString("N"), endpoint.Address);
            return new VericairnClient(new HttpClient(new FixtureHttp((request, _) =>
            {
                HttpContent content = request.RequestUri!.AbsolutePath == "/v1/health"
                    ? JsonContent.Create(health, options: ProtocolJson.Options)
                    : JsonContent.Create(status, options: ProtocolJson.Options);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            })) { BaseAddress = new("http://fixture.invalid") });
        });

        Assert.Equal(LaunchReconnect.Connected, await connection.ReconnectAsync(launch, TestContext.Current.CancellationToken));
        Assert.Null(connection.Api);
        (LaunchReconnect result, StatusResponse? response) = await connection.ReadLaunchStatusAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LaunchReconnect.Connected, result);
        Assert.Equal(status.Text, response?.Text);
        Assert.NotNull(connection.Api);
    }

    [Fact]
    public async Task FirstLaunchRefusesAReplacementThatAnswersAfterMatchingHealth()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-replaced");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch });
        DaemonEndpoint published = PublishedEndpoint(estate.Root, launch);
        string launchAddress = "vericairn-launch-" + launch.InstanceId.ToString("N");
        var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced", 3, "now", launch.ProcessId);
        const string successor = "Replacement Estate";
        var replacement = new StatusResponse(successor, JsonSerializer.SerializeToElement(new { estate = new { name = successor } }), false);
        List<string> requests = [];
        using var connection = new DaemonConnection(estate.Root, _ => manager.Started ? published : null, endpoint =>
        {
            Assert.Equal(launchAddress, endpoint.Address);
            return new VericairnClient(new HttpClient(new FixtureHttp(Respond)) { BaseAddress = new("http://fixture.invalid") });
        });
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Equal(["/v1/health", "/v1/status"], requests);
            Assert.NotEqual(successor, shell.EstateName);
            Assert.Contains("could not be confirmed after the first status read", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }

        Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken _)
        {
            string path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            if (path == "/v1/health")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(health, options: ProtocolJson.Options) });
            }
            if (path == "/v1/status")
            {
                // Give startup a valid successor response even if its transport was asked to use the launch address.
                published = published with { ProcessId = launch.ProcessId + 1 };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(replacement, options: ProtocolJson.Options) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    [Fact]
    public async Task FirstLaunchDoesNotDiscoverAnotherDaemonWhenTheSuccessfulCommandDoesNotIdentifyItsLaunch()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-no-identity");
        var unrelated = new DaemonInstance(1234, Guid.NewGuid());
        const string detail = "An existing daemon answered";
        var manager = new StartingRuntime(new RuntimeOutcome(true, detail));
        int healthReads = 0;
        using var connection = TestConnection(estate.Root, manager, unrelated, _ =>
        {
            healthReads++;
            var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced", 3, "now", unrelated.ProcessId);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(health, options: ProtocolJson.Options) });
        });
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Equal(0, healthReads);
            Assert.Contains("did not identify a newly launched daemon", shell.Status, StringComparison.Ordinal);
            Assert.Contains(detail, shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Fact]
    public async Task AStartThatLosesTheDaemonRaceConnectsWithoutRefresh()
    {
        using var estate = new TestEstate();
        var winner = new DaemonInstance(1234, Guid.NewGuid());
        using var daemon = new LaunchedEstate(estate, winner);
        using var connection = daemon.FromPublication();
        string preferences = Seed.Temp("first-launch-race");
        string publication = DaemonDiscovery.EndpointFilePath(estate.Root);
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var manager = new StartingRuntime(Start);
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            daemon.AnswerStatus();
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: cancellation));

            output.WriteLine($"After start, before Refresh: {shell.RuntimeMode}. {shell.Status}");
            Assert.Equal("daemon", shell.RuntimeMode);
            Assert.Equal("Test Estate", shell.EstateName);
            Assert.Equal(["/v1/health", "/v1/status"], daemon.Requests.Take(2));
            IEstateApi accepted = Assert.IsAssignableFrom<IEstateApi>(connection.Api);
            Assert.Equal(winner.ProcessId, (await accepted.HealthAsync(cancellation)).ProcessId);
            Assert.DoesNotContain("The start command failed", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(publication);
            Directory.Delete(preferences, recursive: true);
        }

        RuntimeOutcome Start(string root)
        {
            using var error = new StringWriter();
            var lifecycle = new DaemonLifecycle(new CommandContext(error: error, cancellationToken: cancellation), _ => daemon.Health);
            int exit = lifecycle.RuntimeStart(root, json: false, Launch);
            string diagnostic = error.ToString().Trim();
            output.WriteLine($"runtime start exit {exit}: {diagnostic}");
            Assert.NotEqual(0, exit);
            Assert.Contains($"Daemon {winner.ProcessId} already serves this estate", diagnostic, StringComparison.Ordinal);
            return new RuntimeOutcome(false, diagnostic);

            string? Launch(string target, Action launched, out (DaemonEndpoint, HealthResponse)? ready)
            {
                Assert.False(File.Exists(publication));
                launched();
                // The CLI has missed discovery and called the launcher. The winner publishes before the launched daemon checks.
                Directory.CreateDirectory(Path.GetDirectoryName(publication)!);
                File.WriteAllBytes(publication, JsonSerializer.SerializeToUtf8Bytes(daemon.Published, ProtocolJson.Options));

                using var daemonError = new StringWriter();
                var child = new DaemonLifecycle(new CommandContext(error: daemonError, cancellationToken: cancellation), _ => daemon.Health);
                int childExit = child.RuntimeServe(target, loopback: false);
                Assert.NotEqual(0, childExit);
                ready = null;
                return $"The daemon exited with code {childExit} before serving: {daemonError.ToString().Trim()}";
            }
        }
    }

    [Fact]
    public async Task AFailedStartKeepsItsDiagnosticWhenRediscoveryFindsNoDaemon()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-failed-discovery");
        const string detail = "The CLI could not start the child";
        var manager = new StartingRuntime(new RuntimeOutcome(false, detail));
        int discoveries = 0;
        using var connection = new DaemonConnection(estate.Root, _ =>
        {
            discoveries++;
            return null;
        }, _ => throw new InvalidOperationException("There is no discovered endpoint to connect to."));
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Contains("The start command failed", shell.Status, StringComparison.Ordinal);
            Assert.Contains(detail, shell.Status, StringComparison.Ordinal);
            Assert.Equal(2, discoveries);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Theory]
    [InlineData("automatic start")]
    [InlineData("Start Runtime")]
    public async Task FirstLaunchReportsItsLastRefusalWhenTheHealthRetryDoesNotAnswerByTheDeadline(string start)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-reconnect-deadline");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(Starts(start, new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch }));
        var clock = new ClientClock();
        var retryEntered = TestTiming.Signal();
        int healthReads = 0;
        // The fixture answers health alone, so a status read fails the test: the window ends before any status is read.
        using var connection = TestConnection(estate.Root, manager, launch, async token =>
        {
            if (Interlocked.Increment(ref healthReads) == 1) throw new ClientRefusedException("fixture health refused");
            retryEntered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The test must expire the reconnect deadline.");
        });
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences)) { Clock = clock };
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task open = await BeginStartAsync(shell, estate.Root, start, opening.Token);
        try
        {
            await retryEntered.Task.WaitAsync(TestTiming.HangTimeout, opening.Token);
            clock.Elapse(TimeSpan.FromSeconds(10));
            await open.WaitAsync(TestTiming.HangTimeout, opening.Token);

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Contains($"No verified startup response for process {launch.ProcessId} within 10 seconds", shell.Status, StringComparison.Ordinal);
            Assert.Contains("Last connection check: fixture health refused", shell.Status, StringComparison.Ordinal);
            Assert.Contains("Start reported: CLI observed the child ready", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            opening.Cancel();
            await open;
            Directory.Delete(preferences, recursive: true);
        }
    }

    // Since 0.9.7 (FIX-224) a status read confirms each release run's CI pass live, with up to eight seconds for each of its two
    // derivations, so the first status of an estate whose provider does not answer takes about 16 seconds. The launch window bounds
    // health and the launch's confirmation only; the first status is read after it, under the client's ordinary Status deadline.
    [Theory]
    [InlineData("automatic start")]
    [InlineData("Start Runtime")]
    public async Task AFirstStatusSlowerThanTheLaunchWindowConnects(string start)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-slow-status");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(Starts(start, new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch }));
        using var daemon = new LaunchedEstate(estate, launch);
        using var connection = daemon.Connection(manager);
        var clock = new ClientClock();
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences)) { Clock = clock };
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        try
        {
            Task starting = await BeginStartAsync(shell, estate.Root, start, cancellation);
            await daemon.StatusRead.WaitAsync(TestTiming.HangTimeout, cancellation);
            clock.Elapse(TimeSpan.FromSeconds(16));
            daemon.AnswerStatus();
            await starting.WaitAsync(TestTiming.HangTimeout, cancellation);

            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode {shell.RuntimeMode}. Status: {shell.Status}");
            Assert.NotNull(connection.Api);
            Assert.Equal("Test Estate", shell.EstateName);
            Assert.Equal(["/v1/health", "/v1/status"], daemon.Requests.Take(2));
            Assert.Single(daemon.Requests, path => path == "/v1/status");
            Assert.Null(shell.LastFailure);
            Assert.DoesNotContain("could not connect to a daemon from its start request", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Theory]
    [InlineData("automatic start")]
    [InlineData("Start Runtime")]
    public async Task AFirstStatusThatReachesTheOrdinaryDeadlineReportsTheStatusErrorAsBefore(string start)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-status-deadline");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(Starts(start, new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch }));
        using var daemon = new LaunchedEstate(estate, launch);
        // The client's own clock, which its ordinary Status deadline is judged by.
        var client = new ClientClock();
        using var connection = daemon.Connection(manager, client);
        var clock = new ClientClock();
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences)) { Clock = clock };
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        try
        {
            Task starting = await BeginStartAsync(shell, estate.Root, start, cancellation);
            await daemon.StatusRead.WaitAsync(TestTiming.HangTimeout, cancellation);
            clock.Elapse(TimeSpan.FromSeconds(16));
            client.Elapse(ClientOperation.Deadline("Status"));
            await starting.WaitAsync(TestTiming.HangTimeout, cancellation);

            // As before 0.9.7: the instance that answered health stays connected, and the status read's own failure is shown.
            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode {shell.RuntimeMode}. Status: {shell.Status}");
            Assert.Equal("timed-out", shell.LastFailure?.Code);
            Assert.Contains("The request timed out.", shell.Status, StringComparison.Ordinal);
            Assert.DoesNotContain("No verified startup response", shell.Status, StringComparison.Ordinal);
            Assert.DoesNotContain("could not connect to a daemon from its start request", shell.Status, StringComparison.Ordinal);
            Assert.NotEqual("Test Estate", shell.EstateName);
            AssertRemembered(estate.Root, shell, preferences);
        }
        finally
        {
            daemon.AnswerStatus();
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Theory]
    [InlineData("automatic start")]
    [InlineData("Start Runtime")]
    public async Task AFirstStatusThatFailsReportsTheStatusErrorAsBefore(string start)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-status-failure");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(Starts(start, new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch }));
        using var daemon = new LaunchedEstate(estate, launch) { StatusFails = true };
        using var connection = daemon.Connection(manager);
        var clock = new ClientClock();
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences)) { Clock = clock };
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        try
        {
            Task starting = await BeginStartAsync(shell, estate.Root, start, cancellation);
            await daemon.StatusRead.WaitAsync(TestTiming.HangTimeout, cancellation);
            clock.Elapse(TimeSpan.FromSeconds(16));
            daemon.AnswerStatus();
            await starting.WaitAsync(TestTiming.HangTimeout, cancellation);

            // As before 0.9.7: the instance that answered health stays connected, and the status read's own failure is shown.
            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode {shell.RuntimeMode}. Status: {shell.Status}");
            Assert.Equal("refused", shell.LastFailure?.Code);
            Assert.Contains("500 (Internal Server Error)", shell.Status, StringComparison.Ordinal);
            Assert.DoesNotContain("No verified startup response", shell.Status, StringComparison.Ordinal);
            Assert.DoesNotContain("could not connect to a daemon from its start request", shell.Status, StringComparison.Ordinal);
            Assert.NotEqual("Test Estate", shell.EstateName);
            Assert.Equal(["/v1/health", "/v1/status"], daemon.Requests);
            AssertRemembered(estate.Root, shell, preferences);
        }
        finally
        {
            daemon.AnswerStatus();
            Directory.Delete(preferences, recursive: true);
        }
    }

    // A daemon that already serves the estate is reached through ordinary discovery, as before 0.9.7: when the estate opens, or when
    // the start command finds the daemon and launches nothing. No launch is recorded for it.
    [Theory]
    [InlineData("when the estate opens", "HTTP 500")]
    [InlineData("when the estate opens", "ordinary deadline")]
    [InlineData("when the start finds it", "HTTP 500")]
    [InlineData("when the start finds it", "ordinary deadline")]
    public async Task AnEstateWhoseDaemonAlreadyServesIsRememberedWhenItsFirstStatusFails(string found, string failure)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-serving-status");
        var serving = new DaemonInstance(Environment.ProcessId, Guid.NewGuid());
        var manager = new StartingRuntime(new RuntimeOutcome(true, "An existing daemon answered") { LaunchedNothing = true });
        using var daemon = new LaunchedEstate(estate, serving) { StatusFails = failure == "HTTP 500" };
        // The client's own clock, which its ordinary Status deadline is judged by.
        var client = new ClientClock();
        using var connection = found == "when the estate opens" ? daemon.Serving(client) : daemon.Connection(manager, client);
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        try
        {
            Task open = fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: cancellation));
            await daemon.StatusRead.WaitAsync(TestTiming.HangTimeout, cancellation);
            if (failure == "HTTP 500") daemon.AnswerStatus();
            else client.Elapse(ClientOperation.Deadline("Status"));
            await open.WaitAsync(TestTiming.HangTimeout, cancellation);

            Assert.Equal(found == "when the start finds it", manager.Started);
            Assert.True(shell.RuntimeMode == "daemon", $"Runtime mode {shell.RuntimeMode}. Status: {shell.Status}");
            Assert.Equal(failure == "HTTP 500" ? "refused" : "timed-out", shell.LastFailure?.Code);
            Assert.StartsWith($"Opening {estate.Root} stopped: ", shell.Status, StringComparison.Ordinal);
            Assert.Contains(failure == "HTTP 500" ? "500 (Internal Server Error)" : "The request timed out.", shell.Status, StringComparison.Ordinal);
            Assert.NotEqual("Test Estate", shell.EstateName);
            Assert.Equal(["/v1/health", "/v1/status"], daemon.Requests);
            AssertRemembered(estate.Root, shell, preferences);
        }
        finally
        {
            daemon.AnswerStatus();
            Directory.Delete(preferences, recursive: true);
        }
    }

    // As before 0.9.7, an estate is remembered before its first status is read, so an open stopped by that read still lists it: in
    // the shell's recent estates and in the saved preferences.
    private static void AssertRemembered(string root, ShellViewModel shell, string preferences)
    {
        Assert.Contains(root, shell.Recent);
        Assert.Contains(root, new Preferences(preferences).Recent());
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("liveness")]
    [InlineData("publication")]
    public async Task ALaunchThatFailsItsRecheckAfterASlowFirstStatusStaysDisconnected(string recheck)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-slow-status-recheck");
        // The liveness check needs a launched process the test can end: a child of its own. The others use this test process.
        using Process? child = recheck == "liveness" ? LaunchPeerTests.StartIdleChild() : null;
        try
        {
            DaemonInstance launch = child is null ? RecordLaunch(estate.Root) : RecordLaunch(estate.Root, child);
            var manager = new StartingRuntime(new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch });
            using var daemon = new LaunchedEstate(estate, launch);
            using var connection = daemon.Connection(manager);
            var clock = new ClientClock();
            using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences)) { Clock = clock };
            CancellationToken cancellation = TestContext.Current.CancellationToken;

            Task open = fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: cancellation));
            await daemon.StatusRead.WaitAsync(TestTiming.HangTimeout, cancellation);
            clock.Elapse(TimeSpan.FromSeconds(16));
            switch (recheck)
            {
                case "receipt":
                    File.WriteAllText(DaemonLaunchReceipt.PathFor(estate.Root, launch.InstanceId), "invalid daemon receipt");
                    break;
                case "liveness":
                    LaunchPeerTests.Stop(child!);
                    Assert.True(child!.HasExited, "The launched stand-in did not exit.");
                    break;
                case "publication":
                    daemon.Published = daemon.Published with { ProcessId = launch.ProcessId + 1 };
                    break;
            }
            daemon.AnswerStatus();
            await open.WaitAsync(TestTiming.HangTimeout, cancellation);

            string diagnostic = recheck == "receipt" ? DaemonConnection.LaunchReceiptRefusal
                : "The launched daemon could not be confirmed after the first status read";
            Assert.True(shell.Status.Contains($"Expected process {launch.ProcessId}. {diagnostic}", StringComparison.Ordinal)
                && !shell.Status.Contains("No verified startup response", StringComparison.Ordinal), $"Status: {shell.Status}");
            Assert.Contains("Workbench could not connect to a daemon from its start request", shell.Status, StringComparison.Ordinal);
            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.NotEqual("Test Estate", shell.EstateName);
            Assert.Equal(["/v1/health", "/v1/status"], daemon.Requests);
        }
        finally
        {
            if (child is not null) LaunchPeerTests.Stop(child);
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("malformed")]
    [InlineData("wrong version")]
    [InlineData("wrong process")]
    [InlineData("wrong creation marker")]
    [InlineData("wrong launch")]
    [InlineData("wrong socket")]
    [InlineData("non-normalized socket")]
    [InlineData("directory")]
    [InlineData("FIFO")]
    [InlineData("link to FIFO")]
    [InlineData("link to regular receipt")]
    [InlineData("link to receipt directory")]
    public async Task FirstLaunchRefusesUnusableReceiptsEvenWhenTheMatchingPublicationIsAvailable(string fault)
    {
        Assert.SkipWhen((fault is "FIFO" or "link to FIFO") && !OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux(),
            "This receipt fixture needs a Unix FIFO.");
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-unusable-receipt");
        DaemonInstance launch = RecordLaunch(estate.Root);
        string path = DaemonLaunchReceipt.PathFor(estate.Root, launch.InstanceId);
        string? fifo = null;
        var damaged = TestTiming.Signal();
        DaemonEndpoint publication = PublishedEndpoint(estate.Root, launch);
        if (fault is "wrong socket" or "non-normalized socket")
        {
            string address = fault == "wrong socket" ? Path.Combine(estate.Root, "daemon.sock")
                : Path.Combine(preferences, "..", Path.GetFileName(preferences), "daemon.sock");
            publication = publication with { Kind = "unix", Address = address };
        }

        var manager = new StartingRuntime(new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch }, DamageReceipt);
        int discoveriesAfterStart = 0;
        int connectionAttempts = 0;
        using var connection = new DaemonConnection(estate.Root, _ =>
        {
            if (!manager.Started) return null;
            discoveriesAfterStart++;
            return publication;
        }, _ =>
        {
            connectionAttempts++;
            throw new InvalidOperationException("An unusable receipt must be refused before opening a connection.");
        });
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            Task opening = fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: cancellation));
            await Task.WhenAny(damaged.Task, opening).WaitAsync(TestTiming.HangTimeout, cancellation);

            // Start the refusal bound once the fixture has installed the unusable receipt.
            TimeSpan refusalBound = TimeSpan.FromSeconds(3);
            try { await opening.WaitAsync(refusalBound, cancellation); }
            catch (TimeoutException) when (fifo is not null && !opening.IsCompleted)
            {
                // Release a regressed blocking reader before failing, so the shared UI dispatcher can continue.
                ReleaseFifoReader(fifo);
                await opening.WaitAsync(refusalBound, cancellation);
                throw;
            }

            Assert.True(manager.Started);
            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Equal(fault == "wrong socket" && !OperatingSystem.IsWindows() ? 1 : 0, discoveriesAfterStart);
            Assert.Equal(0, connectionAttempts);
            Assert.Contains("Workbench could not connect to a daemon from its start request", shell.Status, StringComparison.Ordinal);
            Assert.Contains("The local launch receipt is missing, unreadable, or does not identify the requested daemon", shell.Status, StringComparison.Ordinal);
            Assert.Contains("Start reported: CLI observed the child ready", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }

        void DamageReceipt()
        {
            using Process process = Process.GetCurrentProcess();
            var receipt = new DaemonLaunchReceipt(process.Id, DaemonLaunchReceipt.ReadCreationMarker(process), launch.InstanceId);
            string contents = File.ReadAllText(path);
            switch (fault)
            {
                case "missing":
                    File.Delete(path);
                    break;
                case "truncated":
                    File.WriteAllText(path, contents[..(contents.IndexOf(' ') + 1)]);
                    break;
                case "malformed":
                    File.WriteAllText(path, "invalid daemon receipt");
                    break;
                case "wrong version":
                    File.WriteAllText(path, "unknown" + contents[contents.IndexOf(' ')..]);
                    break;
                case "wrong process":
                    ReplaceReceipt(receipt with { ProcessId = receipt.ProcessId + 1 });
                    break;
                case "wrong creation marker":
                    ReplaceReceipt(receipt with { CreationMarker = receipt.CreationMarker + 1 });
                    break;
                case "wrong launch":
                    ReplaceReceipt(receipt with { InstanceId = Guid.NewGuid() });
                    break;
                case "wrong socket":
                    string otherSocket = DaemonLaunchReceipt.LaunchAddress("unix", Path.Combine(preferences, "daemon.sock"), launch.InstanceId)!;
                    ReplaceReceipt(receipt with { SocketPath = otherSocket });
                    break;
                case "non-normalized socket":
                    ReplaceReceipt(receipt with { SocketPath = DaemonLaunchReceipt.LaunchAddress("unix", publication.Address, launch.InstanceId) });
                    break;
                case "directory":
                    File.Delete(path);
                    Directory.CreateDirectory(path);
                    break;
                case "FIFO":
                    File.Delete(path);
                    fifo = path;
                    MakeFifo(fifo);
                    break;
                case "link to FIFO":
                    File.Delete(path);
                    fifo = Path.Combine(preferences, "receipt-fifo");
                    MakeFifo(fifo);
                    CreateReceiptLink(path, fifo);
                    break;
                case "link to regular receipt":
                    string target = path + ".target";
                    File.Move(path, target);
                    CreateReceiptLink(path, target);
                    break;
                case "link to receipt directory":
                    string directory = Path.GetDirectoryName(path)!;
                    string moved = Path.Combine(preferences, "receipts");
                    Directory.Move(directory, moved);
                    CreateReceiptLink(directory, moved, directory: true);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown receipt fixture.");
            }

            damaged.TrySetResult();
        }

        void ReplaceReceipt(DaemonLaunchReceipt replacement)
        {
            File.Delete(path);
            replacement.Publish(path);
        }
    }

    private static void CreateReceiptLink(string path, string target, bool directory = false)
    {
        try
        {
            if (directory) Directory.CreateSymbolicLink(path, target);
            else File.CreateSymbolicLink(path, target);
        }
        catch (Exception error) when (OperatingSystem.IsWindows()
            && (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
        {
            Assert.Skip("Creating a symbolic link requires Windows Developer Mode or symbolic link privileges.");
        }
    }

    private static void MakeFifo(string path)
    {
        const uint ownerReadWrite = 0x180;
        int result = MkFifo(path, ownerReadWrite);
        Assert.True(result == 0, $"Could not create the fixture FIFO (errno {Marshal.GetLastPInvokeError()}).");
    }

    private static void ReleaseFifoReader(string path)
    {
        UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
        using var writer = new SafeFileHandle(UnixFileOpen.OpenAt(-1, path,
            UnixFileOpenFlags.WriteOnly | flags.NoFollow | flags.NonBlock | flags.CloseOnExec), ownsHandle: true);
        Assert.False(writer.IsInvalid, $"Could not release the fixture FIFO reader (errno {Marshal.GetLastPInvokeError()}).");
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
#pragma warning disable CA2101 // Explicit UTF-8 Unix paths.
    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054

    [Theory]
    [InlineData("before the first read")]
    [InlineData("during the first status read")]
    public async Task ReconnectingRefusesAnEndpointPublicationItCannotReadWithoutWaiting(string when)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux(), "This publication fixture needs a Unix FIFO.");
        using var estate = new TestEstate();
        DaemonInstance launch = RecordLaunch(estate.Root);
        string publication = DaemonDiscovery.EndpointFilePath(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(publication)!);
        File.WriteAllBytes(publication, JsonSerializer.SerializeToUtf8Bytes(PublishedEndpoint(estate.Root, launch), ProtocolJson.Options));
        var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced", 3, "now", launch.ProcessId);
        var status = new StatusResponse("Test Estate", JsonSerializer.SerializeToElement(new { estate = new { name = "Test Estate" } }), false);
        // A FIFO takes the publication's name: an ordinary read of it waits until something writes to it.
        if (when == "before the first read") ReplaceWithFifo();
        List<string> requests = [];
        // The production publication read, with a transport that answers as the launched daemon.
        using var connection = new DaemonConnection(estate.Root, (_, _) =>
            new VericairnClient(new HttpClient(new FixtureHttp(Respond)) { BaseAddress = new("http://fixture.invalid") }));
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        try
        {
            Task<(LaunchReconnect Result, StatusResponse? Status)> reconnect = Task.Run(async () =>
                await connection.ReconnectAsync(launch, cancellation) is LaunchReconnect.Connected
                    ? await connection.ReadLaunchStatusAsync(cancellation)
                    : (LaunchReconnect.Unavailable, null), cancellation);
            if (await Task.WhenAny(reconnect, Task.Delay(TimeSpan.FromSeconds(3), cancellation)) != reconnect)
            {
                // Release a regressed blocking reader before failing, so no thread is left waiting on the FIFO.
                ReleaseFifoReader(publication);
                await reconnect.WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Fail($"Reconnecting waited on the FIFO at the endpoint publication {when}.");
            }

            (LaunchReconnect result, StatusResponse? read) = await reconnect;
            string[] expected = when == "before the first read" ? [] : ["/v1/health", "/v1/status"];
            Assert.Equal(LaunchReconnect.Unavailable, result);
            Assert.Null(read);
            Assert.Null(connection.Api);
            Assert.Equal(expected, requests);
            Assert.Contains($"Workbench did not read the daemon's endpoint publication {publication}", connection.Where, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(publication);
        }

        Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken _)
        {
            string resource = request.RequestUri!.AbsolutePath;
            requests.Add(resource);
            if (resource == "/v1/health")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(health, options: ProtocolJson.Options) });

            Assert.Equal("/v1/status", resource);
            ReplaceWithFifo();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(status, options: ProtocolJson.Options) });
        }

        void ReplaceWithFifo()
        {
            File.Delete(publication);
            MakeFifo(publication);
        }
    }

    [Fact]
    public async Task FirstLaunchRefusesAReceiptThatBecomesMalformedDuringTheFirstStatusRead()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-receipt-changed");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch });
        DaemonEndpoint publication = PublishedEndpoint(estate.Root, launch);
        var health = new HealthResponse(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced", 3, "now", launch.ProcessId);
        const string name = "View from a launch with unusable evidence";
        var status = new StatusResponse(name, JsonSerializer.SerializeToElement(new { estate = new { name } }), false);
        List<string> requests = [];
        using var connection = new DaemonConnection(estate.Root, _ => manager.Started ? publication : null, _ =>
            new VericairnClient(new HttpClient(new FixtureHttp(Respond)) { BaseAddress = new("http://fixture.invalid") }));
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Equal(["/v1/health", "/v1/status"], requests);
            Assert.NotEqual(name, shell.EstateName);
            Assert.Contains("The local launch receipt is missing, unreadable, or does not identify the requested daemon", shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }

        Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken _)
        {
            string resource = request.RequestUri!.AbsolutePath;
            requests.Add(resource);
            if (resource == "/v1/health")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(health, options: ProtocolJson.Options) });

            Assert.Equal("/v1/status", resource);
            File.WriteAllText(DaemonLaunchReceipt.PathFor(estate.Root, launch.InstanceId), "invalid daemon receipt");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(status, options: ProtocolJson.Options) });
        }
    }

    private static DaemonConnection TestConnection(string root, StartingRuntime manager, DaemonInstance endpoint, Func<CancellationToken, Task<HttpResponseMessage>> health)
    {
        DaemonEndpoint published = PublishedEndpoint(root, endpoint);
        return new DaemonConnection(root, _ => manager.StartSucceeded ? published : null, _ =>
            new VericairnClient(new HttpClient(new FixtureHttp((request, token) =>
            {
                Assert.Equal("/v1/health", request.RequestUri!.AbsolutePath);
                return health(token);
            })) { BaseAddress = new("http://fixture.invalid") }));
    }

    private static DaemonEndpoint PublishedEndpoint(string root, DaemonInstance launch) =>
        new("pipe", "fixture", launch.ProcessId, "now", root, ApiVersion.Current);

    private static DaemonInstance RecordLaunch(string root)
    {
        using Process process = Process.GetCurrentProcess();
        return RecordLaunch(root, process);
    }

    private static DaemonInstance RecordLaunch(string root, Process process)
    {
        var launch = new DaemonInstance(process.Id, Guid.NewGuid());
        string path = DaemonLaunchReceipt.PathFor(root, launch.InstanceId);
        DaemonLaunchReceipt.Publish(path, process, launch.InstanceId);
        return launch;
    }

    // The starts a test makes: opening the estate starts its daemon, and before Start Runtime runs the open's own start fails.
    private static RuntimeOutcome[] Starts(string start, RuntimeOutcome launched) => start switch
    {
        "automatic start" => [launched],
        "Start Runtime" => [new RuntimeOutcome(false, "The CLI could not start the child"), launched],
        _ => throw new ArgumentOutOfRangeException(nameof(start), start, "Unknown start."),
    };

    // Begins the start under test and returns it unfinished.
    private async Task<Task> BeginStartAsync(ShellViewModel shell, string root, string start, CancellationToken cancellationToken)
    {
        if (start == "automatic start") return fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: cancellationToken));

        await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: cancellationToken));
        Assert.Equal("unavailable", shell.RuntimeMode);
        Assert.Contains("The start command failed", shell.Status, StringComparison.Ordinal);
        return fixture.UiAsync(() => shell.StartRuntimeAsync(cancellationToken));
    }

    private sealed class FixtureHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    /// <summary>
    /// The launched daemon at its published endpoint, as the production connection reaches it after a recorded launch: health names
    /// the launched process, the first status waits until the test answers it, and the other reads of the first view are answered by
    /// the estate's own service. Every request path is recorded. It also stands for a daemon that already serves the estate, which
    /// ordinary discovery reaches with no recorded launch.
    /// </summary>
    private sealed class LaunchedEstate(TestEstate estate, DaemonInstance launch) : IDisposable
    {
        private readonly EstateService service = EstateService.Open(estate.Root);
        private readonly TaskCompletionSource statusRead = TestTiming.Signal();
        private readonly TaskCompletionSource statusAnswered = TestTiming.Signal();

        internal ConcurrentQueue<string> Requests { get; } = new();

        internal DaemonEndpoint Published { get; set; } = PublishedEndpoint(estate.Root, launch);

        internal HealthResponse Health => new(ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "repository-synced",
            estate.RecordFormat, Published.StartedAt, launch.ProcessId);

        // Completes when the first status read reaches the daemon.
        internal Task StatusRead => statusRead.Task;

        internal void AnswerStatus() => statusAnswered.TrySetResult();

        // Set to answer the status read with HTTP 500, once the test answers it, in place of the estate's status.
        internal bool StatusFails { get; init; }

        // The production connection, discovering this daemon's publication once a start was made; the client's deadlines are judged
        // by the given clock.
        internal DaemonConnection Connection(StartingRuntime manager, TimeProvider? clientClock = null) =>
            Connect(() => manager.StartSucceeded, clientClock);

        // The production connection to a daemon that serves before the estate opens: its publication is there from the first.
        internal DaemonConnection Serving(TimeProvider? clientClock = null) => Connect(() => true, clientClock);

        internal DaemonConnection FromPublication() => new(estate.Root, (endpoint, launched) =>
        {
            Assert.Equal(Published, endpoint);
            Assert.Null(launched);
            return Client();
        });

        private DaemonConnection Connect(Func<bool> published, TimeProvider? clientClock) =>
            new(estate.Root, _ => published() ? Published : null, _ => Client(clientClock));

        private VericairnClient Client(TimeProvider? clientClock = null) =>
            new(new HttpClient(new FixtureHttp(RespondAsync)) { BaseAddress = new("http://fixture.invalid") })
            {
                OperationClock = clientClock ?? TimeProvider.System,
            };

        private async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Requests.Enqueue(path);
            if (path == "/v1/status" && StatusFails)
            {
                await StatusHeldAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            object? body = path switch
            {
                "/v1/health" => Health,
                "/v1/status" => await StatusAsync(cancellationToken),
                "/v1/devices" => await Api.DevicesAsync(cancellationToken),
                "/v1/progress" => await Api.ProgressAsync(cancellationToken),
                _ => null,
            };
            return body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType(), options: ProtocolJson.Options) };
        }

        private async Task<StatusResponse> StatusAsync(CancellationToken cancellationToken)
        {
            await StatusHeldAsync(cancellationToken);
            return await Api.StatusAsync(cancellationToken);
        }

        // Signals that a status read reached the daemon, and holds it until the test answers.
        private async Task StatusHeldAsync(CancellationToken cancellationToken)
        {
            statusRead.TrySetResult();
            await statusAnswered.Task.WaitAsync(cancellationToken);
        }

        private IEstateApi Api => service;

        public void Dispose() => service.Dispose();
    }

    [Fact]
    public async Task AFailedSharedProgressReadStillProducesMandatoryUnknownAttention()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-failed-progress");
        using var connection = new MeteredConnection(estate.Root) { FailProgress = true };
        using var shell = new ShellViewModel(_ => connection, StartMetered(connection), new Preferences(preferences));
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(1, connection.Meter.Calls.Count(c => c.Name == "Progress"));
            Assert.Contains(shell.Attention, item => item.Kind == "unknown-check" && item.State == "unknown" && item.Why.Contains("source unavailable: progress", StringComparison.Ordinal));
            connection.Meter.FailProgress = false;
            await fixture.UiAsync(() => shell.RefreshAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.DoesNotContain(shell.Attention, item => item.Why.Contains("source unavailable: progress", StringComparison.Ordinal));
            Assert.NotEmpty(shell.Progress);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task FirstLaunchReadsEachHomeProjectionOnceRegardlessOfUnshownHistory(int records)
    {
        using var estate = new TestEstate();
        RecordEnvelope order = estate.Add("work-order", estate.BuilderId, """{"key":"PERF","kind":"ordinary","title":"Budget","intent":"Measure.","scope":["x"],"exitQuestion":"?","inputs":[],"deliverables":["y"]}""");
        for (int i = 4; i < records; i++)
        {
            estate.Add("work-status", estate.BuilderId, """{"status":"active","note":"Generated for the first launch measurement."}""", new RecordReference("work-order", order.Id, null));
        }

        string preferences = Seed.Temp("first-launch-prefs");
        using var connection = new MeteredConnection(estate.Root);
        using var shell = new ShellViewModel(_ => connection, StartMetered(connection), new Preferences(preferences)) { ActingOverride = estate.OperatorId };
        try
        {
            var watch = Stopwatch.StartNew();
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));
            output.WriteLine($"{records} records: open {watch.Elapsed.TotalMilliseconds:F2} ms, service start {connection.StartMilliseconds:F2} ms");
            foreach (var group in connection.Meter.Calls.GroupBy(c => c.Name))
            {
                output.WriteLine($"  {group.Key}: {group.Count()} calls, {group.Sum(c => c.Milliseconds):F2} ms");
            }

            Assert.Equal("Test Estate", shell.EstateName);
            Assert.Equal("active", Assert.Single(shell.WorkOrders).Status);
            Assert.Equal("daemon", shell.RuntimeMode);
            Assert.Empty(shell.Attention);
            Assert.NotEmpty(shell.Progress);
            Assert.Contains("Test Operator", shell.ActingPrincipal, StringComparison.Ordinal);
            Assert.Contains("PERF", shell.HumanStatus, StringComparison.Ordinal);
            Assert.Equal(1, connection.Meter.Calls.Count(c => c.Name == "Status"));
            Assert.Equal(1, connection.Meter.Calls.Count(c => c.Name == "Progress"));
            Assert.Equal(1, connection.Meter.Calls.Count(c => c.Name == "Records:principal"));
            // Exactly one materialization and envelope parse per original for initial validation. None of the subsequent
            // first-screen projections rereads or reparses the growing history it does not display.
            Assert.Equal(records, connection.Service.Session.ParsedFiles);
            Assert.Equal(records, connection.Service.Session.Live.FilesRead);

            // A later refresh must still observe additions and principal revisions, not keep a session-wide UI cache.
            estate.Add("work-status", estate.BuilderId, """{"status":"submitted","note":"Ready for review."}""", new RecordReference("work-order", order.Id, null));
            estate.Add("principal", estate.OperatorId, """{"kind":"human","name":"Renamed Operator","roles":["operator"]}""", supersedes: estate.OperatorId);
            await fixture.UiAsync(() => shell.RefreshAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("submitted", Assert.Single(shell.WorkOrders).Status);
            Assert.Contains("Renamed Operator", shell.ActingPrincipal, StringComparison.Ordinal);
            Assert.Equal(records + 2, connection.Service.Session.ParsedFiles);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    private sealed class MeteredConnection(string root) : IEstateConnection
    {
        private EstateService? service;
        private IEstateApi? started;
        private int probesAfterStart;
        public string Root => root;
        public IEstateApi? Api => probesAfterStart >= ProbesBeforeReady ? started : null;
        public string Mode => Api is null ? "unavailable" : "daemon";
        public string Where => "Fixture service in process";
        public ApiMeter Meter => (ApiMeter)Api!;
        public EstateService Service => service!;
        public bool FailProgress { get; init; }
        public int ProbesBeforeReady { get; init; }
        public DaemonInstance Launch { get; } = new(1234, Guid.NewGuid());
        public List<DaemonInstance> ReconnectAttempts { get; } = [];
        public double StartMilliseconds { get; private set; }
        public void Refresh()
        {
            if (started is not null) probesAfterStart++;
        }

        public Task<LaunchReconnect> ReconnectAsync(DaemonInstance launch, CancellationToken cancellationToken)
        {
            ReconnectAttempts.Add(launch);
            if (launch != Launch) return Task.FromResult(LaunchReconnect.Mismatch);
            Refresh();
            return Task.FromResult(Api is null ? LaunchReconnect.Unavailable : LaunchReconnect.Connected);
        }

        public async Task<(LaunchReconnect, StatusResponse?)> ReadLaunchStatusAsync(CancellationToken cancellationToken)
        {
            if (Api is not { } api) return (LaunchReconnect.Unavailable, null);
            return (LaunchReconnect.Connected, await api.StatusAsync(cancellationToken: cancellationToken).ConfigureAwait(false));
        }

        public void Start()
        {
            var watch = Stopwatch.StartNew();
            service = EstateService.Open(root);
            started = DispatchProxy.Create<IEstateApi, ApiMeter>();
            var meter = (ApiMeter)started;
            meter.Target = service;
            meter.FailProgress = FailProgress;
            StartMilliseconds = watch.Elapsed.TotalMilliseconds;
        }
        public void Dispose() => service?.Dispose();
    }

    private static StartingRuntime StartMetered(MeteredConnection connection) =>
        new(new RuntimeOutcome(true, "Fixture service started") { Launch = connection.Launch }, connection.Start);

    private sealed class StartingRuntime(Func<string, RuntimeOutcome> start) : IRuntimeManager
    {
        public StartingRuntime(RuntimeOutcome[] outcomes, Action? start = null) : this(ScriptedStarts(outcomes, start))
        {
        }

        public StartingRuntime(RuntimeOutcome outcome, Action? start = null) : this([outcome], start)
        {
        }

        public bool Started { get; private set; }
        public bool StartSucceeded { get; private set; }

        public Task<RuntimeOutcome> StartAsync(string root)
        {
            RuntimeOutcome outcome = start(root);
            Started = true;
            StartSucceeded = outcome.Ok;
            return Task.FromResult(outcome);
        }

        // Answers each start with the next outcome, and with the last once they run out.
        private static Func<string, RuntimeOutcome> ScriptedStarts(RuntimeOutcome[] outcomes, Action? start)
        {
            int starts = 0;
            return _ =>
            {
                start?.Invoke();
                return outcomes[Math.Min(starts++, outcomes.Length - 1)];
            };
        }

        public Task<RuntimeOutcome> StopAsync(string root) => throw new NotSupportedException();
        public Task<RuntimeOutcome> InstallPlanAsync(string root) => throw new NotSupportedException();
        public Task<RuntimeOutcome> InstallAsync(string root) => throw new NotSupportedException();
        public Task<RuntimeOutcome> UninstallAsync(string root) => throw new NotSupportedException();
    }

    public class ApiMeter : DispatchProxy
    {
        public IEstateApi Target { get; set; } = null!;
        public List<(string Name, double Milliseconds)> Calls { get; } = [];
        public bool FailProgress { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                if (FailProgress && targetMethod!.Name is "Progress" or "ProgressAsync") { throw new IOException("fixture progress unavailable"); }
                return targetMethod!.Invoke(Target, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
            finally
            {
                string name = targetMethod!.Name.Replace("Async", string.Empty, StringComparison.Ordinal) + (args?.FirstOrDefault() is string first ? ":" + first : string.Empty);
                Calls.Add((name, watch.Elapsed.TotalMilliseconds));
            }
        }
    }
}
