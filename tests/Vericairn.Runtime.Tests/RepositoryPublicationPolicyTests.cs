// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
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

    [Theory]
    [InlineData("PUBLIC", true)]
    [InlineData("PRIVATE", false)]
    [InlineData("INTERNAL", false)]
    [InlineData(null, false)]
    public void PublicRegistrationRequiresTheHostsCurrentVisibility(string? answer, bool accepted)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        List<string[]> reads = [];
        RegisterGitHubHost(fixture.Service.Providers, "Example/shared", answer, reads);

        WriteOutcome registration = Register(fixture, "github", "Example/shared", "public");

        Assert.Equal(accepted, registration.Ok);
        Assert.Equal(new[] { "repo", "view", "github.com/Example/shared", "--json", "nameWithOwner,visibility" }, Assert.Single(reads));
        if (accepted)
        {
            RecordEnvelope registered = fixture.Estate.Load().ById[registration.Written!.Id];
            Assert.Equal("public", EstateModel.BodyString(registered, "visibility"));
        }
        else
        {
            Assert.Equal(answer is null ? "change.visibility-unavailable" : "change.visibility-mismatch", registration.Problem?.Code);
            Assert.Contains(answer?.ToLowerInvariant() ?? "could not read", registration.Problem!.Message, StringComparison.Ordinal);
            Assert.Contains("Register the repository as private", registration.Problem.Message, StringComparison.Ordinal);
            Assert.Single(fixture.Estate.Load().Current("resource"));
        }
        Assert.Empty(fixture.Adapter.HistoryObservations);
    }

    [Fact]
    public void ANewPublicRegistrationCannotReplaceAnExistingNonpublicRecordForTheDestination()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        List<string[]> reads = [];
        RegisterGitHubHost(fixture.Service.Providers, "Example/shared", "PUBLIC", reads);
        WriteOutcome existing = Register(fixture, "github", "Example/shared", "private");
        Assert.True(existing.Ok, existing.Problem?.Message);
        Assert.Empty(reads);

        WriteOutcome registration = Register(fixture, "url", "https://github.com/example/SHARED.git", "public");

        Assert.False(registration.Ok);
        Assert.Equal("change.visibility-mismatch", registration.Problem?.Code);
        Assert.Contains(existing.Written!.Id, registration.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("Scan its history and revise that resource", registration.Problem.Message, StringComparison.Ordinal);
        Assert.Single(reads);
        Assert.Equal(2, fixture.Estate.Load().Current("resource").Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicRegistrationRefusesWhenTheInstalledProvidersCannotReadTheHost(bool installPack)
    {
        using var fixture = new ChangesFlowTests.Fixture(checkedCompatibility: installPack);
        SoftwareGuardDestinations.Register(fixture.Service.Providers);

        WriteOutcome registration = Register(fixture, "github", "Example/shared", "public");

        Assert.False(registration.Ok);
        Assert.Equal("change.visibility-unavailable", registration.Problem?.Code);
        Assert.Contains(installPack ? "No installed provider" : "No installed policy", registration.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("Register the repository as private", registration.Problem.Message, StringComparison.Ordinal);
        Assert.Single(fixture.Estate.Load().Current("resource"));
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("old destination", false)]
    [InlineData("stale", false)]
    [InlineData("new destination", true)]
    public void ARepointedPublicResourceRequiresAScanOfTheNewDestinationsCurrentRefs(string evidence, bool accepted)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Estate.AdmitFileSigner();
        List<string[]> visibilityReads = [];
        RegisterGitHubHost(fixture.Service.Providers, "Example/old-source", "PUBLIC", visibilityReads);
        WriteOutcome original = Register(fixture, "github", "Example/old-source", "public");
        Assert.True(original.Ok, original.Problem?.Message);
        WriteOutcome newDestination = Register(fixture, "github", "example/NEW-source", "private");
        Assert.True(newDestination.Ok, newDestination.Problem?.Message);
        if (evidence != "missing")
        {
            string scannedResource = (evidence == "old destination" ? original.Written : newDestination.Written)!.Id;
            RepositoryClones.Register(fixture.Estate.Estate.Id, scannedResource, fixture.Estate.Root);
            fixture.Adapter.HistorySnapshot = PassingScan([]);
            fixture.Adapter.ObservedHistory = evidence == "stale" ? ContentHash.Sha256("new advertised refs"u8) : Refs;
            ChangeResponse scan = fixture.Service.ChangesScan(new(null, fixture.Estate.OperatorId, scannedResource));
            Assert.True(scan.Ok, scan.Message);
        }

        WriteOutcome repoint = Repoint(fixture, original.Written!.Id, "github", "Example/new-source");

        Assert.Equal(accepted, repoint.Ok);
        Assert.Single(visibilityReads);
        if (evidence is "new destination" or "stale")
            Assert.Equal("https://github.com/Example/new-source.git", Assert.Single(fixture.Adapter.HistoryObservations));
        else
            Assert.Empty(fixture.Adapter.HistoryObservations);
        RecordEnvelope initial = fixture.Estate.Load().ById[original.Written!.Id];
        RecordEnvelope current = fixture.Estate.Load().Latest(initial);
        if (accepted)
        {
            Assert.Equal(repoint.Written!.Id, current.Id);
            Assert.Equal("public", EstateModel.BodyString(current, "visibility"));
            Assert.Equal("Example/new-source", current.Body.GetProperty("location").GetProperty("github").GetString());
        }
        else
        {
            Assert.Equal("change.public-unscanned", repoint.Problem?.Code);
            Assert.Equal(initial.Reference, current.Reference);
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void APublicResourceCanChangeTheSpellingOfItsLocationWithoutAHistoryScan()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        List<string[]> reads = [];
        RegisterGitHubHost(fixture.Service.Providers, "Example/alias-source", "PUBLIC", reads);
        WriteOutcome original = Register(fixture, "github", "Example/alias-source", "public");
        Assert.True(original.Ok, original.Problem?.Message);

        WriteOutcome revision = Repoint(fixture, original.Written!.Id, "url", "https://github.com/example/ALIAS-source.git");

        Assert.True(revision.Ok, revision.Problem?.Message);
        Assert.Single(reads);
        Assert.Empty(fixture.Adapter.HistoryObservations);
        Assert.Empty(fixture.Estate.Load().Current("operation"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ASharedLocationFieldCannotMakeDifferentResolvedGitHubDestinationsEquivalent()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, "Example/old-source", "PUBLIC");
        JsonObject body = new()
        {
            ["kind"] = "repository",
            ["name"] = "Shared source",
            ["role"] = "Source",
            ["visibility"] = "public",
            ["location"] = new JsonObject { ["github"] = "Example/old-source", ["url"] = "https://github.com/Example/old-source.git" },
        };
        WriteOutcome original = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(body)));
        Assert.True(original.Ok, original.Problem?.Message);
        body["location"]!["github"] = "Example/new-source";

        WriteOutcome revision = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), Supersedes: original.Written!.Id));

        Assert.False(revision.Ok);
        Assert.Equal("change.public-unscanned", revision.Problem?.Code);
        Assert.Empty(fixture.Adapter.HistoryObservations);
    }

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

    [Theory]
    [InlineData("url", "https://example.invalid/manuscript", false)]
    [InlineData("url", "https://example.invalid/manuscript", true)]
    [InlineData("github", "example/software", false)]
    [InlineData("github", "example/software", true)]
    [InlineData("rootCommit", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [InlineData("rootCommit", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true)]
    public void AnUndeclaredRepositoryCannotBecomePublic(string locationField, string destination, bool installSoftwarePack)
    {
        using var estate = new TestEstate();
        estate.AdmitFileSigner();
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, JsonSerializer.Serialize(new
        {
            kind = "repository",
            name = "Project archive",
            role = "Store the project history.",
            location = new Dictionary<string, string> { [locationField] = destination },
            visibility = "private",
        }));
        using var service = EstateService.Open(estate.Root);
        service.Providers = new();
        if (installSoftwarePack) SoftwareEffectReviews.Register(service.Providers);

        WriteOutcome published = Publish(service, estate.OperatorId, repository);

        Assert.False(published.Ok);
        Assert.Equal("change.public-unscanned", published.Problem?.Code);
        Assert.Equal(repository.Reference, estate.Load().Latest(repository).Reference);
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

    internal static void RegisterGitHubHost(ProviderRegistry registry, string name, string? answer, List<string[]>? reads = null)
    {
        registry.RegisterIfAbsent(new GitHubGuardDestination());
        registry.Register(new GitHubPullRequestProvider(info =>
        {
            reads?.Add(info.ArgumentList.ToArray());
            return answer is null
                ? new(ProcessOutcome.Exited, true, 1, "", "")
                : new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(new { nameWithOwner = name, visibility = answer }), "");
        }));
    }

    private static WriteOutcome Register(ChangesFlowTests.Fixture fixture, string locationField, string destination, string visibility) =>
        fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            kind = "repository",
            name = "Shared source",
            role = "Source",
            location = new Dictionary<string, string> { [locationField] = destination },
            visibility,
        })));

    private static WriteOutcome Repoint(ChangesFlowTests.Fixture fixture, string predecessor, string locationField, string destination)
    {
        RecordEnvelope previous = fixture.Estate.Load().ById[predecessor];
        JsonObject body = JsonNode.Parse(previous.Body.GetRawText())!.AsObject();
        body["location"] = new JsonObject { [locationField] = destination };
        return fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), Supersedes: predecessor));
    }

    private static WriteOutcome Publish(EstateService service, string author, RecordEnvelope repository)
    {
        JsonObject revised = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        revised["visibility"] = "public";
        return service.NewRecord(new("resource", author, JsonSerializer.SerializeToElement(revised), Supersedes: repository.Id));
    }
}
