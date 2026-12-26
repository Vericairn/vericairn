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
        Assert.Equal(["repo", "view", "github.com/Example/shared", "--json", "nameWithOwner,visibility"], Assert.Single(reads));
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
    [InlineData("github-pull-requests", "url")]
    [InlineData("unavailable-provider", "github")]
    public void PublicRegistrationRefusesADeclaredPrivateRepositoryWithNoResolvedDestination(string provider, string privateField)
    {
        const string name = "Example/shared";
        const string address = "https://github.com/example/SHARED.git";
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, name, "PUBLIC");
        WriteOutcome existing = Register(fixture, privateField, privateField == "url" ? address : name, "private");
        Assert.True(existing.Ok, existing.Problem?.Message);
        DeclareRepository(fixture, fixture.Product, existing.Written!.Id, provider);

        WriteOutcome registration = Register(fixture, "github", name, "public");

        Assert.Equal("change.visibility-mismatch", registration.Problem?.Code);
        Assert.Contains(existing.Written.Id, registration.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(2, fixture.Estate.Load().Current("resource").Count());
        Assert.Empty(fixture.Adapter.HistoryScans);
    }

    public static TheoryData<string, string> RegistrationLocationPairs()
    {
        string[] locations = ["name", "address", "root", "name+address", "name+root", "address+root", "name+address+root"];
        TheoryData<string, string> pairs = new();
        foreach (string existing in locations)
        foreach (string proposed in locations)
            pairs.Add(existing, proposed);
        return pairs;
    }

    [Theory]
    [MemberData(nameof(RegistrationLocationPairs))]
    public void PublicRegistrationComparesBothLocationsWhenTheDeclaredProviderIsUnavailable(string privateFields, string publicFields)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, "Example/shared", "PUBLIC");
        WriteOutcome existing = Register(fixture, Location(privateFields), "private");
        Assert.True(existing.Ok, existing.Problem?.Message);
        DeclareRepository(fixture, fixture.Product, existing.Written!.Id, "unavailable-provider");

        WriteOutcome registration = Register(fixture, Location(publicFields), "public");

        // A root commit by itself supplies no remote destination for a registration. A private record that holds nothing else
        // refuses a registration with the same root commit, because it cannot show that it is another repository.
        if (publicFields == "root")
        {
            Assert.Equal("change.visibility-unavailable", registration.Problem?.Code);
        }
        else if (privateFields == "root" && !publicFields.Contains("root", StringComparison.Ordinal))
        {
            Assert.True(registration.Ok, registration.Problem?.Message);
        }
        else
        {
            Assert.Equal("change.visibility-mismatch", registration.Problem?.Code);
            Assert.Contains(existing.Written.Id, registration.Problem!.Message, StringComparison.Ordinal);
            Assert.Equal(privateFields == "root", registration.Problem.Message.Contains("holds only a root commit", StringComparison.Ordinal));
        }

        static JsonObject Location(string fields)
        {
            var location = new JsonObject();
            if (fields.Contains("name", StringComparison.Ordinal)) location["github"] = "Example/shared";
            if (fields.Contains("address", StringComparison.Ordinal)) location["url"] = "https://github.com/example/SHARED.git";
            if (fields.Contains("root", StringComparison.Ordinal)) location["rootCommit"] = new string('a', 40);
            return location;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicRegistrationRefusesASharedAddressEvenWhenTheGitHubNamesDiffer(bool privateAddressOnly)
    {
        const string name = "Example/destination";
        const string address = "https://git.example.invalid/team/source.git";
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, name, "PUBLIC");
        var original = new JsonObject { ["url"] = address };
        if (!privateAddressOnly) original["github"] = "Example/other-destination";
        WriteOutcome existing = Register(fixture, original, "private");
        Assert.True(existing.Ok, existing.Problem?.Message);

        WriteOutcome registration = Register(fixture, new JsonObject { ["github"] = name, ["url"] = address }, "public");

        Assert.Equal("change.visibility-mismatch", registration.Problem?.Code);
        Assert.Contains(existing.Written!.Id, registration.Problem!.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, bool, string> RecordPairs()
    {
        // Each row is the private record and each column the public registration. "Shared" is the one repository both can name.
        // The last field says whether both records also hold the same root commit.
        string[] registrations = ["name", "address", "name and address", "name, other address", "other name, address", "root commit", "elsewhere"];
        (string Record, string[] Answers)[] rows =
        [
            ("name", ["scan", "scan", "scan", "scan", "which", "no destination", "accepted"]),
            ("address", ["scan", "scan", "scan", "scan", "which", "no destination", "accepted"]),
            ("name and address", ["scan", "scan", "scan", "scan", "which", "no destination", "accepted"]),
            ("name, other address", ["other field", "other field", "other field", "other field", "which", "no destination", "accepted"]),
            ("other name, address", ["which", "which", "which", "which", "which", "no destination", "accepted"]),
            ("root commit", ["location", "location", "location", "location", "location", "no destination", "location"]),
            ("elsewhere", ["accepted", "accepted", "accepted", "accepted", "accepted", "no destination", "accepted"]),
        ];
        TheoryData<string, string, bool, string> pairs = new();
        foreach ((string record, string[] answers) in rows)
        foreach ((string registration, string answer) in registrations.Zip(answers))
        foreach (bool sameRoot in new[] { true, false })
            pairs.Add(record, registration, sameRoot, !sameRoot && answer == "location" ? "accepted" : answer);
        return pairs;
    }

    [Theory]
    [MemberData(nameof(RecordPairs))]
    public void APublicRegistrationComparesEveryFieldOfAPrivateRecord(string existing, string proposed, bool sameRoot, string answer)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        JsonObject registered = Location(proposed, "Example/new");
        RegisterGitHubHost(fixture.Service.Providers,
            registered["github"]?.GetValue<string>() ?? "Example/shared", "PUBLIC");
        WriteOutcome kept = Register(fixture, Location(existing, "Example/other"), "private");
        Assert.True(kept.Ok, kept.Problem?.Message);

        WriteOutcome registration = Register(fixture, registered, "public");

        string message = registration.Problem?.Message ?? "";
        Assert.True((answer == "accepted") == registration.Ok, message);
        Assert.Equal(answer switch
        {
            "accepted" => null,
            "no destination" => "change.visibility-unavailable",
            _ => "change.visibility-mismatch",
        }, registration.Problem?.Code);
        string? advice = answer switch
        {
            "scan" => "already records this destination as nonpublic. Scan its history",
            "other field" => "already records this destination as nonpublic. Its location.url is not this destination. Correct that field",
            "which" => "Check which record is wrong",
            "location" => "Write that resource's own HTTPS address or GitHub repository name",
            _ => null,
        };
        if (advice is not null)
        {
            Assert.Contains(kept.Written!.Id, message, StringComparison.Ordinal);
            Assert.Contains(advice, message, StringComparison.Ordinal);
        }
        Assert.Empty(fixture.Adapter.HistoryScans);

        JsonObject Location(string fields, string other)
        {
            const string shared = "Example/shared";
            var location = fields switch
            {
                "name" => new JsonObject { ["github"] = shared },
                "address" => new JsonObject { ["url"] = Address(shared) },
                "name and address" => new JsonObject { ["github"] = shared, ["url"] = Address(shared) },
                "name, other address" => new JsonObject { ["github"] = shared, ["url"] = Address(other) },
                "other name, address" => new JsonObject { ["github"] = other, ["url"] = Address(shared) },
                "elsewhere" => new JsonObject { ["github"] = other },
                _ => new JsonObject { ["rootCommit"] = Root },
            };
            if (sameRoot) location["rootCommit"] = Root;
            return location;
        }

        // The spelling of an address differs from the name's own, so that the provider's comparison has to recognize it.
        static string Address(string name) => "https://github.com/" + name.ToLowerInvariant() + ".git";
    }

    private static readonly string Root = new('a', 40);

    [Theory]
    [InlineData("private record", true)]
    [InlineData("private record", false)]
    [InlineData("registration", true)]
    [InlineData("registration", false)]
    [InlineData("mirror", true)]
    [InlineData("mirror", false)]
    public void ARefusalForASharedFieldAsksWhichRecordIsWrong(string twoRepositories, bool sameRepository)
    {
        const string shared = "Example/shared";
        const string sharedAddress = "https://github.com/Example/shared";
        const string mirror = "https://git.example.invalid/team/mirror.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        (JsonObject existing, JsonObject proposed, string field, string registeredField) = twoRepositories switch
        {
            "private record" => (new JsonObject { ["github"] = "Example/other", ["url"] = sharedAddress },
                new JsonObject { ["github"] = shared }, "location.url", "location.github"),
            "registration" => (new JsonObject { ["github"] = shared },
                new JsonObject { ["github"] = "Example/new", ["url"] = sharedAddress }, "location.github", "location.url"),
            _ => (new JsonObject { ["github"] = "Example/other", ["url"] = mirror },
                new JsonObject { ["github"] = "Example/new", ["url"] = mirror }, "location.url", "location.url"),
        };
        string destination = proposed["github"]!.GetValue<string>();
        RegisterGitHubHost(fixture.Service.Providers, destination, "PUBLIC");
        WriteOutcome kept = Register(fixture, existing, "private");
        Assert.True(kept.Ok, kept.Problem?.Message);

        WriteOutcome refused = Register(fixture, proposed.DeepClone().AsObject(), "public");

        string id = kept.Written!.Id;
        Assert.Equal("change.visibility-mismatch", refused.Problem?.Code);
        Assert.Equal($"Resource {id} is recorded as nonpublic, and its {field} matches {registeredField} of this registration. "
            + "The two records name different repositories. Check which record is wrong and correct its location. "
            + $"Only if both are the same repository, write this registration's location into resource {id}, register its clone, "
            + "run vericairn changes scan --history and revise that resource to public after a passing scan.", refused.Problem!.Message);
        Assert.Empty(fixture.Adapter.HistoryScans);

        if (sameRepository)
        {
            // The private record's name or address was left behind. Its own scan now reads the repository the person named.
            WriteOutcome corrected = Repoint(fixture, id, proposed);
            Assert.True(corrected.Ok, corrected.Problem?.Message);
            RecordEnvelope scanned = Scan(fixture, corrected.Written!.Id, "https://github.com/" + destination + ".git");
            WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, scanned);
            Assert.True(published.Ok, published.Problem?.Message);
            return;
        }

        // The wrong record gives up the field that belongs to the other repository.
        if (twoRepositories == "private record")
        {
            WriteOutcome corrected = Repoint(fixture, id, new JsonObject { ["github"] = "Example/other", ["url"] = "https://github.com/Example/other" });
            Assert.True(corrected.Ok, corrected.Problem?.Message);
        }
        else
        {
            proposed["url"] = "https://github.com/Example/new";
        }
        WriteOutcome registered = Register(fixture, proposed, "public");
        Assert.True(registered.Ok, registered.Problem?.Message);
        Assert.Equal("private", EstateModel.BodyString(
            fixture.Estate.Load().Latest(fixture.Estate.Load().ById[id]), "visibility"));
        Assert.Empty(fixture.Adapter.HistoryScans);
    }

    [Fact]
    public void ARefusalForTheSameDestinationCorrectsTheOtherFieldBeforeTheRecordBecomesPublic()
    {
        const string name = "Example/shared";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        RegisterGitHubHost(fixture.Service.Providers, name, "PUBLIC");
        WriteOutcome kept = Register(fixture, new JsonObject { ["url"] = "https://github.com/Example/other", ["github"] = name }, "private");
        Assert.True(kept.Ok, kept.Problem?.Message);

        WriteOutcome refused = Register(fixture, "github", name, "public");

        Assert.Equal("change.visibility-mismatch", refused.Problem?.Code);
        Assert.Equal($"Resource {kept.Written!.Id} already records this destination as nonpublic. Its location.url is not this destination. "
            + "Correct that field if it names another repository. Scan its history and revise that resource to public.", refused.Problem!.Message);
        WriteOutcome corrected = Repoint(fixture, kept.Written.Id, "github", name);
        Assert.True(corrected.Ok, corrected.Problem?.Message);
        RecordEnvelope scanned = Scan(fixture, corrected.Written!.Id, "https://github.com/Example/shared.git");
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, scanned);
        Assert.True(published.Ok, published.Problem?.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APrivateRecordWithOnlyARootCommitRefusesUntilItHasItsOwnLocation(bool fork)
    {
        const string name = "Example/shared";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        RegisterGitHubHost(fixture.Service.Providers, name, "PUBLIC");
        WriteOutcome kept = Register(fixture, "rootCommit", Root, "private");
        Assert.True(kept.Ok, kept.Problem?.Message);
        JsonObject proposed = new() { ["github"] = name, ["rootCommit"] = Root };

        WriteOutcome refused = Register(fixture, proposed.DeepClone().AsObject(), "public");

        string id = kept.Written!.Id;
        Assert.Equal("change.visibility-mismatch", refused.Problem?.Code);
        Assert.Equal($"Resource {id} is recorded as nonpublic and holds only a root commit, which this registration shares. "
            + "A fork has the root commit of its source, so the records do not show whether both are the same repository. "
            + "Write that resource's own HTTPS address or GitHub repository name into its location, then register this repository again.",
            refused.Problem!.Message);

        WriteOutcome located = Repoint(fixture, id, fork
            ? new JsonObject { ["url"] = "https://git.example.invalid/team/source.git", ["rootCommit"] = Root }
            : new JsonObject { ["url"] = "https://github.com/example/shared", ["rootCommit"] = Root });
        Assert.True(located.Ok, located.Problem?.Message);
        WriteOutcome registration = Register(fixture, proposed, "public");

        if (fork)
        {
            Assert.True(registration.Ok, registration.Problem?.Message);
            return;
        }
        Assert.Equal("change.visibility-mismatch", registration.Problem?.Code);
        Assert.Equal($"Resource {located.Written!.Id} already records this destination as nonpublic. "
            + "Scan its history and revise that resource to public.", registration.Problem!.Message);
        RecordEnvelope scanned = Scan(fixture, located.Written.Id, "https://github.com/example/shared");
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, scanned);
        Assert.True(published.Ok, published.Problem?.Message);
    }

    [Theory]
    [InlineData("service", "private")]
    [InlineData("account", "n/a")]
    [InlineData("storage", "private")]
    [InlineData("repository", "n/a")]
    public void ARecordOfAnotherKindAtTheAddressDoesNotRefuseAPublicRegistration(string kind, string visibility)
    {
        const string address = "https://github.com/Example/shared";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        RegisterGitHubHost(fixture.Service.Providers, "Example/shared", "PUBLIC");
        WriteOutcome kept = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            kind, name = "Build checks", role = "Runs the checks", location = new { url = address }, visibility,
        })));
        Assert.True(kept.Ok, kept.Problem?.Message);

        WriteOutcome registration = Register(fixture, "github", "Example/shared", "public");

        Assert.Equal(kind != "repository", registration.Ok);
        Assert.Equal(kind == "repository" ? "change.visibility-mismatch" : null, registration.Problem?.Code);
    }

    [Theory]
    [InlineData("url", "github-pull-requests")]
    [InlineData("github", "unavailable-provider")]
    public void ADeclaredPrivateRecordCanFollowThePublicRegistrationRefusal(string field, string declared)
    {
        const string provider = "github-pull-requests";
        const string name = "Example/shared";
        const string address = "https://github.com/Example/shared.git";
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, name, "PUBLIC");
        WriteOutcome kept = Register(fixture, field, field == "url" ? address : name, "private");
        Assert.True(kept.Ok, kept.Problem?.Message);
        string id = kept.Written!.Id;
        string product = DeclareRepository(fixture, fixture.Product, id, declared);

        WriteOutcome refused = Register(fixture, "github", name, "public");

        Assert.Equal("change.visibility-mismatch", refused.Problem?.Code);
        Assert.Equal($"Resource {id} already records this destination as nonpublic. "
            + "Check that the declared provider is installed and record the location field it serves. "
            + "For a GitHub declaration, set location.github to the repository's owner/name. Then update the product declaration "
            + "to point to the revised resource and register its clone. "
            + "Run vericairn changes scan --history and revise its resource to public after a passing scan.", refused.Problem!.Message);
        if (field == "url")
        {
            WriteOutcome named = Repoint(fixture, id, new JsonObject { ["url"] = address, ["github"] = name });
            Assert.True(named.Ok, named.Problem?.Message);
            id = named.Written!.Id;
        }
        DeclareRepository(fixture, product, id, provider);
        RecordEnvelope scanned = Scan(fixture, id, address);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, scanned);
        Assert.True(published.Ok, published.Problem?.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheScanOfADeclaredAddressNamesTheFieldThatItsProviderReads(bool byProduct)
    {
        const string provider = "github-pull-requests";
        const string address = "https://github.com/Example/shared.git";
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, "Example/shared", "PUBLIC");
        WriteOutcome kept = Register(fixture, "url", address, "private");
        Assert.True(kept.Ok, kept.Problem?.Message);
        string id = kept.Written!.Id;
        string product = DeclareRepository(fixture, fixture.Product, id, provider);
        fixture.Estate.AdmitFileSigner();
        RepositoryClones.Register(fixture.Estate.Estate.Id, id, fixture.Estate.Root);

        ChangeResponse refused = fixture.Service.ChangesScan(byProduct
            ? new(product, fixture.Estate.OperatorId) : new(null, fixture.Estate.OperatorId, id));

        Assert.False(refused.Ok);
        Assert.Equal("change.history-scan", refused.Problem?.Code);
        Assert.StartsWith("The declared provider cannot identify exactly one destination from this repository resource. "
            + "Record the repository in exactly one field that this provider reads: location.github. "
            + "Then point the product declaration to the revised resource, register its clone and try again. ",
            refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Adapter.HistoryScans);

        WriteOutcome named = Repoint(fixture, id, new JsonObject { ["url"] = address, ["github"] = "Example/shared" });
        Assert.True(named.Ok, named.Problem?.Message);
        product = DeclareRepository(fixture, product, named.Written!.Id, provider);
        RepositoryClones.Register(fixture.Estate.Estate.Id, named.Written.Id, fixture.Estate.Root);
        fixture.Adapter.HistorySnapshot = PassingScan([]);
        fixture.Adapter.ObservedHistory = Refs;
        ChangeResponse scanned = fixture.Service.ChangesScan(byProduct
            ? new(product, fixture.Estate.OperatorId) : new(null, fixture.Estate.OperatorId, named.Written.Id));
        Assert.True(scanned.Ok, scanned.Message);
        Assert.Equal(address, Assert.Single(fixture.Adapter.HistoryScans));
    }

    private static string DeclareRepository(ChangesFlowTests.Fixture fixture, string product, string repository, string provider)
    {
        JsonObject body = JsonNode.Parse(fixture.Estate.Load().ById[product].Body.GetRawText())!.AsObject();
        body["changes"]!["repository"] = repository;
        body["changes"]!["provider"] = provider;
        WriteOutcome declared = fixture.Service.NewRecord(new("product", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), Supersedes: product));
        Assert.True(declared.Ok, declared.Problem?.Message);
        return declared.Written!.Id;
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
    [InlineData("findings", false)]
    [InlineData("new destination", true)]
    public void ARepointedPublicResourceRequiresAScanOfTheNewDestinationsCurrentRefs(string evidence, bool accepted)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        fixture.Estate.AdmitFileSigner();
        List<string[]> visibilityReads = [];
        RegisterGitHubHost(fixture.Service.Providers, "Example/old-source", "PUBLIC", visibilityReads);
        WriteOutcome original = Register(fixture, "github", "Example/old-source", "public");
        Assert.True(original.Ok, original.Problem?.Message);
        RegisterGitHubHost(fixture.Service.Providers, "Example/new-source", "PRIVATE", visibilityReads);
        WriteOutcome newDestination = Register(fixture, "github", "example/NEW-source", "private");
        Assert.True(newDestination.Ok, newDestination.Problem?.Message);
        if (evidence != "missing")
        {
            string scannedResource = (evidence == "old destination" ? original.Written : newDestination.Written)!.Id;
            RepositoryClones.Register(fixture.Estate.Estate.Id, scannedResource, fixture.Estate.Root);
            // A completed scan with findings admits the pushes of a repository that is public already. It makes none public.
            fixture.Adapter.HistorySnapshot = evidence != "findings" ? PassingScan([])
                : new(Refs, new("fixture-scanner", "1.2.3", Refs, "findings", 1), []) { Findings = [new(ChangesFlowTests.Head, "content", "scanner-rule")] };
            fixture.Adapter.ObservedHistory = evidence == "stale" ? ContentHash.Sha256("new advertised refs"u8) : Refs;
            ChangeResponse scan = fixture.Service.ChangesScan(new(null, fixture.Estate.OperatorId, scannedResource));
            Assert.True(scan.Ok == (evidence != "findings"), scan.Message);
            Assert.NotNull(scan.Operation);
        }

        WriteOutcome repoint = Repoint(fixture, original.Written!.Id, "github", "Example/new-source");

        Assert.Equal(accepted, repoint.Ok);
        Assert.Equal(accepted ? 2 : 1, visibilityReads.Count);
        if (accepted) Assert.Equal("github.com/Example/new-source", visibilityReads[1][2]);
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
    public void AddingASecondFieldDoesNotAuthorizeDroppingTheOriginalDestination()
    {
        const string github = "Example/original";
        const string address = "https://git.example.invalid/team/elsewhere.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        RegisterGitHubHost(fixture.Service.Providers, github, "PUBLIC");
        WriteOutcome original = Register(fixture, "github", github, "public");
        Assert.True(original.Ok, original.Problem?.Message);

        WriteOutcome both = Repoint(fixture, original.Written!.Id, new JsonObject { ["github"] = github, ["url"] = address });
        Assert.True(both.Ok, both.Problem?.Message);
        WriteOutcome revised = Repoint(fixture, both.Written!.Id, "url", address);

        Assert.Equal("change.public-unscanned", revised.Problem?.Code);
        Assert.Empty(fixture.Adapter.HistoryObservations);
    }

    [Fact]
    public void AddingAGitHubNameToAPublicDirectAddressRequiresItsOwnScan()
    {
        const string github = "Example/new-destination";
        const string address = "https://git.example.invalid/team/original.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        RegisterGitHubHost(fixture.Service.Providers, github, "PRIVATE");
        WriteOutcome original = Register(fixture, "url", address, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        RecordEnvelope repository = Scan(fixture, original.Written!.Id, address);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, repository);
        Assert.True(published.Ok, published.Problem?.Message);

        WriteOutcome revised = Repoint(fixture, published.Written!.Id, new JsonObject { ["url"] = address, ["github"] = github });

        Assert.Equal("change.public-unscanned", revised.Problem?.Code);
        Assert.Equal(address, Assert.Single(fixture.Adapter.HistoryObservations));
    }

    [Fact]
    public void AScanOfTheGitHubFieldDoesNotAuthorizePublishingTheDirectAddress()
    {
        const string github = "Example/scanned";
        const string address = "https://git.example.invalid/team/elsewhere.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        RegisterGitHubHost(fixture.Service.Providers, github, "PRIVATE");
        WriteOutcome original = Register(fixture, new JsonObject { ["github"] = github, ["url"] = address }, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        string repository = original.Written!.Id;
        Scan(fixture, repository, "https://github.com/Example/scanned.git");

        WriteOutcome revised = Repoint(fixture, repository, new JsonObject { ["url"] = address }, visibility: "public");

        Assert.Equal("change.public-unscanned", revised.Problem?.Code);
        Assert.Empty(fixture.Adapter.HistoryObservations);
    }

    [Fact]
    public void AnUnresolvableLocationCannotInheritARepositorysPublicStatus()
    {
        const string address = "https://git.example.invalid/team/original.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        WriteOutcome original = Register(fixture, "url", address, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        RecordEnvelope repository = Scan(fixture, original.Written!.Id, address);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, repository);
        Assert.True(published.Ok, published.Problem?.Message);

        // This recorded name cannot identify a GitHub repository and blocks direct resolution of the shared URL.
        WriteOutcome revised = Repoint(fixture, published.Written!.Id,
            new JsonObject { ["url"] = address, ["github"] = "Example/.." });

        Assert.Equal("change.public-unscanned", revised.Problem?.Code);
        Assert.Equal(address, Assert.Single(fixture.Adapter.HistoryObservations));
    }

    [Fact]
    public void APassingScanDoesNotReplaceAVisibilityAnswerFromAnInstalledReader()
    {
        const string github = "Example/visibility";
        const string remote = "https://github.com/Example/visibility.git";
        using var fixture = new ChangesFlowTests.Fixture();
        List<string[]> reads = [];
        RegisterGitHubHost(fixture.Service.Providers, github, null, reads);
        WriteOutcome original = Register(fixture, "github", github, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        RecordEnvelope repository = Scan(fixture, original.Written!.Id, remote);

        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, repository);

        Assert.Equal("change.visibility-unavailable", published.Problem?.Code);
        Assert.Equal("github.com/" + github, Assert.Single(reads)[2]);
        Assert.Equal(remote, Assert.Single(fixture.Adapter.HistoryObservations));
        Assert.Equal(repository.Reference, fixture.Estate.Load().Latest(repository).Reference);
    }

    [Fact]
    public void AnUnreadableHostNeedsAScanAndRevisionInsteadOfAPublicRegistration()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);

        WriteOutcome registration = Register(fixture, "url", "https://git.example.invalid/team/source.git", "public");

        Assert.Equal("change.visibility-unavailable", registration.Problem?.Code);
        Assert.Contains("Register the repository as private", registration.Problem!.Message, StringComparison.Ordinal);
        AssertScanAndRevisionRemedy(registration.Problem);
    }

    [Fact]
    public void ARepositoryKnownOnlyByItsRootCommitCanFollowThePublicRegistrationRefusal()
    {
        string root = new('a', 40);
        const string address = "https://git.example.invalid/team/source.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);

        WriteOutcome refused = Register(fixture, "rootCommit", root, "public");

        Assert.Equal("change.visibility-unavailable", refused.Problem?.Code);
        Assert.Contains("HTTPS address", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("register its clone", refused.Problem.Message, StringComparison.Ordinal);
        AssertScanAndRevisionRemedy(refused.Problem);
        WriteOutcome original = Register(fixture, new JsonObject { ["rootCommit"] = root, ["url"] = address }, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        RecordEnvelope scanned = Scan(fixture, original.Written!.Id, address);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, scanned);
        Assert.True(published.Ok, published.Problem?.Message);
    }

    [Fact]
    public void ADeclaredGitHubRepositoryCanFollowThePublicRevisionRefusalToRecordItsName()
    {
        const string provider = "github-pull-requests";
        const string name = "Example/shared";
        const string address = "https://github.com/Example/shared.git";
        using var fixture = new ChangesFlowTests.Fixture();
        RegisterGitHubHost(fixture.Service.Providers, name, "PUBLIC");
        WriteOutcome original = Register(fixture, "url", address, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        string product = DeclareRepository(fixture, fixture.Product, original.Written!.Id, provider);
        RecordEnvelope repository = fixture.Estate.Load().ById[original.Written.Id];

        WriteOutcome refused = Publish(fixture.Service, fixture.Estate.OperatorId, repository);

        Assert.Equal("change.public-unscanned", refused.Problem?.Code);
        Assert.Contains("location.github", refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("update the product declaration", refused.Problem.Message, StringComparison.Ordinal);
        AssertScanAndRevisionRemedy(refused.Problem);
        WriteOutcome named = Repoint(fixture, repository.Id, new JsonObject { ["url"] = address, ["github"] = name });
        Assert.True(named.Ok, named.Problem?.Message);
        DeclareRepository(fixture, product, named.Written!.Id, provider);
        RecordEnvelope scanned = Scan(fixture, named.Written.Id, address);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, scanned);
        Assert.True(published.Ok, published.Problem?.Message);
    }

    [Fact]
    public void AHostWithoutAVisibilityReaderCannotHaveAPublicationRequest()
    {
        const string address = "https://git.example.invalid/team/source.git";
        using var fixture = new ChangesFlowTests.Fixture();
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        WriteOutcome original = Register(fixture, "url", address, "private");
        Assert.True(original.Ok, original.Problem?.Message);
        RecordEnvelope repository = fixture.Estate.Load().ById[original.Written!.Id];
        JsonObject body = RequestData.Body(fixture.Estate);
        body["askedBy"] = fixture.Estate.OperatorId;
        body["kind"] = "publication";
        body["destination"] = address;
        body["action"] = "Scan the advertised history, record public visibility, and then publish the repository.";

        WriteOutcome requested = fixture.Service.OperatorRequestWrite(new(fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), OperatorRequestTests.Subject(repository)));

        Assert.Equal("operator-request.repository-publication", requested.Problem?.Code);
        AssertScanAndRevisionRemedy(requested.Problem!);
        Assert.Empty(fixture.Estate.Load().Current("operator-request"));
        Scan(fixture, repository.Id, address);
        WriteOutcome published = Publish(fixture.Service, fixture.Estate.OperatorId, repository);
        Assert.True(published.Ok, published.Problem?.Message);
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
        Assert.Equal([destination, destination], fixture.Provider.VisibilityReads);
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

    private static RecordEnvelope Scan(ChangesFlowTests.Fixture fixture, string repository, string remote)
    {
        fixture.Estate.AdmitFileSigner();
        RepositoryClones.Register(fixture.Estate.Estate.Id, repository, fixture.Estate.Root);
        fixture.Adapter.HistorySnapshot = PassingScan([]);
        fixture.Adapter.ObservedHistory = Refs;
        ChangeResponse scan = fixture.Service.ChangesScan(new(null, fixture.Estate.OperatorId, repository));
        Assert.True(scan.Ok, scan.Message + "\n"
            + string.Join("\n", scan.Problem?.Findings.Select(finding => $"{finding.Code}: {finding.Message}") ?? []));
        Assert.Equal(remote, Assert.Single(fixture.Adapter.HistoryScans));
        return fixture.Estate.Load().ById[repository];
    }

    private static void AssertScanAndRevisionRemedy(Problem problem)
    {
        Assert.Contains("vericairn changes scan --history", problem.Message, StringComparison.Ordinal);
        Assert.Contains("revise its resource to public", problem.Message, StringComparison.Ordinal);
    }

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
        Register(fixture, new JsonObject { [locationField] = destination }, visibility);

    private static WriteOutcome Register(ChangesFlowTests.Fixture fixture, JsonObject location, string visibility) =>
        fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId, JsonSerializer.SerializeToElement(new
        {
            kind = "repository",
            name = "Shared source",
            role = "Source",
            location,
            visibility,
        })));

    private static WriteOutcome Repoint(ChangesFlowTests.Fixture fixture, string predecessor, string locationField, string destination) =>
        Repoint(fixture, predecessor, new JsonObject { [locationField] = destination });

    private static WriteOutcome Repoint(ChangesFlowTests.Fixture fixture, string predecessor, JsonObject location, string? visibility = null)
    {
        RecordEnvelope previous = fixture.Estate.Load().ById[predecessor];
        JsonObject body = JsonNode.Parse(previous.Body.GetRawText())!.AsObject();
        body["location"] = location;
        if (visibility is not null) body["visibility"] = visibility;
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
