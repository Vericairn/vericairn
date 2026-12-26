// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseDispatchTests
{

    [Fact]
    public void ProviderRefusalTellsTheOperatorWhatToRepairInHumanAndJsonOutput()
    {
        using var fixture = new ReleaseFixture(null);
        const string reason = "The reviewed release tag is missing. Create it at the reviewed commit and protect it.";
        fixture.Provider.BeforeHandoff = () => throw new ProviderRefusedException(reason);

        ReleaseResponse response = fixture.Service.ReleaseSubmit(fixture.Request);

        Assert.False(response.Ok);
        Assert.Equal("known-failure", response.Status);
        Assert.Equal(0, fixture.Provider.Calls);
        Assert.Contains(reason, response.Message, StringComparison.Ordinal);
        string json = JsonSerializer.Serialize(response, ProtocolJson.Options);
        Assert.Contains(reason, JsonDocument.Parse(json).RootElement.GetProperty("message").GetString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("none")]
    [InlineData("before-intent")]
    [InlineData("before-dispatch")]
    [InlineData("private-commit")]
    [InlineData("carried-notes")]
    [InlineData("changed-notes")]
    public void ReleaseDispatchRecordsExposureBeforeAnyProviderEffect(string exposureAt)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var provider = new TestProvider();
        run.Service.Providers.Register(provider);
        run.Service.Providers.RegisterReleaseAdmissionIfAbsent(provider.Provider, new SoftwareReleaseAdmission());
        const string repository = "Example/widget";
        string commit = new('a', 40);
        RecordWritten? releaseRepository = null;
        RecordEnvelope? noteSource = null;
        byte[]? dispatchedNotes = null;
        if (exposureAt == "private-commit")
        {
            RunEstate.Git(run.Clone, "remote", "add", "origin", "https://github.com/Example/widget.git");
            File.WriteAllText(Path.Combine(run.Clone, "release-notes.md"), "A draft note from the work branch.\n");
            RunEstate.Git(run.Clone, "add", "release-notes.md");
            RunEstate.Git(run.Clone, "commit", "-q", "-m", "Compose the notes for the build");
            commit = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
            releaseRepository = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("resource", run.Estate.OperatorId, RunEstate.Json($$"""
                {"kind":"repository","name":"Release source","role":"Holds the draft notes.","location":{"github":"{{repository}}"},"visibility":"private"}
                """))));
        }
        if (exposureAt is "carried-notes" or "changed-notes")
        {
            const string question = "Should the widget keep the old input?";
            string by = run.Estate.OperatorId;
            RecordWritten written = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("ask", run.Estate.BuilderId, RunEstate.Json($$"""
                {"to":"{{by}}","question":"{{question}}","recommendation":"Review the input.","consequence":"The input remains held.","state":"open"}
                """))));
            noteSource = run.Estate.Load().ById[written.Id];
            byte[] notes = Encoding.UTF8.GetBytes(question + "\n");
            ReleaseNoteExposure.Remember(run.Service.Session.Home, run.Service.Session.Manifest.Estate, notes, [noteSource.Reference]);
            dispatchedNotes = exposureAt == "carried-notes" ? notes : Encoding.UTF8.GetBytes(question + "\nAdded wording.\n");
        }
        ReleaseGateSource.Prepare(run.Service, repository, commit, path => path == "docs/releases/1.0.0/release-notes.md" ? dispatchedNotes : null);
        if (releaseRepository is not null)
            RepositoryClones.Register(run.Service.Session.Manifest.Estate, releaseRepository.Id, run.Clone);
        RecordWritten product = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("product", run.Estate.OperatorId, RunEstate.Json("""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
             "release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/widget"}}}}
            """))));
        bool reading = exposureAt != "none";
        if (exposureAt == "before-intent") OpenReadingRun();
        else if (exposureAt == "before-dispatch")
            run.Service.ReleaseBoundary = stage => { if (stage == "before-dispatch") OpenReadingRun(); };

        void OpenReadingRun()
        {
            RecordEnvelope assignment = run.Estate.Load().ById[run.Assignment];
            RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("operation", run.Estate.OperatorId, RunEstate.Json($$"""
                {"action":"agent-run","provider":"fixture","identity":"agent-run:legacy","intent":"A run from before exposure was recorded.",
                 "status":"not-started","evidence":[],"cap":{"wallMinutes":1},
                 "target":{"assignment":"{{run.Assignment}}","principal":"{{run.Estate.BuilderId}}","workspace":"Fixture workspace"}
                }
                """), $"assignment:{assignment.Id}:{assignment.ComputedHash}")));
        }

        var request = new ReleaseSubmitRequest(product.Id, "1.0.0", repository, run.Estate.OperatorId, Commit: commit, Expected: product.Hash)
            { ClientBuild = EstateService.Version };
        provider.OnDispatch = _ =>
        {
            Assert.False(reading, "A reading run must hold the release workflow before the provider is called.");
            RecordEnvelope intent = Assert.Single(run.Estate.Load().OfType("operation"), IsReleaseDispatch);
            Assert.Equal("pass", intent.Body.GetProperty("exposure").GetProperty("verdict").GetString());
        };

        ReleaseResponse response = run.Service.ReleaseSubmit(request);

        Assert.Equal(!reading, response.Ok);
        Assert.Equal(reading ? 0 : 1, provider.Calls);
        EstateModel model = run.Estate.Load();
        RecordEnvelope original = Assert.Single(model.OfType("operation"), operation => operation.Supersedes is null && IsReleaseDispatch(operation)
            && operation.Body.TryGetProperty("exposure", out JsonElement facts) && facts.GetProperty("verdict").ValueEquals(reading ? "stop" : "pass"));
        JsonElement exposure = original.Body.GetProperty("exposure");
        Assert.Equal(reading ? "stop" : "pass", exposure.GetProperty("verdict").GetString());
        Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => fact.GetProperty("kind").ValueEquals("sends"));
        if (releaseRepository is not null)
            Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => fact.GetProperty("name").ValueEquals("uncovered carried commits")
                && fact.GetProperty("source").GetString()!.Contains(commit, StringComparison.Ordinal));
        if (dispatchedNotes is not null)
        {
            string digest = ContentHash.Sha256(dispatchedNotes);
            Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact => fact.GetProperty("source").GetString()!.Contains(digest, StringComparison.Ordinal));
            Assert.Equal(exposureAt == "carried-notes", exposure.GetProperty("facts").EnumerateArray().Any(fact =>
                fact.GetProperty("kind").ValueEquals("reads") && fact.GetProperty("source").GetString()!.Contains(noteSource!.Reference.ToString(), StringComparison.Ordinal)));
        }
        if (reading)
        {
            RecordEnvelope stop = Assert.Single(model.Current("operator-request"), record => record.Subject == original.Reference);
            Assert.Equal(original.Reference, stop.Subject);
            Assert.Equal(original.Id, response.Operation?.Id);
            Assert.False(run.Service.ReleaseSubmit(request).Ok);
            Assert.Equal(0, provider.Calls);
            Assert.Single(run.Estate.Load().Current("operator-request"), record => record.Subject == original.Reference);
            if (exposureAt == "before-dispatch")
            {
                RecordEnvelope canceled = Assert.Single(model.Current("operation"), operation => IsReleaseDispatch(operation) && operation.Id != original.Id);
                Assert.Equal("canceled", EstateModel.BodyString(canceled, "status"));
                Assert.Equal("pass", canceled.Body.GetProperty("exposure").GetProperty("verdict").GetString());
            }
        }
        else
        {
            RecordEnvelope receipt = Assert.Single(model.Current("operation"), IsReleaseDispatch);
            Assert.True(JsonElement.DeepEquals(exposure, receipt.Body.GetProperty("exposure")));
        }
        Assert.Equal(0, run.Service.Validate().Errors);
    }

    private static bool IsReleaseDispatch(RecordEnvelope operation) => EstateModel.BodyString(operation, "action") == ReleaseFlow.DispatchAction;

    [Theory]
    [InlineData(null)]
    [InlineData("known-failure")]
    [InlineData("canceled")]
    public void AReconciledRetryAddsTheSameRevisionsAsAFirstSubmission(string? previous)
    {
        using var fixture = new ReleaseFixture(previous);
        int originalCount = fixture.Service.Session.Load().OfType("operation").Count();
        fixture.Provider.OnDispatch = _ =>
        {
            RecordEnvelope claim = Assert.Single(fixture.Service.Session.Load().Current("operation"));
            Assert.Equal(previous is null ? "not-started" : "uncertain", claim.Body.GetProperty("status").GetString());
            Assert.Equal(originalCount + 1, fixture.Service.Session.Load().OfType("operation").Count());
            Assert.Single(claim.Body.GetProperty("evidence").EnumerateArray(), item => item.TryGetProperty("hash", out var _));
        };

        ReleaseResponse result = fixture.Service.ReleaseSubmit(fixture.Request);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(1, fixture.Provider.Calls);
        Assert.Single(result.BasisEvidence!);
        Assert.Equal(originalCount + 2, fixture.Service.Session.Load().OfType("operation").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public async Task CancelledEmbeddedReleaseRetainsItsRuntimeUntilTheEffectFinishes()
    {
        using var fixture = new ReleaseFixture(null);
        using var finish = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Provider.OnDispatch = _ =>
        {
            entered.TrySetResult();
            Assert.True(finish.Wait(TestTiming.HangTimeout));
        };
        using var stop = new CancellationTokenSource();
        IEstateApi api = fixture.Service;
        Task<ReleaseResponse> request = api.ReleaseSubmitAsync(fixture.Request, stop.Token);
        try
        {
            await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            stop.Cancel();
            ClientCancelledException interrupted = await Assert.ThrowsAsync<ClientCancelledException>(() => request);
            Assert.True(interrupted.OutcomeUnknown);
            fixture.Service.Dispose(); // The client stopped waiting; the service's store must not disappear under the effect.
            await Assert.ThrowsAsync<ObjectDisposedException>(() => api.HealthAsync(TestContext.Current.CancellationToken));
            using var changed = new FileSignal(fixture.Estate.Root);
            finish.Set();
            await changed.UntilAsync(() => fixture.Estate.Load().Current("operation").Any(operation => operation.Body.GetProperty("status").GetString() == "dispatched"),
                "the dispatch receipt after client cancellation", TestContext.Current.CancellationToken);
            fixture.Reopen();
            ReleaseResponse retry = fixture.Service.ReleaseSubmit(fixture.Request);
            Assert.False(retry.Ok);
            Assert.Contains("observe and reconcile", retry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, fixture.Provider.Calls);
            Assert.True(interrupted.OutcomeUnknown);
        }
        finally { finish.Set(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("known-failure")]
    [InlineData("canceled")]
    public async Task AnOverlappingSubmissionDispatchesOnceAndDoesNotHoldTheServiceGate(string? previous)
    {
        using var fixture = new ReleaseFixture(previous);
        var entered = TestTiming.Signal();
        using var finish = new ManualResetEventSlim();
        fixture.Provider.OnDispatch = count =>
        {
            if (count == 1)
            {
                entered.TrySetResult();
                Assert.True(finish.Wait(TestTiming.HangTimeout));
            }
        };
        Task<ReleaseResponse> first = Task.Factory.StartNew(() => fixture.Service.ReleaseSubmit(fixture.Request),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            await Task.Run(() => fixture.Service.Health()).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            ReleaseResponse second = await Task.Run(() => fixture.Service.ReleaseSubmit(fixture.Request)).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.False(first.IsCompleted, "The first dispatch must still be held while the service answers.");
            Assert.Equal(1, fixture.Provider.Calls);
            Assert.False(second.Ok);
            Assert.Contains("observe and reconcile", second.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, fixture.Provider.Calls);
            ReleaseResponse cancel = fixture.Service.ReleaseObserve(new ReleaseObserveRequest("1.0.0", "Example/widget", fixture.Estate.OperatorId, Cancel: "No effect found."));
            Assert.False(cancel.Ok);
        }
        finally
        {
            finish.Set();
            await first.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        }

        Assert.True((await first).Ok, (await first).Message);
        Assert.Equal(1, fixture.Provider.Calls);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("known-failure", false)]
    [InlineData("canceled", false)]
    [InlineData(null, true)]
    public void ADispatchWithoutAStoredReceiptCannotDispatchAgainAfterReopening(string? previous, bool crash)
    {
        using var fixture = new ReleaseFixture(previous);
        if (crash)
        {
            fixture.Provider.OnDispatch = _ => throw new IOException("Simulated interruption after the external effect.");
            Assert.Throws<IOException>(() => fixture.Service.ReleaseSubmit(fixture.Request));
        }
        else
        {
            // The effect happened, but its invalid receipt cannot be recorded.
            fixture.Provider.InvalidReceipt = true;
            Assert.False(fixture.Service.ReleaseSubmit(fixture.Request).Ok);
        }

        Assert.Equal(1, fixture.Provider.Calls);
        fixture.Reopen();
        fixture.Provider.OnDispatch = null;
        fixture.Provider.InvalidReceipt = false;
        ReleaseResponse retried = fixture.Service.ReleaseSubmit(fixture.Request);
        Assert.Equal(1, fixture.Provider.Calls);
        Assert.False(retried.Ok);
        Assert.Equal("uncertain", retried.Status);
        Assert.Contains("observe and reconcile", retried.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, fixture.Provider.Calls);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void CancelingAnUnreceiptedOrdinaryDispatchCannotEnableARepeatAfterReopening()
    {
        using var fixture = new ReleaseFixture(null);
        fixture.Provider.OnDispatch = _ => throw new ProviderUncertainException("The provider effect occurred and the response was lost.");
        ReleaseResponse initial = fixture.Service.ReleaseSubmit(fixture.Request with { Reconciliation = null });
        Assert.Equal("uncertain", initial.Status);
        Assert.Null(initial.Run);
        Assert.Equal(1, fixture.Provider.Calls);

        fixture.Reopen();
        fixture.Provider.OnDispatch = null;
        var cancel = new ReleaseObserveRequest(fixture.Request.Version, fixture.Request.Repository, fixture.Request.By,
            Cancel: "No run receipt was available after reopening.", Product: fixture.Request.Product, Provider: fixture.Provider.Provider);
        _ = fixture.Service.ReleaseObserve(cancel);
        ReleaseResponse retried = fixture.Service.ReleaseSubmit(fixture.Request with { Reconciliation = "I believe the earlier attempt had no effect." });

        Assert.Equal(1, fixture.Provider.Calls);
        Assert.False(retried.Ok);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnUnreceiptedIntentCanBeObservedAndReconciledButIsNeverAssumedNotDispatched()
    {
        using var fixture = new ReleaseFixture("not-started");
        ReleaseResponse observed = fixture.Service.ReleaseObserve(new ReleaseObserveRequest("1.0.0", "Example/widget", fixture.Estate.OperatorId));
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("held", observed.Status);
        Assert.NotNull(observed.Operation);
        Assert.Equal(observed.Operation.Id, Assert.Single(fixture.Service.Session.Load().Current("operation")).Id);
        Assert.Equal("provider reconciliation", observed.Pending);
        Assert.Equal(0, fixture.Provider.Calls);
        ReleaseResponse canceled = fixture.Service.ReleaseObserve(new ReleaseObserveRequest("1.0.0", "Example/widget", fixture.Estate.OperatorId, Cancel: "The provider confirms no run or release exists."));
        Assert.False(canceled.Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Request).Ok);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Theory]
    [InlineData("known-failure")]
    [InlineData("canceled")]
    public void AReconciledRetryRecordsItsActualSettingsBeforeTheProviderRuns(string previous)
    {
        using var fixture = new ReleaseFixture(previous);
        fixture.Provider.OnDispatch = _ =>
        {
            RecordEnvelope claim = Assert.Single(fixture.Service.Session.Load().Current("operation"));
            Assert.Equal("uncertain", claim.Body.GetProperty("status").GetString());
            Assert.Equal("release-fix", claim.Body.GetProperty("target").GetProperty("ref").GetString());
            Assert.Equal("fixed-release.yml", claim.Body.GetProperty("target").GetProperty("workflow").GetString());
            Assert.Contains("release-fix", claim.Body.GetProperty("intent").GetString(), StringComparison.Ordinal);
        };

        ReleaseResponse result = fixture.Service.ReleaseSubmit(fixture.Request with { Ref = "release-fix", Workflow = "fixed-release.yml" });
        Assert.True(result.Ok, result.Message);
        Assert.Equal(1, fixture.Provider.Calls);
    }

    private sealed class ReleaseFixture : IDisposable
    {
        public TestEstate Estate { get; } = new(recordFormat: 2);
        public TestProvider Provider { get; } = new();
        public EstateService Service { get; private set; }
        public ReleaseSubmitRequest Request { get; }

        public ReleaseFixture(string? previous)
        {
            RecordEnvelope product = Estate.Add("product", Estate.OperatorId, """
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
                 "release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/widget"}}}}
                """);
            Request = new ReleaseSubmitRequest(product.Id, "1.0.0", "Example/widget", Estate.OperatorId, Reconciliation: "The previous attempt was confirmed to have no effect.");
            if (previous is not null)
            {
                JsonObject intent = ReleaseFlow.IntentBody(Provider.Provider, "Example/widget", new Dictionary<string, string> { ["repository"] = "Example/widget" }, "1.0.0", product.Id);
                RecordEnvelope original = Estate.Add("operation", Estate.OperatorId, intent.ToJsonString(), new RecordReference("product", product.Id, null));
                if (previous != "not-started")
                {
                    JsonObject body = previous == "canceled" ? ReleaseFlow.Canceled(original.Body, "No effect.") : ReleaseFlow.AfterRefusal(original.Body, "No effect.");
                    Estate.Add("operation", Estate.OperatorId, body.ToJsonString(), original.Subject, original.Id);
                }
            }

            Service = Open();
            if (previous is "known-failure" or "canceled")
            {
                using WorkingTreeLock.Hold held = Service.Session.HoldWriteLock();
                RecordEnvelope settled = Assert.Single(Service.Session.Load().Current("operation"));
                Assert.True(new ReleaseDispatchJournal(Service.Session).TakeOver(
                    EstateModel.BodyString(settled, "identity")!, null, settled));
            }
        }

        public void Reopen()
        {
            Service.Dispose();
            Service = Open();
        }

        private EstateService Open()
        {
            var service = EstateService.Open(Estate.Root);
            var registry = new ProviderRegistry();
            registry.Register(Provider);
            service.Providers = registry;
            return service;
        }

        public void Dispose()
        {
            Service.Dispose();
            Estate.Dispose();
        }
    }

    private sealed class TestProvider : IReleaseProvider
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public Action? BeforeHandoff { get; set; }
        public Action<int>? OnDispatch { get; set; }
        public bool InvalidReceipt { get; set; }
        public string Provider => "github-releases";
        public ProviderDescriptor Descriptor { get; } = new FakeReleaseProvider().Descriptor;

        public DispatchReceipt Dispatch(DispatchRequest request) => Dispatch(request, static () => { });

        public DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
        {
            BeforeHandoff?.Invoke();
            int count = Interlocked.Increment(ref calls);
            handedOff();
            OnDispatch?.Invoke(count);
            return new DispatchReceipt("1000", "https://example.invalid/runs/1000", "The workflow was dispatched.", InvalidReceipt ? "invalid" : RecordParser.FormatTimestamp(DateTimeOffset.UtcNow));
        }

        public RunObservation? ObserveRun(string destination, string runId) => null;
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) => null;
        public string ManualPublicationCommand(string destination, string tag) => "Publish manually.";
    }
}
