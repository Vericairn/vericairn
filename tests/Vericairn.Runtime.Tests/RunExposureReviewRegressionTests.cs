// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using PresenceDevice = Vericairn.Runtime.Tests.RunExposureJourneyTests.PresenceDevice;

namespace Vericairn.Runtime.Tests;

public sealed class RunExposureReviewRegressionTests(ITestOutputHelper output)
{
    private static RunAdmissionService Admission(RunEstate run) =>
        (RunAdmissionService)typeof(EstateService).GetField("runAdmission", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(run.Service)!;

    private static string WriteRepository(RunEstate run, string title)
    {
        WriteOutcome written = run.Service.NewRecord(Repository(run));
        Assert.True(written.Ok, $"{title}: {written.Problem?.Message} {string.Join(" | ", written.Problem?.Findings.Select(f => f.Message) ?? [])}");
        return written.Written!.Id;
    }

    private static NewRecordRequest Repository(RunEstate run, string? id = null)
    {
        string name = "probe-" + Ulid.NewUlid().Value.ToLowerInvariant();
        return new("resource", run.Estate.OperatorId,
            RunEstate.Json($$"""{"kind":"repository","name":"{{name}}","role":"A probe.","location":{"rootCommit":"{{new string('a', 40)}}"},"visibility":"private"}"""), Id: id);
    }

    private string[] Of(RunEstate run, string id)
    {
        EstateModel model = run.Service.Session.Load();
        RecordEnvelope record = model.ById[id];
        string[] found = Admission(run).Origins(model).Of(record).Select(o => $"{o.Source} holds={o.Holds} reads={o.Reads} unknown={o.Unknown}").ToArray();
        output.WriteLine($"{id} signatures={record.Signatures.Count} origins=[{string.Join("; ", found)}] canCut-blocked={found.Length > 0}");
        return found;
    }

    [Fact]
    public void AnUpgradePreservesUnknownOriginsAndLaterWritesUseReconciliation()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var unlisted = new PresenceDevice(run, "macos", "macos-secure-enclave");
        using var legacyPhone = new PresenceDevice(run, "ios", "ios-secure-enclave");
        AgentRuns.Run example = ExampleRun(run);
        JsonObject body = IntentListingTheOperator(run, example);
        body["execution"]!.AsObject().Remove("exposure");
        run.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-1));
        var operatorFile = new StoreSigner(new FileKeyStore(VericairnHome.Path()), run.OperatorDevice);
        // These writes bypass the new service boundary so the legacy operation has no machine receipt.
        RecordEnvelope intent = run.Estate.Add("operation", run.Estate.OperatorId, body.ToJsonString(), example.Intent.Subject, signer: operatorFile);
        Cancel(body);
        RecordEnvelope terminal = run.Estate.Add("operation", run.Estate.OperatorId, body.ToJsonString(), intent.Subject, intent.Id, signer: operatorFile);
        Directory.Delete(Receipts(run), recursive: true);

        EstateModel model = run.Service.Session.Load();
        RecordEnvelope order = WorkView.FindOrder(model, "W-1")!;
        RecordEnvelope goal = model.Latest(model.ById[run.Goal]);
        ExposureOrigins origins = Admission(run).Origins(model);
        Assert.Contains(origins.Of(order), origin => origin.Run?.Id == intent.Id && origin.Reads && origin.Unknown);
        Assert.Contains(origins.Of(goal), origin => origin.Run?.Id == intent.Id && origin.Reads && origin.Unknown);
        Assert.Null(origins.Cut(order));
        Assert.NotEmpty(Of(run, WriteRepository(run, "after only the legacy terminal signed by a file key")));

        // A presence-signed reconciliation without a local receipt stands on its exact signed revision.
        body["reconciliation"] = "I inspected this run and confirmed that its boundary has stopped.";
        run.Service.PreparedClock = new SteppedClock(terminal.AtTime.AddSeconds(1));
        string subject = $"assignment:{intent.Subject!.Id}:{intent.Subject.Hash}";
        string claimedId = legacyPhone.Write(run, new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body), subject, terminal.Id));
        Assert.NotEmpty(Of(run, WriteRepository(run, "after a legacy phone's unverified presence claim")));
        string reconciledId = unlisted.Write(run, new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body), subject, claimedId));
        RecordEnvelope reconciled = run.Service.Session.Load().ById[reconciledId];
        Directory.Delete(Path.Combine(Receipts(run), reconciledId[..2], reconciledId), recursive: true);
        string after = WriteRepository(run, "after the reconciled legacy run");
        Assert.Empty(Of(run, after));
        RecordEnvelope written = run.Service.Session.Load().ById[after];
        var receipt = Assert.IsType<ExposureWriteReceipts.Receipt>(ExposureWriteReceipts.Read(run.Service.Session.Home, run.Service.Session.Manifest.Estate, written));
        Assert.Contains(reconciled.Reference, receipt.Settlements);
        Assert.NotEmpty(Of(run, order.Id));

        const string review = """{"independence":"self","outcome":"pass","summary":"The run's reconciliation was read.","findings":[]}""";
        RecordEnvelope pinned = run.Estate.Add("review", run.Estate.OperatorId, review, reconciled.Reference, signer: operatorFile);
        Assert.Empty(Of(run, pinned.Id));
    }

    [Fact]
    public void APreExposureSettlementWithARecordedGoneProcessEntersTheBatchWithoutAnExitReceipt()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        AgentRuns.Run fixture = ExampleRun(run);
        var observed = Assert.IsType<RunObservedState>(new RunDirectory(run.Service.Session.Manifest.Estate, fixture.Id).Read());
        JsonObject body = IntentListingTheOperator(run, fixture);
        body["execution"]!.AsObject().Remove("exposure");
        run.Estate.SetClock(DateTimeOffset.UtcNow);
        var operatorFile = new StoreSigner(new FileKeyStore(VericairnHome.Path()), run.OperatorDevice);
        RecordEnvelope intent = run.Estate.Add("operation", run.Estate.OperatorId, body.ToJsonString(), fixture.Intent.Subject, signer: operatorFile);
        Cancel(body);
        RecordEnvelope terminal = run.Estate.Add("operation", run.Estate.OperatorId, body.ToJsonString(), intent.Subject, intent.Id, signer: operatorFile);

        observed.Run = intent.Id;
        // The historical worker kept the PID and launch second.
        observed.ProcessStartedUtcTicks = null;
        observed.ProcessStartedBootTicks = null;
        observed.LinuxBootId = null;
        var directory = new RunDirectory(run.Service.Session.Manifest.Estate, intent.Id);
        directory.Create();
        directory.Write(observed);
        Assert.Null(ExposureWriteReceipts.Read(run.Service.Session.Home, run.Service.Session.Manifest.Estate, terminal));

        RunReconcileItem legacy = Assert.Single(run.Service.RunReconcile(new()).Runs, item => item.Run == intent.Id);
        Assert.Equal(terminal.Reference.ToString(), legacy.Settlement);
        Assert.Equal(run.Estate.OperatorId, legacy.ObservedBy);
        Assert.Equal("gone", legacy.Liveness);
    }

    [Fact]
    public void PerRunReconciliationRefusesADeviceListedByAnotherOpenRun()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var device = new PresenceDevice(run, "macos", "macos-secure-enclave");
        AgentRuns.Run fixture = ExampleRun(run);
        JsonObject target = IntentListingTheOperator(run, fixture);
        string subject = $"assignment:{fixture.Intent.Subject!.Id}:{fixture.Intent.Subject.Hash}";
        RecordWritten first = RunEstate.Ok(run.Service.NewRecord(new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(target), subject)));

        Cancel(target);
        RecordWritten terminal = RunEstate.Ok(run.Service.NewRecord(new("operation", run.Estate.OperatorId,
            JsonSerializer.SerializeToElement(target), subject, first.Id)));

        JsonObject listing = IntentListingTheOperator(run, fixture);
        listing["identity"] = "agent-run:other-fixture";
        listing["execution"]!["exposure"]!["listedDevices"] = new JsonArray(device.DeviceId);
        listing["execution"]!["exposure"]!["machineDevices"] = new JsonArray(device.DeviceId);
        RecordWritten second = RunEstate.Ok(run.Service.NewRecord(new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(listing), subject)));
        ExposureOrigins before = Admission(run).Origins(run.Service.Session.Load());
        Assert.False(before.ListsDevice(first.Id, device.DeviceId));
        Assert.True(before.ListsDevice(second.Id, device.DeviceId));

        target["reconciliation"] = "I confirmed this run was never dispatched.";
        run.Estate.SetClock(DateTimeOffset.UtcNow);
        var request = new NewRecordRequest("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(target), subject, terminal.Id);
        using (run.Service.ForDeviceRequest(device.DeviceId, EstateModel.BodyString(run.Service.Session.Load().ById[device.DeviceId], "publicKey")!))
        {
            RecordPrepared plan = Assert.IsType<RecordPrepared>(run.Service.PrepareRecord(request).Prepared);
            RecordSignature signature = device.Sign(RecordSigning.Digest(plan.Hash));
            WriteOutcome refused = run.Service.NewSignedRecord(new(plan.Plan, signature.Signature));
            Assert.Equal("run.reconcile-device", refused.Problem?.Code);
        }

        // An imported signature still gets the same listing judgment without this machine's stamps.
        run.Estate.Add("operation", run.Estate.OperatorId, target.ToJsonString(), fixture.Intent.Subject, terminal.Id, signer: device);
        EstateModel model = run.Service.Session.Load();
        var reader = new ExposureOrigins(model, _ => null, reportedPresence: entry => run.Service.ReportedPresence(model, entry));
        Assert.True(reader.IsOpenReadingRun(first.Id));
        Assert.True(reader.IsOpenReadingRun(second.Id));
    }

    private static string Receipts(RunEstate run) =>
        Path.Combine(run.Service.Session.Home, "estates", run.Service.Session.Manifest.Estate, "exposure-writes");

    private static AgentRuns.Run ExampleRun(RunEstate run)
    {
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try
        {
            RunResponse real = run.Start("generic", "generic", run.Report("real"));
            Assert.True(real.Ok, real.Message);
            run.Settled(real.Run);
            return AgentRuns.Find(run.Service.Session.Load(), real.Run)!;
        }
        finally { restore(); }
    }

    private static JsonObject IntentListingTheOperator(RunEstate run, AgentRuns.Run found)
    {
        var intentBody = JsonNode.Parse(found.Intent.Body.GetRawText())!.AsObject();
        intentBody["identity"] = "agent-run:probe";
        var exposure = intentBody["execution"]!["exposure"]!.AsObject();
        exposure["listedDevices"] = new JsonArray(run.OperatorDevice);
        exposure["machineDevices"] = new JsonArray(run.OperatorDevice);
        intentBody["cap"]!["wallMinutes"] = 1;
        return intentBody;
    }

    private static void Cancel(JsonObject body)
    {
        body["status"] = "canceled";
        body["observed"] = new JsonObject { ["summary"] = "Cancelled before dispatch.", ["at"] = "2026-11-27T00:00:00Z" };
    }

    private void ReadingRunListingTheOperator(RunEstate run, SteppedClock? clock)
    {
        using var unlisted = new PresenceDevice(run, "macos", "macos-secure-enclave");
        AgentRuns.Run example = ExampleRun(run);
        JsonObject body = IntentListingTheOperator(run, example);
        string subject = $"assignment:{example.Intent.Subject!.Id}:{example.Intent.Subject.Hash}";
        RecordWritten intent = RunEstate.Ok(run.Service.NewRecord(new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body), subject)));
        run.Service.DeriveEvents();
        clock?.Advance(TimeSpan.FromMinutes(1));
        string during = WriteRepository(run, "during the reading run");
        Assert.NotEmpty(Of(run, during));
        clock?.Advance(TimeSpan.FromMinutes(1));
        Cancel(body);
        body["reconciliation"] = "I confirmed this run was never dispatched.";
        unlisted.Write(run, new("operation", run.Estate.OperatorId, JsonSerializer.SerializeToElement(body), subject, intent.Id));
        run.Service.DeriveEvents();
        clock?.Advance(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void ASettledReadingRunStaysClosedAfterJournalRetention()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        var clock = new SteppedClock(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        run.Service.EnableEvents(Path.Combine(run.Scratch, "live"), clock);
        run.Service.DeriveEvents();
        ReadingRunListingTheOperator(run, clock);
        string soon = WriteRepository(run, "a minute after settlement");
        run.Service.DeriveEvents();
        Assert.Empty(Of(run, soon));

        clock.Advance(TimeSpan.FromDays(8));
        WriteRepository(run, "eight days later, first");
        run.Service.DeriveEvents();
        clock.Advance(TimeSpan.FromMinutes(1));
        string late = WriteRepository(run, "eight days later, second");
        run.Service.DeriveEvents();
        Assert.Empty(Of(run, late));
        Assert.Empty(Of(run, soon));
    }

    [Fact]
    public void AnEmbeddedReadingRunClosesAtSettlement()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        ReadingRunListingTheOperator(run, null);
        string after = WriteRepository(run, "after settlement, no daemon journal");
        Assert.Empty(Of(run, after));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReceiptFailureRefusesTheNamedRecordAndItCanBeRetried(bool damageClock)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        ReadingRunListingTheOperator(run, null);
        Assert.Empty(Of(run, WriteRepository(run, "with writable receipts")));
        string id = Ulid.NewUlid().Value;
        NewRecordRequest request = Repository(run, id);
        string clock = Path.Combine(Receipts(run), "clock");
        string collision = Path.Combine(Receipts(run), id[..2], id);
        byte[] beforeDamage = File.ReadAllBytes(clock);
        File.WriteAllBytes(damageClock ? clock : collision, [1, 2, 3]);

        WriteOutcome refused = run.Service.NewRecord(request);

        Assert.False(refused.Ok);
        Assert.Contains($"exposure write receipt for record {id}", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.False(run.Service.Session.Load().ById.ContainsKey(id));

        if (damageClock) File.WriteAllBytes(clock, beforeDamage);
        else File.Delete(collision);
        RecordWritten retry = RunEstate.Ok(run.Service.NewRecord(request));
        Assert.Equal(id, retry.Id);
        Assert.Empty(Of(run, id));
    }

    [Fact]
    public void TheGuardRefusesAnUnrecordedFileKeyPlantedInTheActiveHome()
    {
        using var run = new RunEstate(recordFormat: 3);
        // A key file for a device this estate does not record and the new inventory never saw: another estate's person's key made
        // before the upgrade, or copied or recovered onto the machine. It sits in the same owner-only keys directory.
        string foreign = Vericairn.Records.Identity.Ulid.NewUlid().Value;
        var store = new Vericairn.Records.Signing.FileKeyStore(Vericairn.Records.Signing.VericairnHome.Path());
        store.Create(foreign);
        try
        {
            var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
                Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("foreign")) });
            RunResponse? refused = RunAdmissionServiceTests.Admission(run, new object()).Prepare(request, null, out var admitted, out _, out _);
            Assert.NotNull(refused);
            Assert.False(refused.Ok);
            Assert.Contains(foreign, refused.Message, StringComparison.Ordinal);
            Assert.Null(admitted);
        }
        finally { store.Remove(foreign); }
    }

    [Fact]
    public void AWorkOrderReviewBindsTheRenderingRatherThanTheSubjectHash()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var reviewer = new PresenceDevice(run, "macos", "macos-secure-enclave");
        RecordEnvelope order = WorkView.FindOrder(run.Service.Session.Load(), "W-1")!;
        string id = reviewer.Write(run, new("review", run.Estate.OperatorId, RunEstate.Json("""
            {"independence":"self","outcome":"pass","summary":"A person read this exact work order.","findings":[]}
            """), $"work-order:{order.Id}:{order.ComputedHash}"));

        EstateModel model = run.Service.Session.Load();
        RecordEnvelope review = model.ById[id];
        string hash = Assert.IsType<string>(EstateModel.BodyString(review, "renderedHash"));
        Assert.NotEqual(order.ComputedHash, hash);
        Assert.True(Admission(run).Origins(model).CanCut(review));
    }
}
