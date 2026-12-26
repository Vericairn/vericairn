// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.BookFixture;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

/// <summary>OPS-24 (0.9.4): Workbench offers the same reviewed list as vericairn operator act --ready, and signs only what the operator chose.</summary>
[Collection("workbench")]
public class OperatorActSurfaceTests(HeadlessFixture fixture)
{
    [Fact]
    public void TheAskShowsItsPinnedEvidenceAlongsideTheQuestion()
    {
        const string question = "Which findings need review?";
        const string final = "The final finding from the pinned observation.";
        string actor = Ulid.NewUlid().Value;
        string ask = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        var item = new OperatorActItem("answer:" + ask, "answer", actor, question, "Answers the ask", "decision", "ask",
            new(ask, hash), [], false, false, question, "Review the observation.", hash)
        { SubjectEvidence = ["The first finding.", final] };

        string label = new OperatorActRow(item, () => { }).Label;

        Assert.Contains(question, label, StringComparison.Ordinal);
        Assert.Contains(final, label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARepositoryPublicationNamesItsSeparateCloseCommandWithoutAnActChoice()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope publication = estate.AddRepositoryPublicationRequest();
        using var runtime = new ServiceConnection(estate.Root);
        var shell = new ShellViewModel(_ => new PushReviewConnection(runtime, runtime.Api!), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-publication-prefs"))) { ActingOverride = estate.OperatorId };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            CancellationToken token = TestContext.Current.CancellationToken;
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: token));
            OperatorActDocument act = Assert.IsType<OperatorActDocument>(await fixture.UiAsync(() => shell.OpenOperatorActAsync(token)));
            Assert.Empty(act.Rows);
            Assert.False(act.CanSign);
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                SelectableTextBlock guidance = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    control => AutomationProperties.GetName(control) == "Repository publication guidance");
                Assert.True(guidance.IsEffectivelyVisible);
                Assert.Contains($"operator done {publication.Id}", guidance.Text, StringComparison.Ordinal);
            });
            Assert.Empty(estate.Load().OfType("operator-request-close"));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Fact]
    public void AHoldWithAPendingRequestIdentifiesTheOperationWithoutAnOpenButton()
    {
        string operation = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        const string guidance = "Retry the original preparation to repair the request.";
        var row = new OperatorEffectStopRow(new("operation:" + operation, OperatorHeldItem.EffectStop, null, "Held effect", "operation",
            new(operation, hash), OperatorHeldItem.EffectUnavailable, "The operator request is pending.", guidance, []));

        Assert.Contains($"Operation {operation} at {hash}", row.Label, StringComparison.Ordinal);
        Assert.Contains(guidance, row.Label, StringComparison.Ordinal);
        Assert.False(row.CanOpen);
    }

    [Fact]
    public async Task ReadyItemErrorsLeaveVerifiedHeldEffectsVisibleWithRepairGuidance()
    {
        string by = Ulid.NewUlid().Value;
        string request = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        const string guidance = "Resolve the estate's record errors and refresh the held items.";
        var listing = new OperatorActListResponse(by, [], new("rejected", "The estate has record errors.", []))
        {
            Held = [new("request:" + request, OperatorHeldItem.EffectStop, null, "Held effect", "operator-request",
                new(request, hash), OperatorHeldItem.EffectUnavailable, "The effect remains held.", guidance, []) { NextStepKind = "guidance" }],
        };
        using var handler = new PreviewReadHandler(listing);
        using var client = new VericairnClient(new HttpClient(handler, disposeHandler: false) { BaseAddress = new("http://fixture.invalid/") });
        var act = new OperatorActDocument(() => client, () => by, _ => null);

        await act.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Contains("The estate has record errors.", act.Note, StringComparison.Ordinal);
        OperatorEffectStopRow held = Assert.Single(act.EffectStops);
        Assert.Contains(request, held.Label, StringComparison.Ordinal);
        Assert.Contains(guidance, held.Label, StringComparison.Ordinal);
        Assert.False(held.CanOpen);
        Assert.Empty(act.Rows);
        Assert.False(act.CanSign);
        Assert.Equal(0, handler.PreviewReads);
    }

    [Fact]
    public async Task AChangedSigningDeviceOrFailedRefreshRetainsTheReasonAndRetiresHeldCommands()
    {
        string by = Ulid.NewUlid().Value;
        string device = Ulid.NewUlid().Value;
        var listing = new PushReviewApi { Available = true }.Listing(by);
        using var handler = new PreviewReadHandler(listing);
        using var client = new VericairnClient(new HttpClient(handler, disposeHandler: false) { BaseAddress = new("http://fixture.invalid/") });
        bool connected = true;
        var act = new OperatorActDocument(() => connected ? client : null, () => by, _ => null, () => device);
        CancellationToken token = TestContext.Current.CancellationToken;
        await act.RefreshAsync(token);

        string reason = Assert.Single(act.EffectStops).Item.Reason;
        AssertFresh();
        device = Ulid.NewUlid().Value;
        act.RefreshEffectPreviewAccess();
        AssertStale();
        await act.RefreshAsync(token);
        AssertFresh();

        connected = false;
        await act.RefreshAsync(token);
        AssertStale();
        Assert.Contains("runtime did not answer", act.Note, StringComparison.Ordinal);
        connected = true;
        act.RefreshEffectPreviewAccess();
        AssertStale();
        await act.RefreshAsync(token);
        AssertFresh();

        void AssertFresh()
        {
            string label = Assert.Single(act.EffectStops).Label;
            Assert.Contains(reason, label, StringComparison.Ordinal);
            Assert.Contains("--cancel", label, StringComparison.Ordinal);
            Assert.Contains("--review-request", label, StringComparison.Ordinal);
        }

        void AssertStale()
        {
            OperatorEffectStopRow row = Assert.Single(act.EffectStops);
            Assert.Contains(reason, row.Label, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", row.Label, StringComparison.Ordinal);
            Assert.DoesNotContain("--review-request", row.Label, StringComparison.Ordinal);
            Assert.False(row.CanOpen);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableSignedHoldRemainsVisibleWithReconciliationGuidance(bool requestPending)
    {
        using var estate = new TestEstate(3);
        estate.AdmitFileSigner();
        using var runtime = new ServiceConnection(estate.Root);
        EstateService service = runtime.Service!;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var pack = new BookEffectReview();
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        if (requestPending)
            service.BeforeValidatingRecords = records =>
            {
                if (records.Any(record => record.Envelope.Type == "operator-request"))
                    throw new IOException("The request write was interrupted.");
            };

        RecordEnvelope operation;
        try
        {
            operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action,
                new(estate.Estate.Reference, "The first manuscript.")).Operation);
        }
        finally { service.BeforeValidatingRecords = null; }
        Assert.Equal(requestPending ? 0 : 1, service.Session.Load().OfType("operator-request").Count());
        ExposureStopFixture.ImportDuplicate(estate, operation);

        var act = new OperatorActDocument(() => runtime.Api, () => estate.OperatorId, _ => null);

        await act.RefreshAsync(TestContext.Current.CancellationToken);

        OperatorEffectStopRow held = Assert.Single(act.EffectStops);
        Assert.Equal(new OperatorClosePin(operation.Id, operation.ComputedHash), held.Item.Subject);
        Assert.Contains("holds manuscript is present", held.Label, StringComparison.Ordinal);
        Assert.Contains("Reconcile", held.Label, StringComparison.Ordinal);
        Assert.Null(held.Item.CompleteReviewCommand);
        Assert.False(held.CanOpen);
        Assert.Empty(act.Rows);
        Assert.False(act.CanSign);
        Assert.Equal(0, pack.Reads);
    }

    [Fact]
    public async Task ContestedRuntimeSuccessorsRemainVisibleWithoutAnExactReviewOrReadyItems()
    {
        using var estate = new TestEstate(3);
        StoreSigner signer = estate.AdmitFileSigner();
        using var runtime = new ServiceConnection(estate.Root);
        EstateService service = runtime.Service!;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var pack = new BookEffectReview { Disposition = new("Paperback edition", null, null, "The paperback stays held.", PreviewWhileHeld: true) };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action,
            new(estate.Estate.Reference, "The first manuscript.")).Operation);
        estate.SetClock(operation.AtTime.AddSeconds(1));
        ExposureStopFixture.ImportCancellation(estate, operation, signer);
        ExposureStopFixture.ImportCancellation(estate, operation, signer);
        var act = new OperatorActDocument(() => runtime.Api, () => estate.OperatorId, _ => null);

        await act.RefreshAsync(TestContext.Current.CancellationToken);

        OperatorEffectStopRow held = Assert.Single(act.EffectStops);
        Assert.Contains(operation.ComputedHash, held.Label, StringComparison.Ordinal);
        Assert.Contains("lineage", held.Label, StringComparison.Ordinal);
        Assert.False(held.CanOpen);
        Assert.Empty(act.Rows);
        Assert.False(act.CanSign);
        Assert.Equal(0, pack.Reads);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public async Task TheHeldPushCardOpensOnlyItsVerifiedRenderingAsARead(bool available, bool localPreviewAvailable, bool matchesHash)
    {
        string root = Seed.Temp("wb-held-push");
        string person = Seed.Init(root);
        using var runtime = new ServiceConnection(root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, PushReviewApi>();
        var proxy = (PushReviewApi)api;
        proxy.Target = runtime.Api!;
        proxy.Available = available;
        proxy.LocalPreviewAvailable = localPreviewAvailable;
        proxy.MatchesHash = matchesHash;
        var shell = new ShellViewModel(_ => new PushReviewConnection(runtime, api), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-held-push-prefs"))) { ActingOverride = person };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            OperatorActDocument act = Assert.IsType<OperatorActDocument>(await fixture.UiAsync(() => shell.OpenOperatorActAsync(TestContext.Current.CancellationToken)));
            OperatorEffectStopRow held = Assert.Single(act.EffectStops);
            Assert.Empty(act.Rows);
            Assert.False(act.CanSign);
            Assert.Equal(0, proxy.PreviewReads);
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                var button = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(),
                    item => Equals(item.Content, "Open exact effect review"));
                Assert.Equal(localPreviewAvailable, button.IsEffectivelyVisible);
                Assert.Contains(held.Item.Clears, held.Label, StringComparison.Ordinal);
                Assert.DoesNotContain("operator done", held.Label, StringComparison.Ordinal);
                Assert.DoesNotContain("--resume", held.Label, StringComparison.Ordinal);
            });

            if (!localPreviewAvailable)
            {
                Assert.Contains(available ? "exceeds Workbench's preview limit" : "missing from custody", held.Label, StringComparison.Ordinal);
                Assert.Contains("--cancel <reason>", held.Label, StringComparison.Ordinal);
                if (available)
                    Assert.Contains("--review-request " + held.Item.Subject.Id, held.Label, StringComparison.Ordinal);
                else
                    Assert.DoesNotContain("--review-request", held.Label, StringComparison.Ordinal);
                Assert.Null(await fixture.UiAsync(() => shell.OpenHeldEffectAsync(held, TestContext.Current.CancellationToken)));
                Assert.Equal(0, proxy.PreviewReads);
                return;
            }

            TextDocument review = Assert.IsType<TextDocument>(
                await fixture.UiAsync(() => shell.OpenHeldEffectAsync(held, TestContext.Current.CancellationToken)));
            Assert.Same(review, shell.SelectedDocument);
            Assert.Equal(1, proxy.PreviewReads);
            if (matchesHash)
            {
                Assert.Contains("Exact outgoing lines", review.Text, StringComparison.Ordinal);
                Assert.Contains("Review snapshot", review.Text, StringComparison.Ordinal);
                Assert.DoesNotContain(held.Item.Clears, review.Text, StringComparison.Ordinal);
                proxy.Available = proxy.LocalPreviewAvailable = false;
                await fixture.UiAsync(() => shell.RefreshOperatorActAsync(act, TestContext.Current.CancellationToken));
                Assert.Contains("missing from custody", Assert.Single(act.EffectStops).Label, StringComparison.Ordinal);
                Assert.Contains("Review snapshot", review.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("--cancel", review.Text, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("complete rendering is unavailable", review.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("Exact outgoing lines", review.Text, StringComparison.Ordinal);
            }
            Assert.Empty(runtime.Api!.Records("operator-request-close"));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewRequiresTheDesktopConnectionAndItsAdmittedSigner(bool paired)
    {
        string root = Seed.Temp("wb-held-preview");
        string person = Seed.Init(root);
        using var runtime = new ServiceConnection(root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, PushReviewApi>();
        var proxy = (PushReviewApi)api;
        proxy.Target = runtime.Api!;
        proxy.Available = proxy.LocalPreviewAvailable = true;
        proxy.Hold = OperatorHeldItem.EffectReview;
        var target = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", "estate", "Example Estate",
            "pin", Ulid.NewUlid().Value, "key", person, "Operator", ["local-network"], "");
        RuntimeConnections store = PairedEstatePathTests.Keep(target);
        using var service = new PushReviewConnection(runtime, api);
        using var handler = new PreviewReadHandler(proxy.Listing(person));
        using var client = new VericairnClient(new HttpClient(handler, disposeHandler: false) { BaseAddress = new("http://fixture.invalid/") });
        using var shell = new ShellViewModel(_ => service, new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-held-preview-prefs")), new ReleaseUpdates(new RecordedReleaseSource(null)), store,
            connection => new PairedEstateConnection(connection, (value, _) => Task.FromResult(PairedEstatePathTests.Observation(value)), _ => api))
            { ActingOverride = person };

        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell);
            window.Show();
            try
            {
                if (paired)
                    await shell.OpenPairedEstateAsync(target.Id, TestContext.Current.CancellationToken);
                else
                {
                    await shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken);
                    shell.SelectedRegion = shell.Regions.First(region => region.Name == "Work");
                    await shell.PendingOperation;
                    Assert.Null(shell.SelectedActing);
                    service.Api = client;
                }
                OperatorActDocument act = Assert.IsType<OperatorActDocument>(await shell.OpenOperatorActAsync(TestContext.Current.CancellationToken));
                OperatorEffectStopRow held = Assert.Single(act.EffectStops);
                window.UpdateLayout();
                var button = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(),
                    item => Equals(item.Content, "Open exact effect review"));
                Assert.False(button.IsEffectivelyVisible);
                Assert.Contains(paired ? "On the runtime's desktop" : "Select the addressed operator's admitted device", held.Label, StringComparison.Ordinal);
                Assert.Null(await shell.OpenHeldEffectAsync(held, TestContext.Current.CancellationToken));
                Assert.Equal(0, proxy.PreviewReads);
                Assert.Equal(0, handler.PreviewReads);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task RefreshShowsTheRuntimesUnfinishedOperatorActionThenClearsIt()
    {
        string root = Seed.Temp("wb-unfinished-action");
        string person = Seed.Init(root);
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-unfinished-action-prefs"))) { ActingOverride = person };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            EstateService runtime = Assert.IsType<EstateService>(shell.Api);
            string id = Ulid.NewUlid().Value;
            const string active = "operator-record:active";
            const string identity = "operator-record:prepared-test";
            string hash = "sha256:" + new string('a', 64);
            // Seed the local checkpoint of an action stopped before the runtime published its record.
            runtime.Session.Live.SetMeta(identity, JsonSerializer.Serialize(new
            {
                id, hash, at = "2026-12-13T00:00:00Z", type = "decision", by = person,
                product = id, productHash = hash, repositoryHash = hash, branch = "operator/" + id,
                basis = new { branch = "main", head = new string('a', 40) },
            }));
            runtime.Session.Live.SetMeta(active, identity);
            OperatorUnfinishedAction unfinished = Assert.IsType<OperatorUnfinishedAction>(runtime.OperatorUnfinished().Action);

            OperatorActDocument page = Assert.IsType<OperatorActDocument>(await fixture.UiAsync(() => shell.OpenOperatorActAsync(TestContext.Current.CancellationToken)));
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                SelectableTextBlock status = Status();
                Assert.True(status.IsEffectivelyVisible);
                Assert.Contains(unfinished.Summary, status.Text, StringComparison.Ordinal);
                Assert.Contains(unfinished.NextStep, status.Text, StringComparison.Ordinal);
            });

            runtime.Session.Live.SetMeta(active, string.Empty);
            await fixture.UiAsync(() => shell.RefreshOperatorActAsync(page, TestContext.Current.CancellationToken));
            await fixture.Ui(() => Assert.False(Status().IsEffectivelyVisible));
        }
        finally
        {
            await fixture.Ui(window.Close);
        }

        SelectableTextBlock Status() => Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<SelectableTextBlock>(),
            t => AutomationProperties.GetName(t) == "Unfinished operator action status");
    }

    // FIX-273: a record that could not merge is refused before it becomes an action, so the page has no unfinished one to show. Before, the
    // same record was signed first and stayed unfinished.
    [Fact]
    public async Task ARecordRefusedBeforeItsSignatureLeavesNoUnfinishedActionOnThePage()
    {
        string root = Seed.Temp("wb-refused-action");
        string person = Seed.Init(root);
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-refused-action-prefs"))) { ActingOverride = person };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            EstateService runtime = Assert.IsType<EstateService>(shell.Api);
            string device = Written(runtime.DeviceCreate(new(person, "Operator device", "file")));
            Written(runtime.DeviceAdmit(new(device, person, "Admit the operator's own device.")));
            string repository = Written(runtime.NewRecord(new("resource", person, Json("""
                {"kind":"repository","name":"Widget","role":"Estate","location":{"github":"Example/widget"},"visibility":"private"}
                """))));
            string product = Written(runtime.NewRecord(new("product", person, Json($$"""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
                 "changes":{"repositories":[{"key":"estate","role":"estate","provider":"stopped-host","repository":"{{repository}}","target":"main","requiredChecks":["check"]}]} }
                """))));
            RepositoryClones.Register(runtime.Session.Manifest.Estate, repository, root);
            var host = new StoppedHost();
            runtime.Providers = new() { RecordCommitAdapter = host, PushAdapter = host, SecretScanner = host };
            runtime.Providers.Register(host);
            SoftwareEffectReviews.Register(runtime.Providers);

            OperatorRecordResponse refused = runtime.OperatorRecord(new("ask", person, Json($$"""
                {"to":"{{person}}","question":"Proceed?","recommendation":"Review.","consequence":"Work waits.","state":"open"}
                """), WaitSeconds: 0), TestContext.Current.CancellationToken);

            Assert.Equal("refused", refused.Status);
            Assert.Equal("Nothing was signed. The settings of this repository allow no merge yet. They lack the commit status vericairn/checked-push.", refused.Message);
            Assert.StartsWith($"1. Run vericairn records show {product} and keep only its body value. ", refused.NextStep, StringComparison.Ordinal);
            Assert.Contains($"\n2. Pipe that JSON into vericairn records new product --supersedes {product} --by {person} --body -\n3. ", refused.NextStep, StringComparison.Ordinal);
            await fixture.UiAsync(() => shell.OpenOperatorActAsync(TestContext.Current.CancellationToken));
            await fixture.Ui(() => Assert.False(Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<SelectableTextBlock>(),
                t => AutomationProperties.GetName(t) == "Unfinished operator action status").IsEffectivelyVisible));
        }
        finally
        {
            await fixture.Ui(window.Close);
        }

        static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
        static string Written(WriteOutcome outcome)
        {
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            return outcome.Written!.Id;
        }
    }

    /// <summary>A host and clone stand-in whose branch step stops. Nothing here reaches a repository or a network.</summary>
    private sealed class StoppedHost : IRecordCommitAdapter, IPushAdapter, ISecretScanner, IPullRequestProvider
    {
        private static ProviderRefusedException Stop() => new("The stand-in stops here.");
        public string Provider => "stopped-host";
        public ProviderDescriptor Descriptor { get; } = new("stopped-host", IPullRequestProvider.Contract, "implemented", ["open"], ["A stand-in."], Locations: ["github"]);
        public RecordCommitBasis Prepare(string directory) => new("main", new string('a', 40));
        public void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files) => throw Stop();
        public string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts) => throw Stop();
        public void Check(string directory, string branch, string head, IReadOnlySet<string> receipts) { }
        public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files) => throw Stop();
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) => throw Stop();
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) => throw Stop();
        public string? Observe(string directory, string remote, string branch) => throw Stop();
        public SecretScan Scan(string directory, PushPlan plan) => throw Stop();
        public string PushRemote(string destination) => "https://host.invalid/" + destination;
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => throw Stop();
        public PullRequestObservation? Observe(string destination, string numberOrBranch) => throw Stop();
        public ChangeReceipt Merge(string destination, string number, string head) => throw Stop();
        public TargetObservation ObserveTarget(string destination, string branch, string commit) => throw Stop();
    }

    [Fact]
    public async Task TheReviewedListSignsTheChosenItemsAndLeavesTheRestWaiting()
    {
        using var estate = new TestEstate(3);
        string person = estate.OperatorId;
        StoreSigner signer = estate.AdmitFileSigner();
        const string question = "How should the target findings be resolved?";
        const string recommendation = "Review the target history.";
        const string finding = "A target commit has no recorded checked merge.";
        RecordEnvelope audit = estate.Add("operation", person, JsonSerializer.Serialize(new
        {
            provider = "fixture", action = "inspect-items", identity = "fixture:target-audit", intent = "Inspect the target.",
            status = "not-started", target = new { showEvidenceInAsk = "true" }, evidence = new[] { new { summary = finding } },
        }));
        RecordEnvelope first = Ask(estate, question, recommendation, audit.Reference);
        RecordEnvelope second = Ask(estate, "Wait on it?", "Wait.");
        RecordEnvelope work = estate.Add("work-order", person,
            """{"key":"PUBLISH","kind":"ordinary","title":"Publish the book","intent":"Publish the book.","scope":["publication"],"exitQuestion":"Published?","inputs":[],"deliverables":["result"]}""");
        const string draft = "Exact draft.";
        var publicationBody = new
        {
            to = person, askedBy = estate.BuilderId, action = "Publish the book.", why = "Make it available.",
            recommendation = "Publish this edition.", consequence = "The work waits.", kind = "publication",
            destination = "Book catalog\nDigital editions",
            content = new[] { new { kind = "text", text = draft, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(draft)) } },
        };
        RecordEnvelope publication = estate.Add("operator-request", estate.BuilderId, JsonSerializer.Serialize(publicationBody), work.Reference);
        using var runtime = new ServiceConnection(estate.Root);
        EstateService service = runtime.Service!;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        using var shell = new ShellViewModel(_ => runtime, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-operator-act-prefs")))
        { ActingOverride = person };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: TestContext.Current.CancellationToken));
            OperatorActDocument page = Assert.IsType<OperatorActDocument>(await fixture.UiAsync(() => shell.OpenOperatorActAsync(TestContext.Current.CancellationToken)));
            Assert.Same(page, shell.SelectedDocument);
            Assert.Equal(person, page.By);
            Assert.Equal(["answer:" + first.Id, "answer:" + second.Id, "request:" + publication.Id], page.Rows.Select(r => r.Item.Id));
            OperatorActRow answer = page.Rows[0];
            Assert.Equal(["sign", "wait"], answer.Choices);
            Assert.Contains(question, answer.Label, StringComparison.Ordinal);
            Assert.Contains($"Subject: ask {first.Id} at {first.ComputedHash}", answer.Label, StringComparison.Ordinal);
            Assert.Contains($"Recommendation {OperatorAnswers.RecommendationHash(first)}: {recommendation}", answer.Label,
                StringComparison.Ordinal);
            Assert.Contains("Pinned evidence: " + finding, answer.Label, StringComparison.Ordinal);

            OperatorActRow request = page.Rows[2];
            Assert.Contains($"Subject: operator-request {publication.Id} at {publication.ComputedHash}", request.Label, StringComparison.Ordinal);
            Assert.Contains("operator act --link", request.Label, StringComparison.Ordinal);
            Assert.Contains(@"Intended destination: Book catalog\nDigital editions", request.Label, StringComparison.Ordinal);
            Assert.Equal(["wait", "dismiss"], request.Choices);
            Assert.Equal("wait", request.Choice);
            Assert.False(page.CanSign);
            await fixture.Ui(() =>
            {
                request.Choice = "sign";
                Assert.Equal("wait", request.Choice);
                page.Rows[1].Choice = "wait";
                Assert.Contains("signs 1 and dismisses 0 of 3 ready items", page.Review, StringComparison.Ordinal);
                page.Reviewed = true;
                Assert.True(page.CanSign);
            });

            RecordEnvelope revised = estate.Add("operator-request", estate.BuilderId,
                JsonSerializer.Serialize(publicationBody with { why = "The publication request now has a different reason." }),
                publication.Subject, publication.Id);
            await fixture.UiAsync(() => shell.SignOperatorActAsync(page, TestContext.Current.CancellationToken));
            Assert.StartsWith("conflict:", page.Note, StringComparison.Ordinal);
            Assert.Contains("nothing was written", page.Note, StringComparison.Ordinal);
            Assert.Empty(estate.Load().Current("decision"));
            Assert.Empty(estate.Load().Current("operator-request-close"));
            Assert.False(page.Reviewed);
            Assert.Equal(revised.ComputedHash, page.Rows[2].Item.Subject.Hash);
            Assert.Equal("wait", page.Rows[2].Choice);

            await fixture.Ui(() =>
            {
                page.Rows[1].Choice = "wait";
                page.Reviewed = true;
                Assert.True(page.CanSign);
            });
            await fixture.UiAsync(() => shell.SignOperatorActAsync(page, TestContext.Current.CancellationToken));

            Assert.True(page.Note.StartsWith("Act ", StringComparison.Ordinal), page.Note);
            EstateModel after = estate.Load();
            RecordEnvelope decision = Assert.Single(after.Current("decision"));
            Assert.Equal(first.Id, OperatorAnswers.Of(decision)!.Ask);
            Assert.Equal(signer.DeviceId, Assert.Single(decision.Signatures).Device);
            Assert.Empty(after.Current("operator-request-close"));
            Assert.Equal(["answer:" + second.Id, "request:" + revised.Id], page.Rows.Select(r => r.Item.Id));
            Assert.False(page.Reviewed);
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    public void AnAcceptanceStartsWaitingUntilTheOperatorSelectsItAndShowsItsReviews()
    {
        var review = new OperatorActReview("01M7ZZZZZZZZZZZZZZZZZZZZZ1", "sha256:" + new string('b', 64), "01M7ZZZZZZZZZZZZZZZZZZZZZ2", "pass", "independent-agent", "sha256:" + new string('a', 64));
        var acceptance = new OperatorActItem("close:STEP-1", "close", "op", "STEP-1 result", "an acceptance", "acceptance", "result",
            new("01M7ZZZZZZZZZZZZZZZZZZZZZ3", "sha256:" + new string('a', 64)), [new(review.Id, review.Hash)], false, false, Reviews: [review]);
        var answer = acceptance with { Id = "answer:x", Kind = "answer", RecordType = "decision", Reviews = null };
        var row = new OperatorActRow(acceptance, () => { });

        Assert.Equal("wait", row.Choice);
        Assert.Equal("sign", new OperatorActRow(answer, () => { }).Choice);
        Assert.Contains($"Review {review.Id} at {review.Hash} by {review.By}: pass, independent-agent, of {review.SubjectHash}", row.Label, StringComparison.Ordinal);
        row.Choice = "sign";
        Assert.Equal("sign", row.Choice);
    }

    [Fact]
    public void APublicationRequestWaitsForItsObservedLinkAndCanBeDismissed()
    {
        const string guidance = "Supply the observed link in operator act on the command line.";
        var action = new OperatorActItem("request:x", "request", "op", "Publish the book", guidance, "operator-request-close", "operator-request",
            new("x", "sha256:" + new string('a', 64)), [], false, true);
        var row = new OperatorActRow(action with { PublicationDestination = "Book catalog\nDigital editions" }, () => { });

        Assert.Equal("sign", new OperatorActRow(action, () => { }).Choice);
        Assert.Contains(guidance, row.Label, StringComparison.Ordinal);
        Assert.Contains(@"Intended destination: Book catalog\nDigital editions", row.Label, StringComparison.Ordinal);
        Assert.Equal(["wait", "dismiss"], row.Choices);
        Assert.Equal("wait", row.Choice);
        row.Choice = "sign";
        Assert.Equal("wait", row.Choice);
        row.Choice = "dismiss";
        Assert.Equal("dismiss", row.Choice);
    }

    private static RecordEnvelope Ask(TestEstate estate, string question, string recommendation, RecordReference? subject = null) =>
        estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId, question, recommendation, consequence = "The work waits.", state = "open",
        }), subject);

    private sealed class PushReviewConnection(IEstateConnection runtime, IEstateApi api) : IEstateConnection
    {
        public string Root => runtime.Root;
        public IEstateApi Api { get; set; } = api;
        public string Mode => runtime.Mode;
        public string Where => runtime.Where;
        public void Refresh() => runtime.Refresh();
        public void Dispose() { }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852", Justification = "DispatchProxy generates a subclass at runtime.")]
    public class PushReviewApi : FirstLaunchTests.ApiMeter
    {
        private readonly OperatorClosePin request = new(Ulid.NewUlid().Value, "sha256:" + new string('a', 64));
        public int PreviewReads { get; private set; }
        public bool Available { get; set; }
        public bool LocalPreviewAvailable { get; set; }
        public bool MatchesHash { get; set; }
        public string Hold { get; set; } = OperatorHeldItem.EffectUnavailable;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name is not (nameof(IEstateApi.OperatorActItemsAsync) or nameof(IEstateApi.OperatorHeldReviewAsync)))
                return base.Invoke(targetMethod, args);
            string by = Assert.IsType<string>(args![0]);
            if (targetMethod.Name == nameof(IEstateApi.OperatorActItemsAsync))
                return Task.FromResult(Listing(by));

            Assert.Equal(request.Id, Assert.IsType<string>(args[1]));
            PreviewReads++;
            JsonElement rendered = JsonSerializer.SerializeToElement(new { files = new[] { new { text = "Exact outgoing lines" } } });
            string hash = MatchesHash ? ContentHash.Sha256(CutRenderingJson.SerializeUtf8(rendered)) : request.Hash;
            return Task.FromResult(new OperatorActListResponse(by, [])
            {
                ExactReview = new(request, new(Ulid.NewUlid().Value, request.Hash), hash, rendered),
            });
        }

        internal OperatorActListResponse Listing(string by) => new(by, [])
        {
            Held = [new("request:" + request.Id, OperatorHeldItem.EffectStop, null, "Push to Example/widget (work/topic)", "operator-request",
                request, Hold,
                Available
                    ? LocalPreviewAvailable ? "The exact rendering is available. The push stays held." : "The rendering exceeds Workbench's preview limit."
                    : "Exact review unavailable. Material is missing from custody.",
                "vericairn changes observe --cancel <reason>", [])
                {
                    LocalPreviewAvailable = LocalPreviewAvailable,
                    NextStepKind = "command",
                    CompleteReviewCommand = Available && !LocalPreviewAvailable
                        ? $"vericairn operator act --review-request {request.Id} --device <device-id> --by {by}" : null,
                }],
        };
    }

    private sealed class PreviewReadHandler(OperatorActListResponse listing) : HttpMessageHandler
    {
        public int PreviewReads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            if (uri.Query.Contains("reviewRequest=", StringComparison.Ordinal)) PreviewReads++;
            object answer = uri.AbsolutePath switch
            {
                "/v1/operator/act" => listing,
                "/v1/operator/unfinished" => new OperatorUnfinishedResponse(null),
                _ => throw new InvalidOperationException("Unexpected call to " + uri.AbsolutePath),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(answer, options: ProtocolJson.Options) });
        }
    }
}
