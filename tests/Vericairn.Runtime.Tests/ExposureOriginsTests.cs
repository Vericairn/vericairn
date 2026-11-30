// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ExposureOriginsTests
{
    [Fact]
    public void SignaturesFollowTheObservedIntervalAndStayOutsideDerivedWhenTheRunNeverSettles()
    {
        using var estate = new TestEstate(recordFormat: 3);
        IRecordSigner reconciler = Reconciler(estate);
        string device = Ulid.NewUlid().Value;
        string unlisted = Ulid.NewUlid().Value;
        string runDevice = Ulid.NewUlid().Value;
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$"""{"action":"agent-run","status":"not-started","target":{"principal":"{{estate.BuilderId}}"},"execution":{"exposure":{"listedDevices":["{{device}}"],"runDevice":"{{runDevice}}","facts":[{"kind":"holds","state":"present"},{"kind":"reads","state":"present"}]} } }""", signer: reconciler);
        RecordEnvelope settlement = Record("operation", estate.OperatorId, """{"action":"agent-run","status":"known-failure","reconciliation":"Confirmed exit."}""", previous: intent.Id, signer: reconciler);
        RecordEnvelope before = Record("decision", estate.OperatorId, "{}", device: device);
        RecordEnvelope concurrent = Record("decision", estate.OperatorId, "{}", device: device);
        RecordEnvelope after = Record("decision", estate.OperatorId, "{}", device: device);
        RecordEnvelope unknownTime = Record("decision", estate.OperatorId, "{}", device: device);
        RecordEnvelope other = Record("decision", estate.OperatorId, "{}", device: unlisted);
        RecordEnvelope agent = Record("decision", estate.BuilderId, "{}", device: runDevice);
        var stamps = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            [before.Id] = 9, [intent.Id] = 10, [concurrent.Id] = 11, [other.Id] = 11, [agent.Id] = 11, [settlement.Id] = 12, [after.Id] = 13,
        };
        long? Observed(RecordEnvelope record) => stamps.TryGetValue(record.Id, out long stamp) ? stamp : null;
        var origins = new ExposureOrigins(Model(estate, intent, settlement, before, concurrent, after, unknownTime, other, agent), Observed,
            reportedPresence: _ => "required");
        Assert.Empty(origins.Of(before));
        Assert.True(Assert.Single(origins.Of(concurrent)).Reads);
        Assert.True(Assert.Single(origins.Of(unknownTime)).Reads);
        Assert.Empty(origins.Of(after));
        Assert.Empty(origins.Of(other));
        Assert.Contains(origins.Of(agent), origin => origin.Reads && origin.Run?.Id == intent.Id);
        Assert.Contains(origins.Of(agent), origin => origin.Reads && origin.Unknown);

        var open = new ExposureOrigins(Model(estate, intent, after), Observed);
        Assert.True(Assert.Single(open.Of(after)).Reads);
    }

    [Fact]
    public void ExactRecordPinsBoundALegacyIntervalWithoutLocalTimestamps()
    {
        using var estate = new TestEstate(recordFormat: 3);
        IRecordSigner reconciler = Reconciler(estate);
        string device = Ulid.NewUlid().Value;
        RecordEnvelope before = Record("decision", estate.OperatorId, "{}", device: device);
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$"""{"action":"agent-run","status":"not-started","target":{"principal":"{{estate.BuilderId}}"} }""",
            subject: before.Reference, signer: reconciler);
        RecordEnvelope settlement = Record("operation", estate.OperatorId, """{"action":"agent-run","status":"canceled","reconciliation":"Confirmed exit."}""", previous: intent.Id, signer: reconciler);
        RecordEnvelope after = Record("decision", estate.OperatorId, "{}", device: device, subject: settlement.Reference);
        RecordEnvelope omittedHash = Record("decision", estate.OperatorId, "{}", device: device, subject: settlement.Reference with { Hash = null });
        RecordEnvelope unrelated = Record("decision", estate.OperatorId, "{}", device: device, at: "2030-01-01T00:00:00Z");
        var origins = new ExposureOrigins(Model(estate, intent, settlement, before, after, omittedHash, unrelated), _ => null,
            reportedPresence: _ => "required");

        Assert.Empty(origins.Of(before));
        Assert.Empty(origins.Of(after));
        Assert.True(Assert.Single(origins.Of(omittedHash)).Unknown);
        Assert.True(Assert.Single(origins.Of(unrelated)).Unknown);
    }

    [Fact]
    public void AnUnobservedSettlementAlreadyKnownAtWriteBoundsOnlyItsExactRevision()
    {
        using var estate = new TestEstate(recordFormat: 3);
        IRecordSigner reconciler = Reconciler(estate);
        string device = Ulid.NewUlid().Value;
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$"""{"action":"agent-run","status":"not-started","target":{"principal":"{{estate.BuilderId}}"} }""", signer: reconciler);
        RecordEnvelope settlement = Record("operation", estate.OperatorId, """{"action":"agent-run","status":"canceled","reconciliation":"Confirmed exit."}""", previous: intent.Id, signer: reconciler);
        RecordEnvelope after = Record("decision", estate.OperatorId, "{}", device: device);
        var writing = new ExposureOrigins(Model(estate, intent, settlement), _ => null, reportedPresence: _ => "required");
        IReadOnlyList<RecordReference> seen = writing.SettlementsAtWrite(after, 11);

        Assert.Equal(settlement.Reference, Assert.Single(seen));
        var reader = new ExposureOrigins(Model(estate, intent, settlement, after), _ => null, reportedPresence: _ => "required")
        {
            SettlementsSeenAtWrite = _ => seen,
        };
        Assert.Empty(reader.Of(after));

        RecordEnvelope changed = Record("operation", estate.OperatorId,
            """{"action":"agent-run","status":"canceled","observed":{"summary":"Different terminal bytes."}}""",
            id: settlement.Id, previous: intent.Id);
        var otherReader = new ExposureOrigins(Model(estate, intent, changed, after), _ => null)
        {
            SettlementsSeenAtWrite = _ => seen,
        };
        Assert.True(Assert.Single(otherReader.Of(after)).Unknown);
    }

    [Theory]
    [InlineData("present", true)]
    [InlineData("absent", false)]
    public void AnObservedExitWithoutRecordedConfinementNeedsReconciliation(string reads, bool reading)
    {
        using var estate = new TestEstate(recordFormat: 3);
        IRecordSigner worker = Reconciler(estate);
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$$$"""
            {"action":"agent-run","status":"not-started","target":{"principal":"{{{{estate.BuilderId}}}}"},
             "execution":{"exposure":{"listedDevices":[],"facts":[{"kind":"reads","state":"{{{{reads}}}}"}]}}}
            """, signer: worker);
        RecordEnvelope settlement = Record("operation", estate.OperatorId,
            """{"action":"agent-run","status":"known-failure","observed":{"summary":"The worker observed the exit."}}""",
            previous: intent.Id, signer: worker);
        var origins = new ExposureOrigins(Model(estate, intent, settlement), _ => null,
            record => record == settlement ? intent.Reference : null, _ => "required");

        Assert.Equal(reading, origins.IsOpenReadingRun(intent.Id));
        Assert.Equal(1, origins.OpenRuns);
        Assert.Equal(intent.Id, Assert.Single(origins.TerminalUnconfinedRuns()).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRunDeviceCannotWitnessAConfinedExit(bool runIsSigner)
    {
        using var estate = new TestEstate(recordFormat: 3);
        StoreSigner worker = Reconciler(estate);
        RecordEnvelope qualification = Qualification(estate);
        string runDevice = runIsSigner ? worker.DeviceId : Ulid.NewUlid().Value;
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$$$"""
            {"action":"agent-run","status":"not-started","target":{"principal":"{{{{estate.BuilderId}}}}"},
             "execution":{"exposure":{"listedDevices":[],"runDevice":"{{{{runDevice}}}}","facts":[{"kind":"reads","state":"present"}]},
                          "confinement":{"record":"{{{{qualification.Id}}}}","hash":"{{{{qualification.ComputedHash}}}}"}}}
            """, signer: worker);
        RecordEnvelope settlement = Record("operation", estate.OperatorId,
            """{"action":"agent-run","status":"known-failure","observed":{"summary":"The worker observed the exit."}}""",
            previous: intent.Id, signer: worker);
        var origins = new ExposureOrigins(Model(estate, qualification, intent, settlement), _ => null,
            record => record == settlement ? intent.Reference : null, _ => "required");

        Assert.Equal(runIsSigner, origins.IsOpenReadingRun(intent.Id));
        Assert.Empty(origins.TerminalUnconfinedRuns());
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void AConfinedExitRequiresAnExitReceiptAndTheIntentAuthor(bool receipt, bool differentAuthor, bool open)
    {
        using var estate = new TestEstate(recordFormat: 3);
        StoreSigner worker = Reconciler(estate);
        RecordEnvelope qualification = Qualification(estate);
        RecordEnvelope intent = Record("operation", differentAuthor ? estate.BuilderId : estate.OperatorId,
            $$$$"""
            {"action":"agent-run","status":"not-started","target":{"principal":"{{{{estate.BuilderId}}}}"},
             "execution":{"exposure":{"listedDevices":[],"facts":[{"kind":"reads","state":"present"}]},
                          "confinement":{"record":"{{{{qualification.Id}}}}","hash":"{{{{qualification.ComputedHash}}}}"}}}
            """, signer: worker);
        RecordEnvelope terminal = Record("operation", estate.OperatorId,
            """{"action":"agent-run","status":"known-failure","observed":{"summary":"The worker observed the exit."}}""",
            previous: intent.Id, signer: worker);
        EstateModel model = Model(estate, qualification, intent, terminal);
        Assert.True(SignatureChecks.IsAuthentic(model, terminal));
        var origins = new ExposureOrigins(model, _ => null, record => receipt && record == terminal ? intent.Reference : null);

        // In the mismatched-author row the candidate has the intent's key and exit receipt. Only the author check rejects it.
        Assert.Equal(open, origins.IsOpenReadingRun(intent.Id));
    }

    [Theory]
    [InlineData("sockets")]
    [InlineData("cli")]
    public void ReaderRestoresMachineDevicesWhenKeyCustodyIsBlockedButLocalSigningRemains(string channel)
    {
        using var estate = new TestEstate(recordFormat: 3);
        string device = Ulid.NewUlid().Value;
        RecordEnvelope qualification = Qualification(estate, channel);
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$$$"""
            {"action":"agent-run","status":"not-started","target":{"principal":"{{{{estate.BuilderId}}}}"},
             "execution":{"exposure":{"listedDevices":[],"machineDevices":["{{{{device}}}}"],"facts":[{"kind":"reads","state":"present"}]},
                          "confinement":{"record":"{{{{qualification.Id}}}}","hash":"{{{{qualification.ComputedHash}}}}"}}}
            """);
        var reader = new ExposureOrigins(Model(estate, qualification, intent), _ => null);
        Assert.True(reader.ListsDevice(intent.Id, device));
    }

    private static RecordEnvelope Qualification(TestEstate estate, string? reachable = null)
    {
        string platform = HarnessConfinementProbe.Platform;
        var body = new JsonObject
        {
            ["launcher"] = "fixture",
            ["version"] = "1.2.3",
            ["status"] = "qualified",
            ["probes"] = JsonSerializer.SerializeToNode(HarnessQualificationType.ProbeNames
                .ToDictionary(name => name, _ => ContentHash.Sha256([1]), StringComparer.Ordinal)),
        };
        body["confinement"] = HarnessConfinementRecord.Create(body, platform, HarnessConfinementRecord.Checks(platform)
            .ToDictionary(channel => channel, channel => channel == reachable ? "reachable" : "blocked", StringComparer.Ordinal));
        return Record("harness-qualification", estate.OperatorId, body.ToJsonString());
    }

    [Fact]
    public void TheReceiptClockHandlesForwardJumpsAndRefusesDamagedState()
    {
        using var estate = new TestEstate(recordFormat: 3);
        string home = Path.Combine(estate.Root, "local-state");
        string id = estate.Estate.Id;
        Assert.Equal(1000, ExposureWriteReceipts.NextStamp(home, id, 1000));
        Assert.Equal(1001, ExposureWriteReceipts.NextStamp(home, id, 500));
        Assert.Equal(1002, ExposureWriteReceipts.NextStamp(home, id, 500));
        Assert.Equal(9_000_000, ExposureWriteReceipts.NextStamp(home, id, 9_000_000));
        Assert.Equal(9_000_001, ExposureWriteReceipts.NextStamp(home, id, 2000));
        string path = Path.Combine(home, "estates", id, "exposure-writes", "clock");
        File.Delete(path);
        Assert.Equal(2001, ExposureWriteReceipts.NextStamp(home, id, 2001));
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.Null(ExposureWriteReceipts.NextStamp(home, id, 3000));
        Assert.Null(ExposureWriteReceipts.NextStamp(home, id, 4000));
    }

    [Fact]
    public void LocalWriteReceiptsKeepTheirOrderAcrossClockRollbackAndBindTheSignatures()
    {
        using var estate = new TestEstate(recordFormat: 3);
        string home = Path.Combine(estate.Root, "local-state");
        string id = estate.Estate.Id;
        RecordEnvelope review = Record("review", estate.OperatorId, "{}", device: Ulid.NewUlid().Value);
        RecordEnvelope resigned = Record("review", estate.OperatorId, "{}", device: Ulid.NewUlid().Value, id: review.Id);
        Assert.Equal(review.ComputedHash, resigned.ComputedHash);

        long first = Assert.IsType<long>(ExposureWriteReceipts.NextStamp(home, id, 100));
        ExposureWriteReceipts.Remember(home, id, review, new(first, [], []));
        long second = Assert.IsType<long>(ExposureWriteReceipts.NextStamp(home, id, 100));
        long third = Assert.IsType<long>(ExposureWriteReceipts.NextStamp(home, id, 90));

        Assert.True(first < second && second < third);
        Assert.Equal(first, ExposureWriteReceipts.Read(home, id, review)?.Stamp);
        Assert.Null(ExposureWriteReceipts.Read(home, id, resigned));
    }

    [Theory]
    [InlineData(null, "operation.exposure-unknown")]
    [InlineData("write", "operation.exposure")]
    [InlineData("read", null)]
    public void CyclicPinsCarryOutsideTextAndOnlyWriteCredentialsSend(string? access, string? verdict)
    {
        using var estate = new TestEstate(recordFormat: 3);
        string assignmentId = Ulid.NewUlid().Value;
        string orderId = Ulid.NewUlid().Value;
        var credential = Record("credential-reference", estate.OperatorId, access is null ? "{}" : $$"""{"access":"{{access}}"}""");
        var outside = Record("observation", estate.OperatorId, """{"kind":"conversation"}""");
        var assignment = Record("assignment", estate.OperatorId,
            $$"""{"brief":{"sources":[{"type":"work-order","id":"{{orderId}}"},{"type":"credential-reference","id":"{{credential.Id}}","hash":"{{credential.ComputedHash}}"}]} }""",
            id: assignmentId);
        var order = Record("work-order", estate.OperatorId,
            $$"""{"inputs":[{"type":"assignment","id":"{{assignmentId}}"},{"type":"observation","id":"{{outside.Id}}","hash":"{{outside.ComputedHash}}"}]}""",
            id: orderId);
        EstateModel model = Model(estate, credential, outside, assignment, order);
        var exposure = new RunExposure();

        exposure.FromRecords(model, new ExposureOrigins(model, _ => null), false, false, assignment, order, null, default);

        Assert.True(exposure.Reads);
        Assert.Equal(verdict, exposure.Refusal?.Code);
        Assert.Contains(credential.Id, exposure.Document.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(outside.Id, exposure.Document.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordedRuleCarriesTheExactOutsideRecordTheRuleRead()
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope outside = Record("observation", estate.OperatorId, """{"kind":"conversation"}""");
        RecordEnvelope rule = Record("observation", estate.OperatorId,
            $$"""{"kind":"flow-decision","facts":{"read":["observation {{outside.Id}} {{outside.ComputedHash}}"]} }""");
        RecordEnvelope order = Record("work-order", estate.OperatorId, "{}");
        RecordEnvelope assignment = Record("assignment", estate.OperatorId,
            $$"""{"brief":{"sources":[{"type":"observation","id":"{{rule.Id}}","hash":"{{rule.ComputedHash}}"}]} }""");
        EstateModel model = Model(estate, outside, rule, order, assignment);
        var exposure = new RunExposure();

        exposure.FromRecords(model, new ExposureOrigins(model, _ => null), false, false, assignment, order, null, default);

        Assert.True(exposure.Reads);
        Assert.Contains(outside.ComputedHash, exposure.Document.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void APositiveWriteObservationCarriesForwardOnlyForItsExactRecordHash()
    {
        using var estate = new TestEstate(recordFormat: 3);
        string device = Ulid.NewUlid().Value;
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$"""{"action":"agent-run","status":"not-started","target":{"principal":"{{estate.BuilderId}}"},"execution":{"exposure":{"listedDevices":["{{device}}"],"facts":[{"kind":"holds","state":"present"},{"kind":"reads","state":"present"}]} } }""");
        RecordEnvelope original = Record("decision", estate.OperatorId, "{}", device: device);
        RecordEnvelope different = Record("decision", estate.OperatorId, """{"note":"Different bytes."}""", device: device, id: original.Id);
        var writing = new ExposureOrigins(Model(estate, intent), record => record.Id == intent.Id ? 10 : null);
        IReadOnlyList<ExposureOrigins.Evidence> evidence = writing.AtWrite(original);
        var reader = new ExposureOrigins(Model(estate, original), _ => null)
        {
            WrittenEvidence = record => ProgressExposure.WriteKey(record) == ProgressExposure.WriteKey(original) ? evidence : [],
        };

        Assert.Equal(intent.Reference.ToString(), Assert.Single(reader.Of(original)).Source);
        Assert.Empty(reader.Of(different));
    }

    private static EstateModel Model(TestEstate estate, params RecordEnvelope[] extra)
    {
        RecordEnvelope[] records = [.. estate.Load().CountingRecords, .. extra];
        return new EstateModel(estate.Root, records, records.ToDictionary(record => record.Id, StringComparer.Ordinal),
            extra.Where(record => record.Supersedes is not null).ToDictionary(record => record.Supersedes!, record => record.Id, StringComparer.Ordinal), new FindingList());
    }

    private static StoreSigner Reconciler(TestEstate estate)
    {
        string id = Ulid.NewUlid().Value;
        var keys = new RecordingCustody(Path.Combine(estate.Root, "fixture-keys"));
        string key = RecordSigning.EncodePublicKey(keys.Create(id));
        var signer = new StoreSigner(keys, id);
        string author = estate.OperatorId;
        RecordEnvelope device = estate.Add("device", author, $$"""
            {"principal":"{{author}}","name":"Fixture reconciler","platform":"macos","custody":"macos-secure-enclave",
             "algorithm":"ecdsa-p256-sha256","publicKey":"{{key}}","profiles":["embedded"],"presence":"required","purpose":"signing"}
            """, id: id, signer: signer);
        estate.Add("admission", author, $$"""{"principal":"{{author}}","status":"admitted","note":"The first authority."}""", device.Reference, signer: signer);
        return signer;
    }

    private static RecordEnvelope Record(string type, string author, string body, string? device = null, string? id = null, string? previous = null,
        RecordReference? subject = null, string at = "2026-11-01T00:00:00Z", IRecordSigner? signer = null)
    {
        // The tests inject local write times independently, with no signer or key store.
        using JsonDocument document = JsonDocument.Parse(body);
        string hash = ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(body));
        IReadOnlyList<RecordSignature> signatures = signer is not null ? [signer.Sign(RecordSigning.Digest(hash))]
            : device is null ? [] : [new RecordSignature("test-signature", device, "test-value")];
        return new RecordEnvelope(type, id ?? Ulid.NewUlid().Value, at, author, subject, previous, document.RootElement.Clone(), hash, hash, signatures, 3);
    }
}
