// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Vericairn.Daemon;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class ReleaseRecoveryWorkspaceTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task SignedRecoveryPreviewRefusesAProcessOtherThanTheLaunch()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var estate = new TestEstate(3);
        var signer = estate.AdmitFileSigner();
        using var runtime = new ServiceConnection(estate.Root);
        using var connection = new ReleaseNavigationConnection(runtime, runtime.Api!);
        using var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Path.Combine(estate.Root, "preferences")))
        {
            ActingOverride = estate.OperatorId,
        };
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, cancellationToken: token));
        Assert.Equal(signer.DeviceId, shell.SelectedActing?.Id);
        TestPrerequisites.RequireLocalIpc();

        string kind = OperatingSystem.IsWindows() ? "pipe" : "unix";
        Guid instance = Guid.NewGuid();
        string address = DaemonLaunchReceipt.LaunchAddress(kind, DaemonHost.DefaultEndpoint(estate.Root), instance)!;
        // Use a test-owned process as the expected launch and a responder in this process as the different peer.
        using Process launched = LaunchPeerTests.StartIdleChild();
        try
        {
            using DaemonLaunchProcess launch = DaemonLaunchProcess.Capture(launched, instance, kind == "unix" ? address : null);
            var endpoint = new DaemonEndpoint(kind, address, launched.Id, "now", estate.Estate.Id, ApiVersion.Current);
            using VericairnClient client = VericairnClient.ForLaunch(endpoint, launch);
            string stop = Ulid.NewUlid().Value;
            var recovery = new ReleaseRecovery(stop, Ulid.NewUlid().Value, "verified-non-dispatch", "review");
            const string identity = "fixture:destination:v0.9.7";
            var page = new ReleaseWorkspace([], [])
            {
                Selected = new(identity, "0.9.7", "destination", stop, "not-started", null, null, null,
                    "intent recorded", "held", "none", "no candidate recorded", "fixture", "product")
                {
                    ExposureStop = new("Held release", "The original release holds.") { Recovery = recovery },
                },
                CanDispatchHere = true,
            };
            byte[] response = JsonSerializer.SerializeToUtf8Bytes(new ReleaseResponse(identity, "not-started", "Exact review.", true)
            {
                Recovery = recovery with { Rendering = JsonSerializer.SerializeToElement(new { workflow = "fixture.yml" }) },
            }, ProtocolJson.Options);
            byte[]? Respond(string path) => path == "/v1/releases/recover" ? response : null;
            using LocalResponder peer = kind == "pipe" ? LocalResponder.OnPipe(address, Respond) : LocalResponder.AtSocket(address, Respond);

            await fixture.UiAsync(async () =>
            {
                connection.Api = client;

                await shell.PreviewReleaseRecoveryAsync(page, token);
            });

            Assert.True(await peer.SettledAsync(1, TestTiming.HangTimeout, token), "The fixture peer never saw the connection.");
            Assert.Empty(peer.Requests);
            Assert.Equal("unavailable", shell.LastFailure?.Code);
            Assert.Empty(page.RecoveryPreview);
        }
        finally
        {
            try
            {
                if (kind == "unix") File.Delete(address);
            }
            finally { LaunchPeerTests.Stop(launched); }
        }
    }

    [Fact]
    public async Task EnterOnAHeldDestinationKeepsItsProductAndOperationWhenAnotherProductHasACandidate()
    {
        const string version = "0.9.7";
        const string provider = "fixture-release";
        const string candidateDestination = "example/candidate";
        const string heldDestination = "example/held";
        string candidateProduct = Ulid.NewUlid().Value;
        string heldProduct = Ulid.NewUlid().Value;
        string candidateId = Ulid.NewUlid().Value;
        string candidateOperation = Ulid.NewUlid().Value;
        string hold = Ulid.NewUlid().Value;
        string request = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        string commit = new string('b', 40);
        string heldIdentity = $"{provider}:{heldDestination}:v{version}";
        string root = Seed.Temp("wb-release-exact-selection");
        string operatorId = Seed.Init(root);
        using var runtime = new ServiceConnection(root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, ReleaseNavigationApi>();
        var transport = (ReleaseNavigationApi)api;
        transport.Target = runtime.Api!;
        transport.Candidate = new("fixture", candidateId, "release", hash, true, JsonSerializer.SerializeToElement(new
        {
            subject = new { type = "product", id = candidateProduct },
            body = new { version, status = "candidate", repository = candidateDestination, commit },
        }));
        transport.Operations =
        [
            Operation(candidateOperation, "observed-success", candidateProduct, candidateDestination),
            Operation(hold, "not-started", heldProduct, heldDestination),
        ];
        transport.Status = new("Fixture status", JsonSerializer.SerializeToElement(new
        {
            releases = new[] { new { id = candidateId, version, status = "candidate", commit, product = candidateProduct, repository = candidateDestination } },
            exposureStops = new[]
            {
                new
                {
                    action = "dispatch-release-workflow",
                    operation = new { type = "operation", id = hold, hash },
                    request = new { type = "operator-request", id = request, hash },
                    recovery = new { stopOperation = hold, request, evidence = "verified-non-dispatch", nextAction = "review" },
                },
            },
        }), false);
        transport.Preview = new(heldIdentity, "not-started", "Held for exact review.", true)
        {
            Recovery = new(hold, request, "verified-non-dispatch", "review"),
        };
        using var shell = new ShellViewModel(_ => new ReleaseNavigationConnection(runtime, api), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-release-exact-selection-prefs"))) { ActingOverride = operatorId };

        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell);
            window.Show();
            try
            {
                CancellationToken token = TestContext.Current.CancellationToken;
                await shell.OpenEstateAsync(root, cancellationToken: token);
                window.Focus();
                window.KeyPress(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.E, null);
                await shell.PendingOperation;
                ReleaseWorkspace workspace = Assert.IsType<ReleaseWorkspace>(shell.SelectedDocument);
                DestinationRow held = Assert.Single(workspace.Destinations, destination => destination.OperationId == hold);
                Assert.Equal(hold, held.ExposureStop?.Recovery?.StopOperation);

                Keys.Focus(window, "Release destinations");
                var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), element => ReferenceEquals(element.ItemsSource, workspace.Destinations));
                list.SelectedItem = held;
                Assert.True(list.IsFocused);
                Assert.Same(list, window.FocusManager?.GetFocusedElement());
                Assert.Same(held, list.SelectedItem);
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await shell.PendingOperation;

                Assert.Same(workspace, shell.SelectedDocument);
                if (transport.Requests.Count == 0)
                    Assert.Fail($"Expected a recovery preview. Shell: {shell.Status} Workspace: {workspace.Status}");
                ReleaseObserveRequest preview = Assert.Single(transport.Requests);
                Assert.Equal((heldProduct, provider, heldDestination), (preview.Product, preview.Provider, preview.Repository));
                Assert.True(preview.PreviewRecovery);
                Assert.Null(held.ReleaseId);
                Assert.Equal(candidateId, Assert.Single(workspace.Destinations, destination => destination.OperationId == candidateOperation).ReleaseId);
            }
            finally { window.Close(); }
        });

        RecordResponse Operation(string id, string status, string product, string repository) => new("fixture", id, "operation", hash, true,
            JsonSerializer.SerializeToElement(new
            {
                body = new
                {
                    action = "dispatch-release-workflow",
                    identity = $"{provider}:{repository}:v{version}",
                    provider,
                    status,
                    target = new { product, repository, version, releaseCommit = commit },
                },
            }))
        {
            // The runtime names the release of each operation's own product, provider and destination.
            ReleaseDestination = new(repository, id == candidateOperation ? candidateId : null, id == candidateOperation ? "candidate" : null, null, null, null),
        };
    }

    [Fact]
    public async Task ReviewOpensTheExactRenderingAndResumeUsesOnlyTheApprovedStop()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var page = new ReleaseWorkspace([], []);
        string actor = Ulid.NewUlid().Value;
        string approval = Ulid.NewUlid().Value;
        string stop = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        var recovery = new ReleaseRecovery(stop, approval, "verified-non-dispatch", "review") { RequestHash = hash };
        DestinationRow destination = new("fixture:destination:v0.9.7", "0.9.7", "destination", stop, "not-started", null, null, null,
            "intent recorded", "held", "none", "no candidate recorded", "fixture", Ulid.NewUlid().Value)
        {
            ExposureStop = new("Held release", "The release has been held for review.") { Recovery = recovery },
        };
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        var transport = (RecoveryApi)api;
        transport.Response = new(destination.Identity, "not-started", "Held for exact review.", true)
        {
            Recovery = recovery with { Rendering = JsonSerializer.SerializeToElement(new { workflow = "release.yml", reference = "main" }) },
        };

        page.Selected = destination;
        Assert.False(page.CanPreviewRecovery);
        Assert.True(page.NeedsRecoveryHandoff);
        page.CanDispatchHere = true;
        Assert.True(page.CanPreviewRecovery);
        Assert.False(page.CanResumeRelease);
        await page.ResumeReleaseAsync(api, actor, token);
        Assert.Empty(transport.Requests);

        await page.PreviewRecoveryAsync(api, actor, token);
        ReleaseObserveRequest preview = Assert.Single(transport.Requests);
        Assert.True(preview.PreviewRecovery);
        Assert.Null(preview.Resume);
        Assert.Equal((destination.Product, destination.Provider, destination.Repository), (preview.Product, preview.Provider, preview.Repository));
        Assert.Contains("release.yml", page.RecoveryPreview, StringComparison.Ordinal);
        Assert.Contains($"operator done {approval} --expected {hash}", page.RecoveryPreview, StringComparison.Ordinal);

        page.Selected = destination with { ExposureStop = destination.ExposureStop! with { Recovery = recovery with { NextAction = "resume" } } };
        Assert.Empty(page.RecoveryPreview);
        Assert.True(page.CanResumeRelease);

        page.CanDispatchHere = false;
        await page.ResumeReleaseAsync(api, actor, token);
        Assert.Single(transport.Requests);
        page.CanDispatchHere = true;
        page.CancelReason = "Discarded form text";
        page.Qualified = "osx-arm64";
        await page.ResumeReleaseAsync(api, actor, token);
        ReleaseObserveRequest resume = transport.Requests[1];
        Assert.Equal(stop, resume.Resume);
        Assert.Equal((destination.Product, destination.Provider, destination.Repository), (resume.Product, resume.Provider, resume.Repository));
        Assert.False(resume.PreviewRecovery);
        Assert.Null(resume.Cancel);
        Assert.Null(resume.Qualified);
    }

    [Theory]
    [InlineData(1, "candidate", "conflicting")]
    [InlineData(1, "published", "conflicting")]
    [InlineData(2, "candidate", "conflicting")]
    [InlineData(2, "published", "conflicting")]
    [InlineData(3, "candidate", "conflicting")]
    [InlineData(3, "published", "conflicting")]
    [InlineData(1, "candidate", "earlier")]
    [InlineData(2, "published", "current")]
    [InlineData(3, "candidate", "agreeing")]
    public async Task ReleaseRowsFromAnOlderRuntimeRefuseConflictingBuildEvidence(int format, string releaseStatus, string evidenceForm)
    {
        const string version = "0.9.7";
        const string provider = "fixture-release";
        const string repository = "example/product";
        const string identity = $"{provider}:{repository}:v{version}";
        string product = Ulid.NewUlid().Value;
        string operationId = Ulid.NewUlid().Value;
        string releaseId = Ulid.NewUlid().Value;
        string otherOperationId = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        string commit = new('b', 40);
        var current = new { location = $"release-build-operation:{operationId}", hash };
        var earlier = new { location = $"operation:{operationId}", hash };
        var conflicting = new { location = $"operation:{otherOperationId}", hash };
        object[] evidence = evidenceForm switch
        {
            "current" => [current],
            "earlier" => [earlier],
            "agreeing" => [current, earlier],
            "conflicting" => [current, conflicting],
            _ => throw new ArgumentOutOfRangeException(nameof(evidenceForm)),
        };

        using var estate = new TestEstate(format);
        using var runtime = new ServiceConnection(estate.Root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, ReleaseNavigationApi>();
        var transport = (ReleaseNavigationApi)api;
        transport.Target = runtime.Api!;
        transport.Candidate = new("fixture", releaseId, "release", hash, true, JsonSerializer.SerializeToElement(new
        {
            format,
            subject = new { type = "product", id = product },
            body = new { version, status = releaseStatus, repository, commit, evidence },
        }));
        transport.Operations =
        [
            new("fixture", operationId, "operation", hash, true, JsonSerializer.SerializeToElement(new
            {
                format,
                subject = new { type = "product", id = product },
                body = new
                {
                    action = "dispatch-release-workflow",
                    identity,
                    provider,
                    status = "observed-success",
                    target = new { product, repository, version, releaseCommit = commit },
                },
            })),
        ];
        using var shell = new ShellViewModel(_ => new ReleaseNavigationConnection(runtime, api), new FakeRuntimeManager(),
            new Preferences(Path.Combine(estate.Root, "preferences"))) { ActingOverride = estate.OperatorId };
        CancellationToken token = TestContext.Current.CancellationToken;
        bool disagree = evidenceForm == "conflicting";

        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(estate.Root, cancellationToken: token);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(token));
            DestinationRow row = Assert.Single(page.Destinations);

            Assert.Equal(operationId, row.OperationId);
            Assert.Null(row.Evidence);
            Assert.Equal(disagree ? null : releaseId, row.ReleaseId);
            Assert.Equal(disagree ? null : releaseStatus, row.ReleaseStatus);
            Assert.Equal(format == 3 && disagree, row.EvidenceUnavailable);
        });
    }

    [Fact]
    public async Task ReconcileUsesTheSelectedReleaseIdentityAndCandidateFields()
    {
        var page = new ReleaseWorkspace([], [])
        {
            Version = "1.2.0",
            CancelReason = "Text in the unrelated cancellation field",
            Signing = "signed candidate",
            Qualified = "linux-x64",
            Limitations = "Fixture platform limit",
        };
        string actor = Ulid.NewUlid().Value;
        string stop = Ulid.NewUlid().Value;
        string product = Ulid.NewUlid().Value;
        const string version = "0.9.7";
        const string provider = "fixture";
        const string repository = "example/selected";
        var recovery = new ReleaseRecovery(stop, Ulid.NewUlid().Value, "claimed", "reconcile");
        DestinationRow selected = new($"{provider}:{repository}:v{version}", version, repository, stop, "observed-success", "run", null, null,
            "intent recorded", "claimed", "observed", "no candidate recorded", provider, product)
        {
            ExposureStop = new("Held release", "The candidate still needs to be recorded.") { Recovery = recovery },
        };
        page.Selected = selected;
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        var transport = (RecoveryApi)api;
        transport.Response = new(selected.Identity, "observed-success", "Reconciled.", true);
        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.False(page.CanReconcileRelease);
        await page.ReconcileReleaseAsync(api, actor, token);
        Assert.Empty(transport.Requests);

        page.CanDispatchHere = true;
        Assert.True(page.CanReconcileRelease);
        await page.ReconcileReleaseAsync(api, actor, token);

        ReleaseObserveRequest observed = Assert.Single(transport.Requests);
        Assert.True(observed.Reconcile);
        Assert.Equal((actor, product, provider, repository, version), (observed.By, observed.Product, observed.Provider, observed.Repository, observed.Version));
        Assert.False(observed.PreviewRecovery);
        Assert.Null(observed.Cancel);
        Assert.Null(observed.Resume);
        Assert.Equal("signed candidate", observed.Signing);
        Assert.Equal("linux-x64", Assert.Single(observed.Qualified!));
        Assert.Equal("Fixture platform limit", Assert.Single(observed.Limitations!));
        Assert.Equal("Reconciled.", page.Status);
    }

    [Fact]
    public async Task APreviewForAnotherStopDoesNotRevealItsRendering()
    {
        var page = new ReleaseWorkspace([], []);
        const string stop = "selected-stop";
        page.Selected = new("fixture:destination:v0.9.7", "0.9.7", "destination", stop, "not-started", null, null, null,
            "intent recorded", "held", "none", "no candidate recorded", "fixture", "product")
        {
            ExposureStop = new("Held release", "The original release holds.") { Recovery = new(stop, null, "possible-dispatch", "reconcile") },
        };
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        ((RecoveryApi)api).Response = new("fixture:destination:v0.9.7", "not-started", "A different stop became current.", true)
        {
            Recovery = new("different-stop", "different-request", "verified-non-dispatch", "review")
            {
                Rendering = JsonSerializer.SerializeToElement(new { workflow = "different-workflow.yml" }),
            },
        };

        await page.PreviewRecoveryAsync(api, "operator", TestContext.Current.CancellationToken);
        Assert.False(page.CanResumeRelease);
        Assert.Contains("selected stop changed", page.RecoveryPreview, StringComparison.Ordinal);
        Assert.DoesNotContain("different-workflow", page.RecoveryPreview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no command")]
    [InlineData("refused")]
    [InlineData("unavailable")]
    [InlineData("no principal")]
    [InlineData("no release chosen")]
    public async Task AnObservationWithoutAFreshCommandClearsThePreviousCommand(string outcome)
    {
        const string identity = "fixture:destination:v0.9.7";
        const string command = "fixture publish v0.9.7";
        var page = new ReleaseWorkspace([], [])
        {
            Selected = new(identity, "0.9.7", "destination", "operation", "observed-success", null, null, "candidate",
                "intent recorded", "run dispatched", "draft observed", "candidate recorded", "fixture", "product"),
        };
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        var fake = (RecoveryApi)api;
        fake.Response = new(identity, "candidate", "The draft matches.", true, Publish: command);
        CancellationToken token = TestContext.Current.CancellationToken;
        await page.ObserveAsync(api, "operator", token);
        Assert.Equal(command, page.Publish);

        switch (outcome)
        {
            case "no command":
                fake.Response = new(identity, "candidate", "No publication command.", true);
                await page.ObserveAsync(api, "operator", token);
                break;
            case "refused":
                fake.Response = new(identity, "candidate", "The draft differs.", false,
                    Problem: new("release.publication-assets", "The draft differs.", []));
                await page.ObserveAsync(api, "operator", token);
                break;
            case "unavailable":
                fake.Failure = new HttpRequestException("The connection was lost.");
                await Assert.ThrowsAsync<HttpRequestException>(() => page.ObserveAsync(api, "operator", token));
                break;
            case "no principal":
                await page.ObserveAsync(api, null, token);
                Assert.Single(fake.Requests);
                Assert.Contains("No acting principal", page.Status, StringComparison.Ordinal);
                break;
            case "no release chosen":
                page.Selected = null;
                await page.ObserveAsync(api, "operator", token);
                Assert.Single(fake.Requests);
                Assert.Contains("Select a destination", page.Status, StringComparison.Ordinal);
                break;
        }

        Assert.Empty(page.Publish);
        if (outcome is "no principal" or "no release chosen") Assert.Null(page.LastResponse);
    }

    [Fact]
    public async Task ACommandFromAReconciledReleaseShowsForItsOwnDestinationAlone()
    {
        const string version = "0.9.7";
        const string command = "fixture publish example/held";
        string stop = Ulid.NewUlid().Value;
        DestinationRow held = Row("example/held") with
        {
            ExposureStop = new("Held release", "The provider outcome needs reconciliation.") { Recovery = new(stop, null, "possible-dispatch", "reconcile") },
        };
        DestinationRow other = Row("example/other");
        var page = new ReleaseWorkspace([], []) { CanDispatchHere = true };
        page.Destinations.Add(held);
        page.Destinations.Add(other);
        page.Selected = held;
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        ((RecoveryApi)api).Response = new(held.Identity, "observed-success", $"Recorded. The command is '{command}'.", true, Publish: command);

        await page.ReconcileReleaseAsync(api, "operator", TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(((RecoveryApi)api).Requests).Reconcile);
        Assert.Equal(command, page.Publish);
        Assert.DoesNotContain(command, page.Status, StringComparison.Ordinal);
        page.Selected = other;
        Assert.Empty(page.Publish);
        page.Selected = held;
        Assert.Equal(command, page.Publish);

        static DestinationRow Row(string destination) => new($"fixture:{destination}:v{version}", version, destination, Ulid.NewUlid().Value, "uncertain", null, null, null,
            "intent recorded", "possible-dispatch", "unknown until reconciled", "no candidate recorded", "fixture", "product")
        {
            Evidence = new(destination, null, null, null, null, null),
        };
    }

    [Fact]
    public async Task AShellObservationWithoutARuntimeClearsThePreviousCommand()
    {
        const string identity = "fixture:destination:v0.9.7";
        const string command = "fixture publish v0.9.7";
        var page = new ReleaseWorkspace([], [])
        {
            Selected = new(identity, "0.9.7", "destination", "operation", "observed-success", null, null, "candidate",
                "intent recorded", "run dispatched", "draft observed", "candidate recorded", "fixture", "product"),
        };
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        ((RecoveryApi)api).Response = new(identity, "candidate", $"The draft matches. Run {command}.", true, Publish: command);
        using var shell = new ShellViewModel(_ => throw new InvalidOperationException("No estate is open."), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-release-no-runtime-prefs")));
        CancellationToken token = TestContext.Current.CancellationToken;

        await fixture.UiAsync(async () =>
        {
            await page.ObserveAsync(api, "operator", token);
            Assert.Equal(command, page.Publish);
            Assert.Contains(command, page.Status, StringComparison.Ordinal);
            Assert.NotNull(page.LastResponse);
            Assert.Null(shell.Api);

            await shell.ObserveReleaseAsync(page, token);

            Assert.Empty(page.Publish);
            Assert.Null(page.LastResponse);
            Assert.Equal("The runtime is unavailable.", page.Status);
            Assert.Equal("unavailable", shell.LastFailure?.Code);
        });
    }

    [Fact]
    public async Task RefreshAfterASuccessfulObservationKeepsTheFreshCommand()
    {
        const string version = "0.9.7";
        const string provider = "fixture";
        const string destination = "example/product";
        const string identity = $"{provider}:{destination}:v{version}";
        const string command = "fixture publish v0.9.7";
        const string run = "fixture-run";
        string root = Seed.Temp("wb-release-observe-refresh");
        string operatorId = Seed.Init(root);
        using var runtime = new ServiceConnection(root);
        IEstateApi api = DispatchProxy.Create<IEstateApi, ReleaseNavigationApi>();
        var transport = (ReleaseNavigationApi)api;
        transport.Target = runtime.Api!;
        transport.Operations =
        [
            new("fixture", Ulid.NewUlid().Value, "operation", new string('a', 64), true, JsonSerializer.SerializeToElement(new
            {
                body = new { action = "dispatch-release-workflow", identity, provider, status = "observed-success", target = new { version, run } },
            }))
            {
                ReleaseDestination = new(destination, null, null, null, null, null),
            },
        ];
        transport.Preview = new(identity, "candidate", "The draft matches.", true, Publish: command);
        using var shell = new ShellViewModel(_ => new ReleaseNavigationConnection(runtime, api), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-release-observe-refresh-prefs"))) { ActingOverride = operatorId };
        CancellationToken token = TestContext.Current.CancellationToken;

        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken: token);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(token));
            DestinationRow selected = Assert.IsType<DestinationRow>(page.Selected);
            page.Selected = selected with { Run = null };

            await shell.ObserveReleaseAsync(page, token);

            Assert.Single(transport.Requests);
            Assert.Equal(selected, page.Selected);
            Assert.Equal(command, page.Publish);
            Assert.Equal("The draft matches.", page.Status);
        });
    }

    public class RecoveryApi : DispatchProxy
    {
        internal ReleaseResponse Response { get; set; } = null!;
        internal Exception? Failure { get; set; }
        internal List<ReleaseObserveRequest> Requests { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Assert.Equal(nameof(IEstateApi.ReleaseObserveAsync), targetMethod?.Name);
            Requests.Add(Assert.IsType<ReleaseObserveRequest>(args![0]));
            return Failure is { } failure ? Task.FromException<ReleaseResponse>(failure) : Task.FromResult(Response);
        }
    }

    private sealed class ReleaseNavigationConnection(IEstateConnection runtime, IEstateApi api) : IEstateConnection
    {
        public string Root => runtime.Root;
        public IEstateApi Api { get; set; } = api;
        public string Mode => runtime.Mode;
        public string Where => runtime.Where;
        public void Refresh() { }
        public void Dispose() { }
    }

    public class ReleaseNavigationApi : FirstLaunchTests.ApiMeter
    {
        internal RecordResponse? Candidate { get; set; }
        internal IReadOnlyList<RecordResponse> Operations { get; set; } = [];
        internal StatusResponse? Status { get; set; }
        internal ReleaseResponse Preview { get; set; } = null!;
        internal List<ReleaseObserveRequest> Requests { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IEstateApi.StatusAsync) when Status is { } status: return Task.FromResult(status);
                case nameof(IEstateApi.RecordsAsync) when Equals(args![0], "operation"): return Task.FromResult(Operations);
                case nameof(IEstateApi.RecordsAsync) when Candidate is { } candidate && Equals(args![0], "release"):
                    return Task.FromResult<IReadOnlyList<RecordResponse>>([candidate]);
                case nameof(IEstateApi.RecordAsync) when Candidate is { } record && Equals(args![0], record.Id):
                    return Task.FromResult<RecordResponse?>(record);
                case nameof(IEstateApi.ReleaseObserveAsync):
                    Requests.Add(Assert.IsType<ReleaseObserveRequest>(args![0]));
                    return Task.FromResult(Preview);
                default: return base.Invoke(targetMethod, args);
            }
        }
    }
}
