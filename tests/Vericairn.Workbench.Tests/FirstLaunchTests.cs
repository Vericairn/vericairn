// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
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
            Assert.Contains($"Expected process {launch.ProcessId}, instance {launch.InstanceId}", shell.Status, StringComparison.Ordinal);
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
            Assert.Equal(published.ForLaunch()?.Address, endpoint.Address);
            return new VericairnClient(new HttpClient(new FixtureHttp((request, _) =>
            {
                HttpContent content = request.RequestUri!.AbsolutePath == "/v1/health"
                    ? JsonContent.Create(health, options: ProtocolJson.Options)
                    : JsonContent.Create(status, options: ProtocolJson.Options);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            })) { BaseAddress = new("http://fixture.invalid") });
        });

        (LaunchReconnect result, StatusResponse? response) = await connection.ReconnectAsync(launch, TestContext.Current.CancellationToken);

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
        string launchAddress = published.ForLaunch()!.Address;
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
                published = published with { ProcessId = launch.ProcessId + 1, InstanceId = Guid.NewGuid() };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(replacement, options: ProtocolJson.Options) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstLaunchDoesNotDiscoverAnotherDaemonWhenTheCommandReportsNoLaunch(bool ok)
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-no-identity");
        var unrelated = new DaemonInstance(1234, Guid.NewGuid());
        string detail = ok ? "An existing daemon answered" : "The CLI could not start the child";
        var manager = new StartingRuntime(new RuntimeOutcome(ok, detail));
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
            Assert.Contains(ok ? "did not identify a newly launched daemon" : "The start command failed", shell.Status, StringComparison.Ordinal);
            Assert.Contains(detail, shell.Status, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(preferences, recursive: true);
        }
    }

    [Fact]
    public async Task FirstLaunchReportsItsLastRefusalWhenTheHealthRetryDoesNotAnswerByTheDeadline()
    {
        using var estate = new TestEstate();
        string preferences = Seed.Temp("first-launch-reconnect-deadline");
        DaemonInstance launch = RecordLaunch(estate.Root);
        var manager = new StartingRuntime(new RuntimeOutcome(true, "CLI observed the child ready") { Launch = launch });
        var clock = new ClientClock();
        var retryEntered = TestTiming.Signal();
        int healthReads = 0;
        using var connection = TestConnection(estate.Root, manager, launch, async token =>
        {
            if (Interlocked.Increment(ref healthReads) == 1) throw new ClientRefusedException("fixture health refused");
            retryEntered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The test must expire the reconnect deadline.");
        });
        using var shell = new ShellViewModel(_ => connection, manager, new Preferences(preferences)) { Clock = clock };
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task open = fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: opening.Token));
        try
        {
            await retryEntered.Task.WaitAsync(TestTiming.HangTimeout, opening.Token);
            clock.Elapse(TimeSpan.FromSeconds(10));
            await open.WaitAsync(TestTiming.HangTimeout, opening.Token);

            Assert.Null(connection.Api);
            Assert.Equal("unavailable", shell.RuntimeMode);
            Assert.Contains($"No verified startup response for process {launch.ProcessId}, instance {launch.InstanceId} within 10 seconds", shell.Status, StringComparison.Ordinal);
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

    private static DaemonConnection TestConnection(string root, StartingRuntime manager, DaemonInstance endpoint, Func<CancellationToken, Task<HttpResponseMessage>> health)
    {
        DaemonEndpoint published = PublishedEndpoint(root, endpoint);
        return new DaemonConnection(root, _ => manager.Started ? published : null, _ =>
            new VericairnClient(new HttpClient(new FixtureHttp((request, token) =>
            {
                Assert.Equal("/v1/health", request.RequestUri!.AbsolutePath);
                return health(token);
            })) { BaseAddress = new("http://fixture.invalid") }));
    }

    private static DaemonEndpoint PublishedEndpoint(string root, DaemonInstance launch) =>
        new("pipe", "fixture", launch.ProcessId, "now", root, ApiVersion.Current) { InstanceId = launch.InstanceId };

    private static DaemonInstance RecordLaunch(string root)
    {
        using Process process = Process.GetCurrentProcess();
        var launch = new DaemonInstance(process.Id, Guid.NewGuid());
        string path = DaemonLaunchReceipt.PathFor(root, launch.InstanceId);
        DaemonLaunchReceipt.Publish(path, process, launch.InstanceId);
        return launch;
    }

    private sealed class FixtureHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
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

        public async Task<(LaunchReconnect, StatusResponse?)> ReconnectAsync(DaemonInstance launch, CancellationToken cancellationToken)
        {
            ReconnectAttempts.Add(launch);
            if (launch != Launch) return (LaunchReconnect.Mismatch, null);
            Refresh();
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

    private sealed class StartingRuntime(RuntimeOutcome outcome, Action? start = null) : IRuntimeManager
    {
        public bool Started { get; private set; }

        public Task<RuntimeOutcome> StartAsync(string root)
        {
            start?.Invoke();
            Started = true;
            return Task.FromResult(outcome);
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
