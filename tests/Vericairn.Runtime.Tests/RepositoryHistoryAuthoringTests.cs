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
        JsonObject second = JsonNode.Parse(fixture.Estate.Load().ById[fixture.Product].Body.GetRawText())!.AsObject();
        second["name"] = "Other product";
        second["slug"] = "other-product";
        // Both declarations use the legacy single form accepted on this source-pinned estate.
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
}
