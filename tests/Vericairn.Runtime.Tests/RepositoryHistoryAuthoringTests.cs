// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryHistoryAuthoringTests
{
    [Fact]
    public void TwoDeclarationsAtTheSameDestinationUseTheSameScanForPublication()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Estate.AdmitFileSigner();
        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        JsonObject entry = fixture.Entry("source");
        JsonObject second = JsonNode.Parse(fixture.Estate.Load().ById[fixture.Product].Body.GetRawText())!.AsObject();
        second["name"] = "Other product";
        second["slug"] = "other-product";
        second["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
        fixture.Estate.Add("product", fixture.Estate.OperatorId, second.ToJsonString());
        string refs = Vericairn.Records.Hashing.ContentHash.Sha256("advertised refs"u8);
        fixture.Adapter.HistorySnapshot = new(refs, new("fixture-scanner", "1.2.3", refs, "passed", 0), []);
        fixture.Adapter.ObservedHistory = refs;

        ChangeResponse scanned = fixture.Service.ChangesScan(new(null, fixture.Estate.OperatorId, repository.Id));
        Assert.True(scanned.Ok, scanned.Message);
        Assert.Equal("https://example.invalid/Example/widget", Assert.Single(fixture.Adapter.HistoryScans));
        JsonObject body = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        body["visibility"] = "public";
        WriteOutcome published = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), Supersedes: repository.Id));

        Assert.True(published.Ok, published.Problem?.Message);
        Assert.Equal("https://example.invalid/Example/widget", Assert.Single(fixture.Adapter.HistoryObservations));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AGenericPushDispatchCannotClaimTheFirstPushReceipt()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        string refs = "sha256:" + new string('a', 64);
        f.Adapter.HistorySnapshot = new(refs, new("fixture-scanner", "1.2.3", refs, "passed", 0), []);
        ChangeResponse scan = f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId));
        Assert.True(scan.Ok, scan.Message);

        ChangeResponse complete = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(complete.Ok, complete.Message);
        EstateModel model = f.Estate.Load();
        RecordEnvelope dispatched = model.ById[model.ById[complete.Operation!.Id].Supersedes!];
        RecordEnvelope original = model.ById[dispatched.Supersedes!];
        JsonObject intent = JsonNode.Parse(original.Body.GetRawText())!.AsObject();
        string identity = EstateModel.BodyString(original, "identity") + ":second";
        intent["identity"] = identity;
        string subject = OperatorRequestTests.Subject(model.ById[f.Product]);
        WriteOutcome started = f.Service.NewRecord(new("operation", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(intent), subject));
        Assert.True(started.Ok, started.Problem?.Message);

        JsonObject proposed = JsonNode.Parse(dispatched.Body.GetRawText())!.AsObject();
        proposed["identity"] = identity;
        proposed["evidence"]!.AsArray().Add(new JsonObject
        {
            ["summary"] = "Passing whole-history scan of the advertised repository refs before the first public checked push.",
            ["hash"] = scan.Operation!.Hash,
            ["location"] = scan.Operation.Id,
        });

        WriteOutcome forged = f.Service.NewRecord(new("operation", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(proposed), subject, started.Written!.Id));

        Assert.False(forged.Ok);
        Assert.Equal("change.history-scan", forged.Problem?.Code);
        model = f.Estate.Load();
        Assert.Equal(started.Written.Id, model.Latest(model.ById[started.Written.Id]).Id);
    }
}
