// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    private const string Repository = "Example/widget";
    private const string Version = "1.0.0";
    private const string Ref = "candidate";
    private const string Workflow = "candidate.yml";
    private const string Artifact = "widget-1.0.0-linux-x64.zip";
    private const string NotesPath = "docs/releases/1.0.0/release-notes.md";

    [Fact]
    public void AVerifiedHoldNeedsTheExactRenderedOperatorApprovalAndKeepsItsSignedHistory()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        RecordEnvelope request = fixture.RequestFor(stop);
        string original = File.ReadAllText(Path.Combine(fixture.Service.Root, stop.ExpectedPath));
        ReleaseObserveRequest resume = Resume(fixture.Observe, stop);
        Assert.Equal("verified-non-dispatch", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));
        Assert.Equal(0, fixture.Provider.DraftReads);
        Assert.False(fixture.Service.ReleaseObserve(resume).Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.False(fixture.Service.OperatorRequestDone(request.Id, new(fixture.Operator, Expected: request.ComputedHash)).Ok);

        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        Assert.False(fixture.Service.OperatorRequestDone(request.Id, new(fixture.Operator, Expected: fixture.Product.ComputedHash)).Ok);
        RecordEnvelope approval = fixture.Approve(stop, signer, bytes =>
        {
            using JsonDocument rendering = JsonDocument.Parse(bytes);
            JsonElement operation = Assert.Single(rendering.RootElement.GetProperty("records").EnumerateArray(),
                item => item.GetProperty("id").ValueEquals(stop.Id));
            Assert.Equal(stop.ComputedHash, operation.GetProperty("hash").GetString());
            JsonElement rendered = operation.GetProperty("body");
            Assert.Equal(fixture.Provider.Provider, rendered.GetProperty("provider").GetString());
            JsonElement target = rendered.GetProperty("target");
            Assert.Equal(fixture.Product.Id, target.GetProperty("product").GetString());
            Assert.Equal(Repository, target.GetProperty("repository").GetString());
            Assert.Equal(Version, target.GetProperty("version").GetString());
            Assert.Equal(Workflow, target.GetProperty("workflow").GetString());
            Assert.Equal(Ref, target.GetProperty("ref").GetString());
            Assert.Equal(fixture.Commit, target.GetProperty("releaseCommit").GetString());
            Assert.Contains(fixture.NotesHash, bytes, StringComparison.Ordinal);
        });
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe with { By = fixture.Run.Estate.BuilderId }, stop)).Ok);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe with { Repository = "Example/other" }, stop)).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit).Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);

        ReleaseResponse dispatched = fixture.Service.ReleaseObserve(resume);

        Assert.True(dispatched.Ok, dispatched.Message);
        DispatchRequest effect = Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal((Repository, fixture.Commit), (effect.Destination, effect.ExpectedCommit));
        Assert.Equal(Workflow, effect.Settings["workflow"]);
        Assert.Equal(Ref, effect.Settings["ref"]);
        Assert.Equal(new KeyValuePair<string, string>("version", Version), Assert.Single(effect.Inputs));
        Assert.Equal(original, File.ReadAllText(Path.Combine(fixture.Service.Root, stop.ExpectedPath)));
        RecordEnvelope receipt = fixture.Service.Session.Load().ById[dispatched.Operation!.Id];
        Assert.Contains(stop.Id, receipt.Body.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(approval.ComputedHash, receipt.Body.GetRawText(), StringComparison.Ordinal);
        fixture.Provider.Complete(dispatched.Run!);
        fixture.AssertCandidate(fixture.Service.ReleaseObserve(fixture.Observe));
        Assert.False(fixture.Service.ReleaseObserve(resume).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit with { Repository = Repository.ToLowerInvariant() }).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void PreviewShowsTheExactApprovalOnlyToTheAddressedOperatorAndDoesNotAdvanceTheStop()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        RecordEnvelope request = fixture.RequestFor(stop);
        int before = fixture.Service.Session.Load().Records.Count;
        ReleaseObserveRequest preview = fixture.Observe with { PreviewRecovery = true };

        ReleaseResponse authorized;
        var operatorDevice = fixture.Service.Standing(fixture.Run.OperatorDevice)!;
        using (fixture.Service.ForLocalSocketRequest())
        using (fixture.Service.ForDeviceRequest(operatorDevice.Identity, operatorDevice.PublicKey))
            authorized = fixture.Service.ReleaseObserve(preview);
        ReleaseResponse withheld = fixture.Service.ReleaseObserve(preview with { By = fixture.Run.Estate.BuilderId });

        Assert.True(authorized.Ok, authorized.Message);
        ReleaseRecovery recovery = Assert.IsType<ReleaseRecovery>(authorized.Recovery);
        Assert.Equal(stop.Id, recovery.StopOperation);
        Assert.Equal(request.Id, recovery.Request);
        Assert.Equal(request.ComputedHash, recovery.RequestHash);
        Assert.Equal("review", recovery.NextAction);
        Assert.Contains(stop.ComputedHash, recovery.Rendering!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.False(withheld.Ok);
        Assert.Null(withheld.Recovery);
        Assert.Null(withheld.Operation);
        Assert.Equal(before, fixture.Service.Session.Load().Records.Count);
        Assert.Equal(0, fixture.Provider.DraftReads);
        Assert.Equal(0, fixture.Provider.RecoveryReads);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void AnApprovedStopStillRequiresTheCurrentPinnedProduct()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        JsonObject changed = JsonNode.Parse(fixture.Product.Body.GetRawText())!.AsObject();
        changed["summary"] = "The current product revision has changed.";
        RunEstate.Ok(fixture.Service.NewRecord(new("product", fixture.Operator, JsonSerializer.SerializeToElement(changed),
            Supersedes: fixture.Product.Id, Expected: fixture.Product.ComputedHash)));

        ReleaseResponse refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "release.product");
        Assert.Empty(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void DismissingTheExposureRequestDoesNotAuthorizeResume()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        RecordEnvelope request = fixture.RequestFor(stop);
        fixture.Service.RenderedCutReview = (device, _) => device == signer.Device;
        RunEstate.Ok(fixture.Service.OperatorRequestDismiss(request.Id, new(fixture.Operator, Reason: "Leave the exact release held.", Expected: request.ComputedHash)));

        ReleaseResponse refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.False(refused.Ok);
        Assert.Equal("verified-non-dispatch", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));
        Assert.Empty(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void ANewReadingRunAtTheHandoffKeepsTheApprovedReleaseHeld()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        bool opened = false;
        fixture.Service.ReleaseBoundary = stage =>
        {
            if (stage != "before-dispatch") return;
            RecordEnvelope assignment = fixture.Service.Session.Load().ById[fixture.Run.Assignment];
            RunEstate.Ok(fixture.Service.NewRecord(new("operation", fixture.Operator, RunEstate.Json($$"""
                {"action":"agent-run","provider":"fixture","identity":"agent-run:legacy",
                 "intent":"A run from before exposure was recorded.","status":"not-started","evidence":[],"cap":{"wallMinutes":1},
                 "target":{"assignment":"{{assignment.Id}}","principal":"{{fixture.Run.Estate.BuilderId}}","workspace":"Fixture workspace"}
                }
                """), $"assignment:{assignment.Id}:{assignment.ComputedHash}")));
            opened = true;
        };

        ReleaseResponse refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.True(opened);
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "release.exposure");
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().ById[stop.Id].ComputedHash);
        ReleaseRecovery replacement = Assert.IsType<ReleaseRecovery>(refused.Recovery);
        Assert.NotEqual(stop.Id, replacement.StopOperation);
        Assert.Equal("verified-non-dispatch", replacement.Evidence);
        Assert.Equal("review", replacement.NextAction);
        Assert.NotNull(replacement.Request);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void ApprovalStillUsesTheProviderCredentialCheckAndCannotBeReplayedAfterARefusal()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        fixture.Provider.Builds.NextDispatch = FakeReleaseProvider.DispatchBehavior.RefuseAuthentication;
        int attempted = 0;
        fixture.Provider.AtDispatch = () => attempted++;

        ReleaseResponse refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.False(refused.Ok);
        Assert.Equal("held", refused.Status);
        Assert.Equal("verified-non-dispatch", refused.Recovery?.Evidence);
        Assert.NotEqual(stop.Id, refused.Recovery?.StopOperation);
        Assert.Equal(1, attempted);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The provider needed authentication." }).Ok);
        Assert.Equal(1, attempted);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void AnApprovedStopHasOneProviderClaimWhenResumeSubmitAndCancelOverlap()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        ReleaseObserveRequest resume = Resume(fixture.Observe, stop);
        fixture.Provider.AtDispatch = () =>
        {
            fixture.Provider.AtDispatch = null;
            Assert.False(fixture.Service.ReleaseObserve(resume).Ok);
            Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit).Ok);
            Assert.False(fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "Settle before dispatch." }).Ok);
        };

        ReleaseResponse first = fixture.Service.ReleaseObserve(resume);

        Assert.True(first.Ok, first.Message);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnOlderRestoredRecordSetCannotReuseAProtectedProviderClaim()
    {
        using var fixture = new Fixture();
        HashSet<string> before = fixture.Service.Session.Load().Records.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
        RecordEnvelope stop = fixture.Stop();
        using (var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null))
        {
            fixture.Approve(stop, signer);
            ReleaseResponse resumed = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
            Assert.True(resumed.Ok, resumed.Message);
        }

        foreach (RecordEnvelope record in fixture.Service.Session.Load().Records.Where(record => !before.Contains(record.Id)))
            File.Delete(Path.Combine(fixture.Service.Root, record.ExpectedPath));
        fixture.Run.Reopen();

        ReleaseResponse response = fixture.Service.ReleaseSubmit(fixture.Submit with { Repository = Repository.ToLowerInvariant() });

        Assert.False(response.Ok);
        Assert.Contains(response.Problem!.Findings, finding => finding.Code == "release.claim");
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void CancelingAStopCannotAuthorizeAnApprovedResumeOrAReconciledSubmission()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);

        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "The approved release stays held." });

        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        Assert.Equal("canceled", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The cancellation has been read." }).Ok);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().ById[stop.Id].ComputedHash);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AStopWrittenAtTheProviderBoundaryRetainsTheEarlierIntentAndCanBeClaimedOnce()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        fixture.Service.ReleaseBoundary = stage =>
        {
            if (stage == "before-dispatch") fixture.PrepareNotes();
        };
        RecordEnvelope stop = fixture.Stop();
        fixture.Service.ReleaseBoundary = null;
        string prior = stop.Body.GetProperty("target").GetProperty("priorReleaseIntent").GetString()!;
        EstateModel before = fixture.Service.Session.Load();
        Assert.Equal("canceled", EstateModel.BodyString(before.Latest(before.ById[prior]), "status"));
        Assert.Equal("verified-non-dispatch", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);

        ReleaseResponse dispatched = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));

        Assert.True(dispatched.Ok, dispatched.Message);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        EstateModel after = fixture.Service.Session.Load();
        RecordEnvelope receipt = after.ById[dispatched.Operation!.Id];
        Assert.Equal(prior, after.Chain(receipt)[0]);
        Assert.Equal(stop.Id, receipt.Body.GetProperty("target").GetProperty("releaseStop").GetString());
        Assert.Equal("pass", after.ById[prior].Body.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Equal("stop", after.ById[stop.Id].Body.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AProviderEffectWithoutAReceiptCanBeObservedAfterRestartWithoutASecondClaim()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        string run;
        using (var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null))
        {
            fixture.Approve(stop, signer);
            fixture.Provider.DropReceipt = true;
            Assert.Throws<IOException>(() => fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)));
            run = Assert.IsType<string>(fixture.Provider.LastRun);
        }
        fixture.Run.Reopen();
        fixture.Provider.DropReceipt = false;

        ReleaseResponse pending = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.Null(pending.Candidate);
        Assert.True(fixture.Provider.RecoveryReads > 0);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "No receipt was saved." }).Ok);

        fixture.Provider.Complete(run);
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        fixture.AssertCandidate(observed);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().ById[stop.Id].ComputedHash);
    }

    [Fact]
    public void ExplicitReconciliationOfAnOutsideDispatchFencesAStillVerifiedStopAcrossRestart()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        ReleaseObserveRequest resume = Resume(fixture.Observe, stop);
        using (var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null))
            fixture.Approve(stop, signer);
        Assert.Equal("verified-non-dispatch", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));
        DispatchReceipt external = fixture.Provider.SimulateOutsideDispatch();

        ReleaseResponse pending = fixture.Service.ReleaseObserve(fixture.Observe with { Reconcile = true });

        Assert.Null(pending.Candidate);
        Assert.True(fixture.Provider.RecoveryReads > 0);
        Assert.False(fixture.Service.ReleaseObserve(resume).Ok);
        Assert.False(fixture.Service.ReleaseSubmit(fixture.Submit).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);

        fixture.Run.Reopen();
        fixture.Provider.Complete(external.RunId!);
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        fixture.AssertCandidate(observed);
        Assert.False(fixture.Service.ReleaseObserve(resume).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().ById[stop.Id].ComputedHash);
    }

    [Fact]
    public void AStopWithoutLocalNonDispatchEvidenceObservesTheOriginalDestinationAndDraft()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        fixture.RemoveLocalProof(stop);
        DispatchReceipt external = fixture.Provider.SimulateOutsideDispatch();

        ReleaseResponse pending = fixture.Service.ReleaseObserve(fixture.Observe);
        Assert.Equal("possible-dispatch", Recovery(pending));
        Assert.Null(pending.Candidate);
        DispatchRequest lookup = Assert.IsType<DispatchRequest>(fixture.Provider.RecoveryRequest);
        Assert.Equal(Repository, lookup.Destination);
        Assert.Equal(Ref, lookup.Settings["ref"]);
        Assert.Equal(Workflow, lookup.Settings["workflow"]);
        Assert.Equal(fixture.Commit, lookup.ExpectedCommit);
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);

        fixture.Provider.Complete(external.RunId!);
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(observed.Ok, observed.Message);
        fixture.AssertCandidate(observed);
        Assert.Single(fixture.Provider.Builds.Dispatches);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().ById[stop.Id].ComputedHash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUncertainStopCannotRecordADraftWithTheWrongCommitOrMissingArtifacts(bool wrongCommit)
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        fixture.RemoveLocalProof(stop);
        if (wrongCommit) fixture.Provider.Builds.HeadSha = new string('b', 40);
        DispatchReceipt external = fixture.Provider.SimulateOutsideDispatch();
        fixture.Provider.Complete(external.RunId!, unattached: wrongCommit ? null : ["missing-artifact.zip"]);

        ReleaseResponse response = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.True(fixture.Provider.RecoveryReads > 0);
        Assert.Null(response.Candidate);
        Assert.Empty(fixture.Service.Session.Load().Current("release"));
        Assert.False(fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop)).Ok);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    private static ReleaseObserveRequest Resume(ReleaseObserveRequest request, RecordEnvelope stop) =>
        request with { Resume = stop.Id };

    private static string? Recovery(ReleaseResponse response) => response.Recovery?.Evidence;

    // The test of the claim rule builds its chains on the same estate and stand-in host.
    internal sealed class Fixture : IDisposable
    {
        private const string Question = "Should the widget keep the old input?";
        private readonly byte[] notes = Encoding.UTF8.GetBytes(Question + "\n");
        private readonly RecordReference outsideText;

        public RunEstate Run { get; } = new(recordFormat: 3, keepOperatorKey: true);
        public ProviderStub Provider { get; } = new();
        public EstateService Service => Run.Service;
        public string Operator => Run.Estate.OperatorId;
        public string Commit { get; private set; }
        public string NotesHash { get; }
        public RecordEnvelope Product { get; }
        public ReleaseSubmitRequest Submit => new(Product.Id, Version, Repository, Operator, Ref, Workflow, Commit: Commit, Expected: Product.ComputedHash)
            { ClientBuild = EstateService.Version };
        public ReleaseObserveRequest Observe => new(Version, Repository, Operator, Provider: Provider.Provider);

        public Fixture()
        {
            Commit = Provider.Builds.HeadSha;
            NotesHash = ContentHash.Sha256(notes);
            RecordWritten outside = RunEstate.Ok(Service.NewRecord(new("ask", Run.Estate.BuilderId, RunEstate.Json($$"""
                {"to":"{{Operator}}","question":"{{Question}}","recommendation":"Review the input.","consequence":"The input waits.","state":"open"}
                """))));
            EstateModel model = Service.Session.Load();
            outsideText = model.ById[outside.Id].Reference;
            RememberNotes(Service.Session.Home);
            Service.Providers.Register(Provider);
            PrepareNotes();
            RecordWritten product = RunEstate.Ok(Service.NewRecord(new("product", Operator, RunEstate.Json("""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],
                 "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],
                 "release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/widget"}}}}
                """))));
            Product = Service.Session.Load().ById[product.Id];
        }

        public void PrepareNotes() => PrepareRelease(Service, exposed: true);

        /// <summary>The release's source at its commit, with notes that carry outside text or without them, and the state of its registered clone.</summary>
        public void PrepareRelease(EstateService service, bool exposed, Func<ReleaseSourceObservation>? observe = null) =>
            ReleaseGateSource.Prepare(service, Repository, Commit, path => exposed && path == NotesPath ? notes : null, observe: observe);

        /// <summary>Reads the release's source from a real registered clone of its repository, whose notes carry the outside text, and returns its folder.</summary>
        public string UseClone()
        {
            string origin = Path.Combine(Run.Scratch, "release-origin"), clone = Path.Combine(Run.Scratch, "release-clone"), notesFile = Path.Combine(origin, NotesPath);
            Directory.CreateDirectory(Path.GetDirectoryName(notesFile)!);
            RunEstate.Git(origin, "init", "-q", "-b", "main");
            SwitchOffMaintenance(origin);
            File.WriteAllText(Path.Combine(origin, "README.md"), "The widget.\n");
            File.WriteAllBytes(notesFile, notes);
            RunEstate.Git(origin, "add", ".");
            RunEstate.Git(origin, "commit", "-q", "-m", "The widget's release");
            RunEstate.Git(Run.Scratch, "clone", "-q", "--no-hardlinks", "-c", "core.autocrlf=false", origin, clone);
            SwitchOffMaintenance(clone);
            Commit = Provider.Builds.HeadSha = RunEstate.Git(clone, "rev-parse", "HEAD");
            RecordEnvelope repository = Service.Session.Load().Current("resource").Single(resource => resource.Body.GetProperty("location").TryGetProperty("github", out _));
            RepositoryClones.Register(Service.Session.Manifest.Estate, repository.Id, clone);
            Service.Providers.Register(new GitCommandAdapter());
            return clone;

            // Git's own upkeep in the background can hold a lock that a test's next command needs.
            static void SwitchOffMaintenance(string folder)
            {
                RunEstate.Git(folder, "config", "core.autocrlf", "false");
                RunEstate.Git(folder, "config", "gc.auto", "0");
                RunEstate.Git(folder, "config", "maintenance.auto", "false");
            }
        }

        /// <summary>Lets a Vericairn home know that the notes carry outside text.</summary>
        public void RememberNotes(string home) => ReleaseNoteExposure.Remember(home, Service.Session.Manifest.Estate, notes, [outsideText]);

        public RecordEnvelope Stop()
        {
            ReleaseResponse held = Service.ReleaseSubmit(Submit);
            Assert.False(held.Ok);
            Assert.StartsWith("operation.exposure", held.Problem?.Code, StringComparison.Ordinal);
            Assert.Empty(Provider.Builds.Dispatches);
            return Service.Session.Load().ById[held.Operation!.Id];
        }

        public void RemoveLocalProof(RecordEnvelope stop)
        {
            var session = Service.Session;
            string store = EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home);
            string journal = Path.Combine(Path.GetDirectoryName(store)!, "release-dispatch.db");
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = journal,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString());
            connection.Open();
            using SqliteCommand remove = connection.CreateCommand();
            remove.CommandText = "DELETE FROM release_evidence WHERE kind = 'held' AND evidence_key = $stop;";
            remove.Parameters.AddWithValue("$stop", stop.Id);
            Assert.Equal(1, remove.ExecuteNonQuery());
        }

        public RecordEnvelope RequestFor(RecordEnvelope stop) => Assert.Single(Service.Session.Load().Current("operator-request"), item => item.Subject == stop.Reference);

        public RecordEnvelope Approve(RecordEnvelope stop, WritePresenceSigner signer, Action<string>? inspect = null)
        {
            RecordEnvelope request = RequestFor(stop);
            Service.RenderedCutReview = (device, rendered) =>
            {
                inspect?.Invoke(rendered);
                return device == signer.Device;
            };
            RecordWritten closed = RunEstate.Ok(Service.OperatorRequestDone(request.Id, new(Operator, Expected: request.ComputedHash)));
            Service.RenderedCutReview = null;
            RecordEnvelope approval = Service.Session.Load().ById[closed.Id];
            Assert.NotNull(EstateModel.BodyString(approval, "renderedHash"));
            return approval;
        }

        public void AssertCandidate(ReleaseResponse response)
        {
            RecordEnvelope candidate = Service.Session.Load().ById[response.Candidate!.Id];
            Assert.Equal("candidate", EstateModel.BodyString(candidate, "status"));
            Assert.Equal(Commit, EstateModel.BodyString(candidate, "commit"));
            JsonElement artifact = Assert.Single(candidate.Body.GetProperty("artifacts").EnumerateArray());
            Assert.Equal(Artifact, artifact.GetProperty("name").GetString());
            Assert.True(ContentHash.IsValid(artifact.GetProperty("hash").GetString()));
            Assert.Null(response.Release);
            Assert.Equal(0, Service.Validate().Errors);
        }

        public void Dispose() => Run.Dispose();
    }

    internal sealed class ProviderStub : IReleaseProvider
    {
        private const string Tag = "v" + Version;
        private static readonly IReadOnlyDictionary<string, string> OutsideSettings = new Dictionary<string, string>
        {
            ["repository"] = Repository, ["workflow"] = Workflow, ["ref"] = Ref, ["checksums"] = "SHA256SUMS",
        };

        public FakeReleaseProvider Builds { get; } = new();
        public string Provider => Builds.Provider;
        public ProviderDescriptor Descriptor => Builds.Descriptor;
        public string CanonicalDestination(string destination) => destination.ToLowerInvariant();
        public Action? AtDispatch { get; set; }
        public bool DropReceipt { get; set; }
        public string? LastRun { get; private set; }
        public int DraftReads { get; private set; }
        public int RecoveryReads { get; private set; }
        public DispatchRequest? RecoveryRequest { get; private set; }

        public void Complete(string run, IReadOnlyList<string>? unattached = null) =>
            Builds.CompleteRun(Repository, run, true, Version, [Artifact], unattached: unattached);

        public DispatchReceipt SimulateOutsideDispatch()
        {
            DispatchReceipt receipt = Builds.Dispatch(new DispatchRequest(Repository, OutsideSettings,
                new Dictionary<string, string> { ["version"] = Version }, Builds.HeadSha));
            LastRun = receipt.RunId;
            return receipt;
        }

        public DispatchReceipt Dispatch(DispatchRequest request)
        {
            AtDispatch?.Invoke();
            DispatchReceipt receipt = Builds.Dispatch(request);
            LastRun = receipt.RunId;
            if (DropReceipt) throw new IOException("The simulated runtime lost the provider response.");
            return receipt;
        }

        public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request)
        {
            RecoveryReads++;
            RecoveryRequest = request;
            // Return the provider's observation verbatim to exercise the runtime's validation of hostile or stale results.
            if (LastRun is not { } id || Builds.ObserveRun(request.Destination, id) is not { } run
                || ObserveRelease(request.Destination, Tag, request.Settings) is not { } draft) return null;
            return new(run, draft);
        }

        public RunObservation? ObserveRun(string destination, string runId) => Builds.ObserveRun(destination, runId);

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings)
        {
            DraftReads++;
            return Builds.ObserveRelease(destination, tag, settings);
        }

        public string ManualPublicationCommand(string destination, string tag) => Builds.ManualPublicationCommand(destination, tag);
    }
}
