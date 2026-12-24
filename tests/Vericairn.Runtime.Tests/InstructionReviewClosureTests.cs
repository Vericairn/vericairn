// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class InstructionReviewClosureTests
{
    private const string Instruction = "Read the fixture instructions before making changes.\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReviewedUpgradeCanCloseOnEitherSideOfARun(bool closeFirst)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = Wire(run, fixture, client);
        RecordEnvelope request = Upgrade(run, service);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(presence.DeviceId, "macos-secure-enclave")], []);
        try
        {
            presence.Write(run, Review(run, commit));
            if (closeFirst) Close(run, presence, request);
            RunResponse started = Start(run, "reviewed");
            Assert.True(started.Ok, started.Message);
            Assert.Equal("observed-success", run.Settled(started.Run).Status);
            if (!closeFirst)
            {
                WriteOutcome listed = presence.Submit(run, ClosingRequest(run, request));
                Assert.Null(listed.Written);
                Assert.Contains("open reading run", listed.Problem?.Message, StringComparison.Ordinal);
                using var unlisted = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
                Close(run, unlisted, request);
            }

            EstateModel model = service.Session.Load();
            Assert.False(model.Findings.HasErrors);
            Assert.Single(OperatorRequests.Closures(model, request));
        }
        finally { MachineDeviceInventory.NativeSource.Value = previousInventory; }
    }

    [Fact]
    public void AnUnrenderedInstructionReviewLeavesTheRuntimeInventoryWaiting()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = Wire(run, fixture, client);
        RecordEnvelope request = Upgrade(run, service);
        using var desktop = new WritePresenceSigner(run.Estate, service, "desktop", charterPresence: null);

        RunEstate.Ok(service.NewRecord(Review(run, commit)));

        Assert.True(InstructionReviewUpgrade.Settled(run.Estate.Load(), request));
        Assert.False(InstructionReviewUpgrade.Settled(service.Session.Load(), request));
        Assert.Contains(request.Id, service.OperatorRequests().Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUpgradeWithAnEarlierRunCanCloseAfterBatchReconciliation()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 2);
        RunResponse started = Start(run, "legacy");
        Assert.True(started.Ok, started.Message);
        Assert.Equal("observed-success", run.Settled(started.Run).Status);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        RecordEnvelope request = Upgrade(run, Wire(run, fixture, client));
        run.Reopen();
        EstateService service = Wire(run, fixture, client);

        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        presence.Write(run, Review(run, commit));
        Assert.False(service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)).Ok);
        RunResponse blocked = Start(run, "blocked-legacy-review");
        Assert.Equal("operation.exposure", blocked.Problem?.Code);
        Assert.Contains(started.Run, blocked.Message, StringComparison.Ordinal);
        Assert.Contains("did not record a device inventory", blocked.Message, StringComparison.Ordinal);
        Assert.Contains("run reconcile --settled --check", blocked.Message, StringComparison.Ordinal);

        Reconcile(run, service, presence, started.Run);
        Assert.Empty(service.RunReconcile(new()).Runs);
        Assert.False(service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)).Ok);

        presence.Write(run, Review(run, commit));
        Close(run, presence, request);
        RunResponse later = Start(run, "after-upgrade");
        Assert.True(later.Ok, later.Message);
        Assert.Equal("observed-success", run.Settled(later.Run).Status);
    }

    [Fact]
    public void AReaderWithoutWriteReceiptsCanInspectTheCloseAndReportsTheUnavailableCut()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = Wire(run, fixture, client);
        RecordEnvelope request = Upgrade(run, service);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(presence.DeviceId, "macos-secure-enclave")], []);
        try
        {
            // A run on the same machine before these instructions were added has no handoff to the review.
            string parent = RunEstate.Git(run.Clone, "rev-parse", commit + "^");
            RunEstate.Git(run.Clone, "checkout", "--detach", parent);
            RunResponse earlier = Start(run, "before-review");
            Assert.True(earlier.Ok, earlier.Message);
            Assert.Equal("observed-success", run.Settled(earlier.Run).Status);
            RunEstate.Git(run.Clone, "checkout", "--detach", commit);

            presence.Write(run, Review(run, commit));
            // Close the earlier run with a different, unlisted device first, then write a fresh review.
            Assert.False(service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash)).Ok);
            using var unlisted = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
            Reconcile(run, service, unlisted, earlier.Run);
            string review = presence.Write(run, Review(run, commit));
            Close(run, presence, request);

            EstateModel local = service.Session.Load();
            RecordEnvelope close = Assert.Single(OperatorRequests.Closures(local, request));
            string receipts = ExposureReceiptFiles.DirectoryFor(VericairnHome.Path(), local.Manifest!.Estate);
            string hidden = receipts + ".parked";
            Directory.Move(receipts, hidden);
            try
            {
                EstateModel reader = run.Estate.Load();
                Assert.False(reader.Findings.HasErrors);
                Assert.Equal(close.Reference, reader.ById[close.Id].Reference);
                Assert.True(SignatureChecks.IsAuthentic(reader, reader.ById[close.Id]));
                Assert.Empty(OperatorRequests.Closures(reader, request));
                Assert.Equal(request.Id, Assert.Single(OperatorRequests.Open(reader)).Id);
                Assert.Contains(reader.Findings, finding => finding.Code == "operator-request.cut-unavailable" && finding.Location == close.ExpectedPath);
                FindingList checks = EstateChecks.Run(reader);
                Assert.Contains(checks, finding => finding.Code == InstructionReviewUpgrade.WaitingForReceiptCode
                    && finding.Location == $"operator-request:{request.Id}");
                Assert.Contains(checks, finding => finding.Code == "instructions.repository");
                Assert.False(RunAdmissionServiceTests.Admission(run, new object()).Origins(reader).CanCut(reader.ById[review]));
            }
            finally { Directory.Move(hidden, receipts); }
        }
        finally { MachineDeviceInventory.NativeSource.Value = previousInventory; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStoredCloseKeepsItsReviewWhenTwoCopiesAreReconciled(bool reviseReview)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = Wire(run, fixture, client);
        RecordEnvelope request = Upgrade(run, service);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        string reviewId = presence.Write(run, Review(run, commit));
        EstateModel beforeClose = service.Session.Load();
        RecordEnvelope repository = beforeClose.ById[run.Resource];
        RecordEnvelope review = beforeClose.ById[reviewId];
        string closeId = presence.Write(run, ClosingRequest(run, request) with
        {
            At = RecordParser.FormatTimestamp(review.AtTime.AddSeconds(2)),
        });
        RecordEnvelope close = Assert.Single(OperatorRequests.Closures(service.Session.Load(), request));
        Assert.Equal(closeId, close.Id);

        // The other copy revised the same record before the close. The joined estate
        // keeps this copy's revision, which was recorded after the close.
        var operatorSigner = new StoreSigner(new FileKeyStore(VericairnHome.Path()), run.OperatorDevice);
        RecordEnvelope original = reviseReview ? review : repository;
        IRecordSigner revisionSigner = reviseReview ? presence : operatorSigner;
        RecordEnvelope kept = ReviseAt(close.AtTime.AddSeconds(1));
        RecordEnvelope withdrawn = ReviseAt(close.AtTime.AddSeconds(-1));
        run.Estate.SetClock(kept.AtTime);
        run.Estate.Add("reconciliation", run.Estate.OperatorId,
            $$"""{"kept":"{{kept.Id}}","withdrawn":["{{withdrawn.Id}}"],"note":"Keep this copy's revision."}""",
            original.Reference, signer: operatorSigner);

        EstateModel joined = service.Session.Load();
        Assert.Equal(kept.Id, joined.Latest(original).Id);
        Assert.False(joined.Findings.HasErrors, string.Join('\n', joined.Findings));
        Assert.Equal(close.Reference, Assert.Single(OperatorRequests.Closures(joined, request)).Reference);
        Assert.Equal(review.Reference, Assert.Single(RepositoryInstructionReview.Passing(joined, repository, close)).Review.Reference);
        Assert.DoesNotContain(RepositoryInstructionReview.Passing(joined, joined.Latest(repository)),
            passing => passing.Review.Id == review.Id);

        RecordWritten later = RunEstate.Ok(service.NewRecord(new("work-order", run.Estate.OperatorId, RunEstate.Json("""
            {"key":"W-2","kind":"ordinary","title":"Document the widget","intent":"Document the widget.","scope":["widget guide"],
             "exitQuestion":"Does the guide describe the widget?","inputs":[],"deliverables":["widget guide"]}
            """))));
        Assert.Contains(service.Session.Load().OfType("work-order"), order => order.Id == later.Id);

        RecordEnvelope ReviseAt(DateTimeOffset at)
        {
            run.Estate.SetClock(at.AddSeconds(-1));
            return run.Estate.Add(original.Type, original.By, original.Body.GetRawText(),
                original.Subject, original.Id, signer: revisionSigner);
        }
    }

    [Fact]
    public void TheExactInventoryCanCloseAfterTheRepositoryResourceIsResaved()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = Wire(run, fixture, client);
        RecordEnvelope request = Upgrade(run, service);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");

        presence.Write(run, Review(run, commit));
        Assert.True(InstructionReviewUpgrade.Settled(run.Estate.Load(), request));
        RecordEnvelope resource = run.Estate.Load().ById[run.Resource];
        RunEstate.Ok(service.NewRecord(new("resource", run.Estate.BuilderId, resource.Body, null, resource.Id)));
        Assert.False(InstructionReviewUpgrade.Settled(run.Estate.Load(), request));

        presence.Write(run, Review(run, commit));
        EstateModel model = run.Estate.Load();
        Assert.True(InstructionReviewUpgrade.Settled(model, request));
        Assert.Equal("settled", Assert.Single(OperatorRequests.WaitingOf(model, run.Estate.OperatorId, DateTimeOffset.UtcNow).Withdrawn).State);
        Close(run, presence, request);

        resource = run.Estate.Load().Latest(resource);
        RunEstate.Ok(service.NewRecord(new("resource", run.Estate.BuilderId, resource.Body, null, resource.Id)));
        model = service.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Single(OperatorRequests.Closures(model, request));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARequestWithoutLocalReviewReceiptsWaitsInTheQueueAndEstateCheck(bool legacyRun)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: legacyRun ? 2 : 3);
        if (legacyRun)
        {
            RunResponse earlier = Start(run, "legacy");
            Assert.True(earlier.Ok, earlier.Message);
            Assert.Equal("observed-success", run.Settled(earlier.Run).Status);
        }
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        using var fixture = new PublishedReleaseFixture("0.9.5");
        using var client = new HttpClient(fixture);
        EstateService service = Wire(run, fixture, client);
        RecordEnvelope request = Upgrade(run, service);
        if (legacyRun)
        {
            run.Reopen();
            service = Wire(run, fixture, client);
        }
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        presence.Write(run, Review(run, commit));

        EstateModel model = run.Estate.Load();
        Assert.Equal(!legacyRun, InstructionReviewUpgrade.Settled(model, request));
        Assert.Equal(legacyRun, EstateChecks.Run(model).Any(finding => finding.Code == "instructions.repository"));
        string receipts = ExposureReceiptFiles.DirectoryFor(VericairnHome.Path(), model.Manifest!.Estate);
        string hidden = receipts + ".parked";
        Directory.Move(receipts, hidden);
        try
        {
            model = run.Estate.Load();
            Assert.False(InstructionReviewUpgrade.Settled(model, request));
            Assert.Equal(request.Id, Assert.Single(OperatorRequests.Open(model)).Id);
            Assert.Contains("Waiting on a local write receipt", OperatorRequests.RenderText(model), StringComparison.Ordinal);
            Assert.Equal("waiting", OperatorRequests.Derive(model)["delivered"]![0]!["state"]!.GetValue<string>());
            var findings = EstateChecks.Run(model);
            Assert.Equal(legacyRun, findings.Any(finding => finding.Code == "instructions.repository"));
            Assert.Contains(findings, finding => finding.Code == "instructions.upgrade-receipt"
                && finding.Location == $"operator-request:{request.Id}");

            // The portable record check accepts this exact review without receipts. Only the storing
            // runtime can refuse writing a new closure because this machine lacks the receipt.
            Assert.True(InstructionReviewUpgrade.Settled(model, request, before: null,
                review => RepositoryInstructionReview.HasReviewForCheck(model, review)));
            WriteOutcome refused = service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash));
            Assert.False(refused.Ok);
            Assert.Contains("local write receipt", refused.Problem!.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Close on the machine that stored the review, or sign the review again here.", refused.Problem.Message, StringComparison.Ordinal);
            Assert.Empty(OperatorRequests.Closures(service.Session.Load(), request));
        }
        finally { Directory.Move(hidden, receipts); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReviewRefusalNamesTheOrdinaryRunAndHowToReconcileIt(bool hideRunReceipt)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(presence.DeviceId, "macos-secure-enclave")], []);
        try
        {
            RunResponse earlier = Start(run, "ordinary");
            Assert.True(earlier.Ok, earlier.Message);
            Assert.Equal("observed-success", run.Settled(earlier.Run).Status);
            string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
            using var fixture = new PublishedReleaseFixture("0.9.5");
            using var client = new HttpClient(fixture);
            EstateService service = Wire(run, fixture, client);
            RecordEnvelope request = Upgrade(run, service);
            presence.Write(run, Review(run, commit));

            if (hideRunReceipt)
            {
                EstateModel model = run.Estate.Load();
                string path = ExposureReceiptFiles.PathFor(VericairnHome.Path(), model.Manifest!.Estate, model.ById[earlier.Run!])!;
                File.Move(path, path + ".parked");
            }

            string cause = hideRunReceipt ? "is missing local write receipts" : "remains open for exposure accounting";
            WriteOutcome closed = service.OperatorRequestDone(request.Id, new(run.Estate.OperatorId, request.ComputedHash));
            Assert.False(closed.Ok);
            AssertRunRemedy(closed.Problem!.Message);

            RunResponse refused = Start(run, "must-review-again");
            Assert.Equal("operation.exposure", refused.Problem?.Code);
            AssertRunRemedy(refused.Message);

            void AssertRunRemedy(string message)
            {
                Assert.Contains($"Run {earlier.Run} ", message, StringComparison.Ordinal);
                Assert.Contains(cause, message, StringComparison.Ordinal);
                Assert.Contains("vericairn run reconcile --settled --check", message, StringComparison.Ordinal);
                Assert.Contains("On the runtime's Mac with the Secure Enclave helper, use vericairn run reconcile --settled with an admitted device that verifies presence, "
                    + "created there without pairing using devices create after the runs started and unlisted by every open unconfined run.", message, StringComparison.Ordinal);
                Assert.Contains("For the SDK, authenticate as a paired request device for the same person and use DeviceSignedRecords.ReconcileRunsWithPresenceAsync "
                    + "to sign with that same locally enrolled presence device.", message, StringComparison.Ordinal);
                Assert.Contains("The SDK also accepts a verified Android presence signature for either form of reconciliation "
                    + "when no open unconfined run lists the device.", message, StringComparison.Ordinal);
                Assert.Contains("Reconciliation in the Remote app is planned under REMOTE-13.", message, StringComparison.Ordinal);
                Assert.Contains("On Linux and Windows, devices create cannot create a presence device.", message, StringComparison.Ordinal);
            }
        }
        finally { MachineDeviceInventory.NativeSource.Value = previousInventory; }
    }

    private static void Reconcile(RunEstate run, EstateService service, RunExposureJourneyTests.PresenceDevice presence, string runId)
    {
        RunReconcileResponse preview = service.RunReconcile(new());
        RunReconcileItem legacy = Assert.Single(preview.Runs);
        Assert.Equal(runId, legacy.Run);
        string requester = EstateModel.BodyString(run.Estate.Load().ById[run.OperatorDevice], "publicKey")!;
        using (service.ForDeviceRequest(run.OperatorDevice, requester))
        {
            RunReconcileResponse prepared = service.RunReconcile(new(preview.By, [legacy.Settlement]) { PresenceDevice = presence.DeviceId });
            Assert.True(prepared.Ok, prepared.Problem?.Message);
            RecordPrepared plan = Assert.IsType<RecordPrepared>(prepared.Prepared);
            string signature = presence.Sign(RecordSigning.Digest(plan.Hash)).Signature;
            RunEstate.Ok(service.NewSignedRecord(new(plan.Plan, signature) { Device = presence.DeviceId }));
        }
    }

    private static NewRecordRequest Review(RunEstate run, string commit)
    {
        EstateModel model = run.Estate.Load();
        RecordEnvelope resource = model.Latest(model.ById[run.Resource]);
        return new("review", run.Estate.OperatorId, RunEstate.Json($$"""
            {"independence":"self","outcome":"pass","summary":"Read the exact instructions.","findings":[],
             "files":[{"path":"AGENTS.md","hash":"{{RepositoryInstructionAdmissionTests.Hash(Instruction)}}","commit":"{{commit}}"}]}
            """), $"resource:{resource.Id}:{resource.ComputedHash}");
    }

    private static RunResponse Start(RunEstate run, string name)
    {
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try { return run.Start("generic", "generic", run.Report(name), branch: "work/" + name); }
        finally { restore(); }
    }

    private static RecordEnvelope Upgrade(RunEstate run, EstateService service)
    {
        var (plan, problem) = service.Upgrade(new("0.9.5", run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(problem);
        Assert.True(plan!.Applied);
        return Assert.Single(run.Estate.Load().OfType("operator-request"));
    }

    private static void Close(RunEstate run, RunExposureJourneyTests.PresenceDevice presence, RecordEnvelope request)
    {
        string closed = presence.Write(run, ClosingRequest(run, request));
        EstateModel model = run.Service.Session.Load();
        Assert.True(RunAdmissionServiceTests.Admission(run, new object()).Origins(model).CanCut(model.ById[closed]));
    }

    private static NewRecordRequest ClosingRequest(RunEstate run, RecordEnvelope request) =>
        new("operator-request-close", run.Estate.OperatorId, RunEstate.Json("""{"outcome":"done"}"""),
            $"operator-request:{request.Id}:{request.ComputedHash}");

    private static EstateService Wire(RunEstate run, PublishedReleaseFixture fixture, HttpClient client)
    {
        EstateService service = run.Service;
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = fixture.Build;
        service.DependencyPlatform = "linux-x64";
        return service;
    }
}
