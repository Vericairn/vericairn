// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using RequestData = Vericairn.Records.Tests.OperatorRequestTests;

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryPublicationPolicyTests
{
    private static readonly string Refs = ContentHash.Sha256("advertised refs"u8);

    [Fact]
    public void PublicationUsesTheLocationDeclaredByTheProvider()
    {
        string destination = new('a', 40);
        using var fixture = new ChangesFlowTests.Fixture(repositoryLocation: ("rootCommit", destination));
        fixture.Estate.AdmitFileSigner();
        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        JsonObject body = RequestData.Body(fixture.Estate);
        body["askedBy"] = fixture.Estate.OperatorId;
        body["kind"] = "publication";
        body["destination"] = destination;
        body["action"] = "Scan the advertised history, record public visibility, and then publish the repository.";

        WriteOutcome written = fixture.Service.OperatorRequestWrite(new(fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), OperatorRequestTests.Subject(repository)));

        Assert.True(written.Ok, written.Problem?.Message);
        RecordEnvelope request = fixture.Estate.Load().ById[written.Written!.Id];
        Assert.Equal(repository.Reference, request.Subject);
        fixture.Adapter.HistorySnapshot = PassingScan([]);
        fixture.Adapter.ObservedHistory = Refs;
        ChangeResponse scan = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));
        Assert.True(scan.Ok, scan.Message);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, repository);
        Assert.True(published.Ok, published.Problem?.Message);
        Assert.Equal("https://example.invalid/" + destination, Assert.Single(fixture.Adapter.HistoryObservations));

        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        WriteOutcome closed = fixture.Service.OperatorRequestDone(request.Id, new(fixture.Estate.OperatorId, request.ComputedHash));

        Assert.True(closed.Ok, closed.Problem?.Message);
        Assert.Equal(destination, Assert.Single(fixture.Provider.VisibilityReads));
        RecordEnvelope close = fixture.Estate.Load().ById[closed.Written!.Id];
        Assert.Equal(published.Written!.Id, close.Body.GetProperty("repositoryVisibility").GetProperty("repository").GetString());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ACoreResourceDoesNotAcquireSoftwarePublicationPolicy()
    {
        using var estate = new TestEstate();
        estate.AdmitFileSigner();
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """
            {"kind":"repository","name":"Manuscript archive","role":"Store the book's manuscript.",
             "location":{"url":"https://example.invalid/manuscript"},"visibility":"private"}
            """);
        using var service = EstateService.Open(estate.Root);
        service.Providers = new();

        WriteOutcome published = Publish(service, estate.OperatorId, repository);

        Assert.True(published.Ok, published.Problem?.Message);
        EstateModel model = estate.Load();
        Assert.Equal("public", EstateModel.BodyString(model.Latest(repository), "visibility"));
    }

    [Fact]
    public void AHistoryScanAcceptsTheAdaptersOwnIdentifiers()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Estate.AdmitFileSigner();
        fixture.Adapter.HistorySnapshot = PassingScan([new("revision/volume-1", "Update manuscript.")]);

        ChangeResponse scan = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.True(scan.Ok, scan.Message);
        RecordEnvelope record = fixture.Estate.Load().ById[scan.Operation!.Id];
        Assert.Equal(Refs, record.Body.GetProperty("scan").GetProperty("refsDigest").GetString());
        Assert.DoesNotContain("revision/volume-1", record.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Update manuscript.", record.Body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AHistoryAdapterAloneDoesNotInstallSoftwareScanPolicy()
    {
        using var fixture = new ChangesFlowTests.Fixture(checkedCompatibility: false);
        fixture.Estate.AdmitFileSigner();
        fixture.Adapter.HistorySnapshot = PassingScan([]);

        ChangeResponse scan = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.False(scan.Ok);
        Assert.Equal("change.history-scan", scan.Problem?.Code);
        Assert.DoesNotContain("Actions logs", scan.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Adapter.HistoryScans);

        WriteOutcome generic = fixture.Service.NewRecord(new("operation", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(new { action = "change-scan" })));
        Assert.Equal("change.history-scan", generic.Problem?.Code);
        Assert.Empty(fixture.Estate.Load().OfType("operation"));

        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        Assert.Equal("change.public-unscanned", Publish(fixture.Service, fixture.Estate.OperatorId, repository).Problem?.Code);
    }

    private static RepositoryHistoryScan PassingScan(IReadOnlyList<PushedCommit> messages) =>
        new(Refs, new("fixture-scanner", "1.2.3", Refs, "passed", 0), messages);

    private static WriteOutcome Publish(EstateService service, string author, RecordEnvelope repository)
    {
        JsonObject revised = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        revised["visibility"] = "public";
        return service.NewRecord(new("resource", author, JsonSerializer.SerializeToElement(revised), Supersedes: repository.Id));
    }
}
