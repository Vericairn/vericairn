// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ExposureOriginsTests
{
    [Fact]
    public void SignaturesFollowTheObservedIntervalAndStayOutsideDerivedWhenTheRunNeverSettles()
    {
        using var estate = new TestEstate(recordFormat: 3);
        string device = Ulid.NewUlid().Value;
        string unlisted = Ulid.NewUlid().Value;
        string runDevice = Ulid.NewUlid().Value;
        RecordEnvelope intent = Record("operation", estate.OperatorId,
            $$"""{"action":"agent-run","status":"not-started","target":{"principal":"{{estate.BuilderId}}"},"execution":{"exposure":{"listedDevices":["{{device}}"],"runDevice":"{{runDevice}}","facts":[{"kind":"holds","state":"present"},{"kind":"reads","state":"present"}]} } }""");
        RecordEnvelope settlement = Record("operation", estate.OperatorId, """{"action":"agent-run","status":"known-failure"}""", previous: intent.Id);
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
        var origins = new ExposureOrigins(Model(estate, intent, settlement, before, concurrent, after, unknownTime, other, agent), Observed);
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
        IReadOnlyList<ExposureOrigins.Evidence> evidence = writing.AtWrite(original, 11);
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

    private static RecordEnvelope Record(string type, string author, string body, string? device = null, string? id = null, string? previous = null)
    {
        // All author times are identical. The test injects journal times independently, with no signer or key store.
        using JsonDocument document = JsonDocument.Parse(body);
        string hash = ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(body));
        return new RecordEnvelope(type, id ?? Ulid.NewUlid().Value, "2026-01-01T00:00:00Z", author, null, previous, document.RootElement.Clone(), hash, hash,
            device is null ? [] : [new RecordSignature("test-signature", device, "test-value")], 3);
    }
}
