// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

public class ReleaseDestinationObservationTests
{
    private const string Version = "1.0.0";

    [Fact]
    public void AdvancingBetaBuildDoesNotReturnAlphasAcceptedCandidate()
    {
        using var fixture = new ReleaseDestinationFixture();
        (RecordWritten alpha, ReleaseResponse beta) = PrepareDrafts(fixture);

        Assert.Equal("observed-success", beta.Status);
        Assert.True(fixture.ProviderState(Version, ReleaseDestinationFixture.Beta).Draft);
        Assert.True(beta.ReleaseId is null && beta.Candidate is null && beta.Publish is null,
            $"Alpha candidate: {alpha.Id}. Beta build: {beta.Message}");
        Assert.Equal(alpha.Id, Assert.Single(fixture.Service.Releases()).Id);
        Assert.Equal(0, fixture.Service.Check().Errors);
    }

    [Fact]
    public void PublishingAlphaLeavesBetasDraftWithoutInheritedPublication()
    {
        using var fixture = new ReleaseDestinationFixture();
        var (_, betaBuild) = PrepareDrafts(fixture);
        Assert.Equal("observed-success", betaBuild.Status);

        fixture.Provider.Publish(ReleaseDestinationFixture.Alpha, "v" + Version);
        ReleaseResponse alpha = fixture.Observe(Version, ReleaseDestinationFixture.Alpha);
        Assert.Equal("published", alpha.Status);
        Assert.NotNull(alpha.Release);
        JsonElement published = fixture.Service.Record(alpha.Release.Id)!.Envelope.GetProperty("body");
        Assert.Equal(ReleaseDestinationFixture.Alpha, published.GetProperty("repository").GetString());
        Assert.Equal([ReleaseDestinationFixture.Artifact(Version, ReleaseDestinationFixture.Alpha)],
            published.GetProperty("artifacts").EnumerateArray().Select(asset => asset.GetProperty("name").GetString()));

        ReleaseResponse beta = fixture.Observe(Version, ReleaseDestinationFixture.Beta);
        ReleaseObservation betaDraft = fixture.ProviderState(Version, ReleaseDestinationFixture.Beta);
        Assert.True(betaDraft.Draft);
        Assert.Equal(betaDraft.Url, beta.Url);
        Assert.True(beta.Status != "published" && beta.ReleaseId is null && beta.Release is null,
            $"Beta provider draft: {betaDraft.Url}. Beta observation: {beta.Message}");
        Assert.Equal(alpha.Release.Id, Assert.Single(fixture.Service.Releases()).Id);
        Assert.Equal(0, fixture.Service.Check().Errors);
    }

    [Fact]
    public void PublishingBetaCannotSupersedeAlphasAcceptedCandidate()
    {
        using var fixture = new ReleaseDestinationFixture();
        (RecordWritten alpha, ReleaseResponse betaBuild) = PrepareDrafts(fixture);
        Assert.Equal("observed-success", betaBuild.Status);

        fixture.Provider.Publish(ReleaseDestinationFixture.Beta, "v" + Version);
        ReleaseResponse beta = fixture.Observe(Version, ReleaseDestinationFixture.Beta);
        ReleaseResponse alphaAgain = fixture.Observe(Version, ReleaseDestinationFixture.Alpha);

        ReleaseObservation betaPublication = fixture.ProviderState(Version, ReleaseDestinationFixture.Beta);
        Assert.False(betaPublication.Draft);
        Assert.True(fixture.ProviderState(Version, ReleaseDestinationFixture.Alpha).Draft);
        ReleaseRow current = Assert.Single(fixture.Service.Releases());
        JsonElement currentBody = fixture.Service.Record(current.Id)!.Envelope.GetProperty("body");
        string? url = currentBody.TryGetProperty("url", out JsonElement value) ? value.GetString() : null;
        string? repository = currentBody.GetProperty("repository").GetString();
        string? artifact = Assert.Single(currentBody.GetProperty("artifacts").EnumerateArray()).GetProperty("name").GetString();
        var model = fixture.Estate.Load();
        bool isPublication = Vericairn.Records.Types.ReleaseType.IsPublicationOf(model.ById[alpha.Id], model.ById[current.Id]);
        Assert.Equal(0, fixture.Service.Check().Errors);
        Assert.True(current.Id == alpha.Id && current.Hash == alpha.Hash && current.Status == "candidate"
            && beta.Release is null && beta.ReleaseId is null && alphaAgain.Status == "candidate" && alphaAgain.ReleaseId == alpha.Id,
            $"Beta provider published at {betaPublication.Url}. Beta observation: {beta.Message}\n"
            + $"Current release: {current.Status}, repository {repository}, artifact {artifact}, URL {url}. IsPublicationOf Alpha: {isPublication}; estate validation errors: 0.\n"
            + $"Alpha provider is still a draft. Alpha observation: {alphaAgain.Message}");
    }

    [Fact]
    public void ExplicitDestinationCannotPublishForADifferentSelectedProduct()
    {
        using var fixture = new ReleaseDestinationFixture();
        const string destination = ReleaseDestinationFixture.Alpha;
        RecordWritten other = RunEstate.Ok(fixture.Service.NewRecord(new NewRecordRequest("product", fixture.Estate.OperatorId,
            RunEstate.Json("""
                {"name":"Gadget","slug":"gadget","summary":"Another test product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}
                """))));
        string run = fixture.Submit(Version, destination);
        fixture.CompleteBuild(Version, destination, run);
        RecordWritten candidate = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Candidate);
        fixture.Accept(candidate);
        fixture.Provider.Publish(destination, "v" + Version);

        ReleaseResponse observed = fixture.Service.ReleaseObserve(new ReleaseObserveRequest(Version, destination, fixture.Estate.OperatorId,
            Product: other.Id, Provider: fixture.Provider.Provider));
        ReleaseRow current = Assert.Single(fixture.Service.Releases());
        Assert.True(!observed.Ok && observed.Release is null && current.Id == candidate.Id && current.Status == "candidate",
            $"Selected product: {other.Id}. Operation product: {fixture.Product.Id}. Observation: {observed.Message} Current release: {current.Status} ({current.Id}).");
    }

    [Fact]
    public void ASecondProviderAtTheSameDestinationCannotUseTheFirstProvidersCandidate()
    {
        using var fixture = new ReleaseDestinationFixture();
        const string destination = ReleaseDestinationFixture.Alpha;
        var other = new FakeReleaseProvider("other-releases");
        fixture.Service.Providers.Register(other);
        string firstRun = fixture.Submit(Version, destination);
        string otherRun = fixture.Submit(Version, destination, other);
        fixture.CompleteBuild(Version, destination, firstRun);
        other.CompleteRun(destination, otherRun, true, Version, ["other-edition.zip"]);
        RecordWritten candidate = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Candidate);
        fixture.Accept(candidate);

        ReleaseResponse ObserveOther() => fixture.Service.ReleaseObserve(new(Version, destination, fixture.Estate.OperatorId,
            Product: fixture.Product.Id, Provider: other.Provider));

        ReleaseResponse otherBuild = ObserveOther();
        Assert.Equal("observed-success", otherBuild.Status);
        other.Publish(destination, "v" + Version);
        ReleaseResponse observed = ObserveOther();

        Assert.Null(otherBuild.ReleaseId);
        Assert.Null(observed.ReleaseId);
        Assert.Null(observed.Publish);
        Assert.Equal(candidate.Id, Assert.Single(fixture.Service.Releases()).Id);
        Assert.Equal("candidate", fixture.Observe(Version, destination).Status);
    }

    [Fact]
    public void PublicationEvidenceBindsTheObservedUrlToTheAcceptedBuildOperation()
    {
        using var fixture = new ReleaseDestinationFixture();
        const string destination = ReleaseDestinationFixture.Alpha;
        const string otherDestination = ReleaseDestinationFixture.Beta;
        (RecordWritten candidate, ReleaseResponse otherBuild) = PrepareDrafts(fixture);
        fixture.Provider.Publish(destination, "v" + Version);
        fixture.Provider.Publish(otherDestination, "v" + Version);
        RecordWritten published = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Release);
        ReleaseObservation other = fixture.ProviderState(Version, otherDestination);
        string otherUrl = Assert.IsType<string>(other.Url);
        string otherTime = Assert.IsType<string>(other.PublishedAt);

        var model = fixture.Estate.Load();
        RecordEnvelope accepted = model.ById[candidate.Id];
        RecordEnvelope observed = model.ById[published.Id];
        JsonElement buildPin = Assert.Single(ReleaseDestinationBinding.BuildEvidence(accepted));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(ReleaseDestinationBinding.Resolve(model, buildPin));
        var binding = Assert.IsType<ReleaseDestinationBinding>(ReleaseDestinationBinding.FromOperation(operation));
        RecordEnvelope otherOperation = model.ById[Assert.IsType<RecordWritten>(otherBuild.Operation).Id];
        Assert.Equal(candidate.Id, observed.Supersedes);
        Assert.False(Validate(observed).HasErrors);
        Assert.True(binding.Matches(model, observed));

        JsonElement url = observed.Body.GetProperty("url");
        JsonElement publishedAt = observed.Body.GetProperty("publishedAt");
        JsonElement publication = observed.Body.GetProperty("evidence").EnumerateArray().Last();
        JsonElement summary = publication.GetProperty("summary");
        JsonElement hash = publication.GetProperty("hash");
        Assert.NotEqual(url.GetString(), otherUrl);
        string original = observed.Body.GetRawText();
        CheckRefused(original.Replace(url.GetRawText(), JsonSerializer.Serialize(otherUrl), StringComparison.Ordinal));
        CheckRefused(WithFacts(otherUrl, publishedAt.GetString()!));
        string changedTime = RecordParser.FormatTimestamp(publishedAt.Deserialize<DateTimeOffset>().AddSeconds(1));
        CheckRefused(WithFacts(url.GetString()!, changedTime));

        byte[] foreignObservation = CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            operation = new { id = otherOperation.Id, hash = otherOperation.ComputedHash },
            url = otherUrl,
            publishedAt = otherTime,
        }));
        string foreignHash = fixture.Service.Session.Objects.Put(foreignObservation);
        CheckRefused(WithFacts(otherUrl, otherTime).Replace(hash.GetRawText(), JsonSerializer.Serialize(foreignHash), StringComparison.Ordinal));

        model.ObjectReader = _ => null;
        Assert.Contains(Validate(observed), finding => finding.Code == "release.build-operation");
        Assert.False(binding.Matches(model, observed));
        model.ObjectReader = _ => [1, 2, 3];
        Assert.Contains(Validate(observed), finding => finding.Code == "release.build-operation");
        Assert.False(binding.Matches(model, observed));
        Assert.Equal(observed.Id, Assert.Single(fixture.Service.Releases()).Id);

        string WithFacts(string namedUrl, string namedTime) => original
            .Replace(url.GetRawText(), JsonSerializer.Serialize(namedUrl), StringComparison.Ordinal)
            .Replace(publishedAt.GetRawText(), JsonSerializer.Serialize(namedTime), StringComparison.Ordinal)
            .Replace(summary.GetRawText(), JsonSerializer.Serialize($"Observed public at {namedUrl} on {namedTime}."), StringComparison.Ordinal);

        void CheckRefused(string body)
        {
            using JsonDocument parsed = JsonDocument.Parse(body);
            var mixed = new RecordEnvelope(observed.Type, observed.Id, observed.At, observed.By, observed.Subject, observed.Supersedes,
                parsed.RootElement, observed.DeclaredHash, observed.ComputedHash, observed.Signatures, observed.Format);
            Assert.Contains(Validate(mixed), finding => finding.Code == "release.build-operation");
        }

        FindingList Validate(RecordEnvelope publicationRecord)
        {
            var findings = new FindingList();
            new ReleaseType().Validate(new ValidationContext(model, publicationRecord, findings));
            return findings;
        }
    }

    [Theory]
    [InlineData("signature", false)]
    [InlineData("signature", true)]
    [InlineData("validation", false)]
    [InlineData("validation", true)]
    [InlineData("record store", false)]
    [InlineData("object store", false)]
    [InlineData("corrupt object", false)]
    public void ARefusedPublicationLeavesTheEstateUnchangedAndCanBeRetried(string refusal, bool localOnly)
    {
        using var fixture = new ReleaseDestinationFixture(localOnly: localOnly);
        const string destination = ReleaseDestinationFixture.Alpha;
        RecordWritten candidate = fixture.AcceptedCandidate(Version, destination);
        fixture.Provider.Publish(destination, "v" + Version);
        string observation = ContentHash.Sha256(fixture.PublicationObservation(candidate, Version, destination));
        string held = Path.Combine(fixture.Service.Root, EstateLayout.ObjectsDirectory, observation[ContentHash.Prefix.Length..]);
        // The name under which the file store writes these bytes before it moves them into place.
        string temporary = Path.Combine(Path.GetDirectoryName(held)!,
            "." + Path.GetFileName(held) + ".tmp-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string staging = Path.Combine(fixture.Service.Root, ".vericairn", "record-staging");
        string[] records = fixture.Records(), objects = fixture.Objects();

        switch (refusal)
        {
            case "signature":
                fixture.Service.BeforeSigningRecord = () => throw new InvalidOperationException("The person declined to sign.");
                break;
            case "validation":
                fixture.Service.BeforeValidatingRecords = _ => throw new IOException("The estate could not be read.");
                break;
            case "record store":
                // The record's own file cannot be staged, after the observation it pins could have been stored.
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                File.WriteAllText(staging, "not a directory");
                break;
            case "object store":
                // Validation passes, as it reads the staged bytes. Then the store cannot create its temporary file where a folder sits.
                fixture.Service.BeforeSigningRecord = () => Directory.CreateDirectory(temporary);
                break;
            case "corrupt object":
                Directory.CreateDirectory(Path.GetDirectoryName(held)!);
                File.WriteAllText(held, "These bytes are not the observation.");
                objects = fixture.Objects();
                break;
        }

        ReleaseResponse refused = fixture.Observe(Version, destination);

        Assert.False(refused.Ok, refused.Message);
        Assert.Null(refused.Release);
        Assert.Equal("candidate", refused.Status);
        if (refusal == "object store")
        {
            // Only the write to the object store refuses in these words, and they name no path on this machine.
            Assert.Contains("The evidence the record pins could not be retained; no record was written.", refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.Service.Root, refused.Message + refused.Problem?.Message, StringComparison.Ordinal);
        }

        Assert.Equal(records, fixture.Records());
        Assert.Equal(objects, fixture.Objects());
        ReleaseRow current = Assert.Single(fixture.Service.Releases());
        Assert.True(current.Id == candidate.Id && current.Status == "candidate");
        Assert.Equal(0, fixture.Service.Validate().Errors);

        fixture.Service.BeforeSigningRecord = null;
        fixture.Service.BeforeValidatingRecords = null;
        if (refusal == "record store") File.Delete(staging);
        if (refusal == "object store") Directory.Delete(temporary);
        if (refusal == "corrupt object") File.Delete(held);

        ReleaseResponse published = fixture.Observe(Version, destination);
        Assert.True(published.Ok, published.Message);
        Assert.Equal("published", published.Status);
        Assert.Contains(observation, fixture.Objects());
        Assert.Equal(records.Length + 1, fixture.Records().Length);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void PublicationOfAnUnacceptedCandidateLeavesTheEstateUnchanged()
    {
        using var fixture = new ReleaseDestinationFixture();
        const string destination = ReleaseDestinationFixture.Alpha;
        fixture.CompleteBuild(Version, destination, fixture.Submit(Version, destination));
        RecordWritten candidate = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Candidate);
        fixture.Provider.Publish(destination, "v" + Version);
        string[] records = fixture.Records(), objects = fixture.Objects();

        ReleaseResponse refused = fixture.Observe(Version, destination);

        Assert.False(refused.Ok, refused.Message);
        Assert.Equal(records, fixture.Records());
        Assert.Equal(objects, fixture.Objects());
        fixture.Accept(candidate);
        Assert.Equal("published", fixture.Observe(Version, destination).Status);
    }

    [Fact]
    public void ARefusedPublicationKeepsAnObservationTheEstateAlreadyHeld()
    {
        using var fixture = new ReleaseDestinationFixture();
        const string destination = ReleaseDestinationFixture.Alpha;
        RecordWritten candidate = fixture.AcceptedCandidate(Version, destination);
        fixture.Provider.Publish(destination, "v" + Version);
        // A process stopped between the observation and its record leaves the object alone, and the next attempt uses it.
        string held = fixture.Service.Session.Objects.Put(fixture.PublicationObservation(candidate, Version, destination));
        string[] records = fixture.Records(), objects = fixture.Objects();
        string staging = Path.Combine(fixture.Service.Root, ".vericairn", "record-staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        File.WriteAllText(staging, "not a directory");

        Assert.False(fixture.Observe(Version, destination).Ok);
        Assert.Equal(records, fixture.Records());
        Assert.Equal(objects, fixture.Objects());

        File.Delete(staging);
        Assert.Equal("published", fixture.Observe(Version, destination).Status);
        Assert.Equal(objects, fixture.Objects());
        Assert.Contains(held, fixture.Objects());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ABoundPublicationIsCheckedWithAndWithoutItsEstate()
    {
        using var fixture = new ReleaseDestinationFixture();
        const string destination = ReleaseDestinationFixture.Alpha;
        (RecordWritten candidate, ReleaseResponse otherBuild) = PrepareDrafts(fixture);
        fixture.Provider.Publish(destination, "v" + Version);
        RecordWritten published = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Release);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope accepted = model.ById[candidate.Id], observed = model.ById[published.Id];
        RecordEnvelope otherOperation = model.ById[Assert.IsType<RecordWritten>(otherBuild.Operation).Id];
        string url = observed.Body.GetProperty("url").GetString()!, at = observed.Body.GetProperty("publishedAt").GetString()!;
        string operation = Assert.Single(ReleaseDestinationBinding.BuildEvidence(accepted)).GetProperty("location").GetString()![ReleaseDestinationBinding.EvidenceLocation.Length..];

        // Both supported checks read the same bound pair. The estate-aware one is public, so a client can use it too.
        Assert.True(ReleaseType.IsPublicationOf(accepted, observed));
        MethodInfo estateAware = Assert.Single(typeof(ReleaseType).GetMethods(BindingFlags.Public | BindingFlags.Static),
            method => method.Name == nameof(ReleaseType.IsPublicationOf) && method.GetParameters().Length == 3);
        Assert.Equal([typeof(EstateModel), typeof(RecordEnvelope), typeof(RecordEnvelope)], estateAware.GetParameters().Select(parameter => parameter.ParameterType));
        Assert.True(InEstate(accepted, observed));

        // What the pair itself shows is wrong is refused with or without an estate.
        const string foreignUrl = "https://example.invalid/another";
        string later = RecordParser.FormatTimestamp(DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture).AddSeconds(1));
        RefusedByBoth(accepted, Revised(observed, body => body["url"] = foreignUrl));
        RefusedByBoth(accepted, Revised(observed, body => Observed(body, operation, foreignUrl, at, null)));
        RefusedByBoth(accepted, Revised(observed, body => Observed(body, operation, url, later, null)));
        RefusedByBoth(accepted, Revised(observed, body => Observed(body, otherOperation.Id, url, at, Observation(otherOperation, url, at))));
        RefusedByBoth(accepted, Revised(observed, body => body["evidence"]!.AsArray().RemoveAt(body["evidence"]!.AsArray().Count - 1)));
        RefusedByBoth(accepted, Revised(observed, body => body["evidence"]!.AsArray().Insert(0, new JsonObject { ["summary"] = "Added after acceptance." })));
        RefusedByBoth(accepted, Revised(observed, body => body["commit"] = new string('0', 40)));
        RefusedByBoth(accepted, Revised(observed, _ => { }, new RecordReference("product", Ulid(), null)));
        RefusedByBoth(Revised(accepted, body => body["evidence"] = new JsonArray()), observed);
        RefusedByBoth(Revised(accepted, body => body["status"] = "published"), observed);

        // Only the estate resolves the counted operation and holds the observation's bytes.
        RecordEnvelope Unresolved(RecordEnvelope record, bool publication) => Revised(record, body =>
        {
            JsonArray evidence = body["evidence"]!.AsArray();
            JsonObject pin = evidence.Select(item => item!.AsObject()).Single(item =>
                item["location"]?.GetValue<string>().StartsWith(ReleaseDestinationBinding.EvidenceLocation, StringComparison.Ordinal) == true);
            // The ids of a test run can count up by one, so an id near a real one can be real too.
            string absent = accepted.Id[..10] + new string('0', 16);
            Assert.False(model.ById.ContainsKey(absent));
            pin["location"] = ReleaseDestinationBinding.EvidenceLocation + absent;
            if (publication) Observed(body, absent, url, at, CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
            {
                operation = new { id = absent, hash = pin["hash"]!.GetValue<string>() }, url, publishedAt = at,
            })));
        });
        RecordEnvelope elsewhere = Unresolved(accepted, false), elsewherePublished = Unresolved(observed, true);
        Assert.True(ReleaseType.IsPublicationOf(elsewhere, elsewherePublished));
        Assert.False(InEstate(elsewhere, elsewherePublished));
        model.ObjectReader = _ => null;
        Assert.True(ReleaseType.IsPublicationOf(accepted, observed));
        Assert.False(InEstate(accepted, observed));

        bool InEstate(RecordEnvelope earlier, RecordEnvelope latest) => (bool)estateAware.Invoke(null, [model, earlier, latest])!;

        void RefusedByBoth(RecordEnvelope earlier, RecordEnvelope latest)
        {
            Assert.False(ReleaseType.IsPublicationOf(earlier, latest));
            Assert.False(InEstate(earlier, latest));
        }

        static string Ulid() => Vericairn.Records.Identity.Ulid.NewUlid().Value;

        static byte[] Observation(RecordEnvelope operation, string url, string at) => CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            operation = new { id = operation.Id, hash = operation.ComputedHash }, url, publishedAt = at,
        }));

        // Restates the publication's facts and its evidence, with the hash of the observation given, or the one already pinned.
        static void Observed(JsonNode body, string operation, string url, string at, byte[]? observation)
        {
            body["url"] = url;
            body["publishedAt"] = at;
            JsonArray evidence = body["evidence"]!.AsArray();
            JsonObject pin = evidence[^1]!.AsObject();
            pin["location"] = ReleaseDestinationBinding.PublicationLocation + operation;
            pin["summary"] = $"Observed public at {url} on {at}.";
            if (observation is not null) pin["hash"] = ContentHash.Sha256(observation);
        }

        static RecordEnvelope Revised(RecordEnvelope record, Action<JsonNode> change, RecordReference? subject = null)
        {
            JsonNode body = JsonNode.Parse(record.Body.GetRawText())!;
            change(body);
            return new RecordEnvelope(record.Type, record.Id, record.At, record.By, subject ?? record.Subject, record.Supersedes,
                JsonSerializer.SerializeToElement(body), record.DeclaredHash, record.ComputedHash, record.Signatures, record.Format);
        }
    }

    [Fact]
    public void DestinationBindingPreservesFormatTwoObservationBehavior()
    {
        using (var legacy = new ReleaseDestinationFixture(recordFormat: 2))
        {
            (RecordWritten candidate, ReleaseResponse beta) = PrepareDrafts(legacy);
            Assert.Equal("observed-success", beta.Status);
            Assert.Equal(candidate.Id, beta.ReleaseId);
        }

        using var current = new ReleaseDestinationFixture();
        (_, ReleaseResponse currentBeta) = PrepareDrafts(current);
        Assert.Equal("observed-success", currentBeta.Status);
        Assert.Null(currentBeta.ReleaseId);
    }

    private static (RecordWritten Alpha, ReleaseResponse Beta) PrepareDrafts(ReleaseDestinationFixture fixture)
    {
        const string alpha = ReleaseDestinationFixture.Alpha;
        const string beta = ReleaseDestinationFixture.Beta;
        string alphaRun = fixture.Submit(Version, alpha);
        string betaRun = fixture.Submit(Version, beta);
        fixture.CompleteBuild(Version, alpha, alphaRun);
        fixture.CompleteBuild(Version, beta, betaRun);
        Assert.Contains(fixture.ProviderState(Version, alpha).Assets, asset => asset.Name == ReleaseDestinationFixture.Artifact(Version, alpha));
        Assert.Contains(fixture.ProviderState(Version, beta).Assets, asset => asset.Name == ReleaseDestinationFixture.Artifact(Version, beta));

        ReleaseResponse observedAlpha = fixture.Observe(Version, alpha);
        Assert.True(observedAlpha.Ok, observedAlpha.Message);
        RecordWritten candidate = Assert.IsType<RecordWritten>(observedAlpha.Candidate);
        fixture.Accept(candidate);
        return (candidate, fixture.Observe(Version, beta));
    }
}

internal sealed class ReleaseDestinationFixture : IDisposable
{
    internal const string Alpha = "Example/alpha";
    internal const string Beta = "Example/beta";

    private readonly RunEstate? run;
    private readonly string? localRoot;
    private readonly string by;

    internal ReleaseDestinationFixture(long recordFormat = 3, bool localOnly = false)
    {
        if (localOnly)
        {
            localRoot = Directory.CreateTempSubdirectory("vericairn-local-").FullName;
            (Service, by) = OpenLocalOnly(localRoot);
        }
        else
        {
            run = new RunEstate(recordFormat: recordFormat, keepOperatorKey: true);
            Service = run.Service;
            by = run.Estate.OperatorId;
        }

        Product = RunEstate.Ok(Service.NewRecord(new("product", by,
            JsonSerializer.SerializeToElement(ReleaseLineFixture.ProductBody()))));
        Service.Providers.Register(Provider);
    }

    internal TestEstate Estate => run!.Estate;
    internal RecordWritten Product { get; }
    internal EstateService Service { get; }
    internal FakeReleaseProvider Provider { get; } = new();

    private static (EstateService Service, string Operator) OpenLocalOnly(string root)
    {
        PreparedEstate prepared = EstateInitializer.Prepare(root, new EstateInitialization("Local", "local", "Local-only profile.", "Operator", "Example", null,
            "Example/vericairn", new string('b', 40), new DateTimeOffset(2026, 10, 13, 16, 0, 0, TimeSpan.Zero), "local-only"));
        string manifest = Path.Combine(root, EstateLayout.ManifestPath);
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllBytes(manifest, prepared.ManifestBytes);
        using (EstateSession session = EstateSession.Open(root))
        {
            session.Write(prepared.Operator);
            session.Write(prepared.Estate);
        }

        EstateService service = EstateService.Open(root);
        service.Providers = new ProviderRegistry();
        string by = prepared.Operator.Envelope.Id;
        string device = RunEstate.Ok(service.DeviceCreate(new DeviceCreateRequest(by, "Operator's laptop", "file"))).Id;
        RunEstate.Ok(service.DeviceAdmit(new AdmitRequest(device, by, "The first authority.")));
        return (service, by);
    }

    /// <summary>Every record the estate holds, by path and content.</summary>
    internal string[] Records() => [.. Service.Session.Files().Select(file => file.Path + " " + ContentHash.Sha256(file.Bytes)).Order(StringComparer.Ordinal)];

    /// <summary>Every object the estate holds.</summary>
    internal string[] Objects() => [.. Service.Session.Objects.List().Order(StringComparer.Ordinal)];

    internal RecordWritten AcceptedCandidate(string version, string destination)
    {
        CompleteBuild(version, destination, Submit(version, destination));
        RecordWritten candidate = Assert.IsType<RecordWritten>(Observe(version, destination).Candidate);
        Accept(candidate);
        return candidate;
    }

    /// <summary>The bytes the publication of a candidate retains, from what the provider reports now.</summary>
    internal byte[] PublicationObservation(RecordWritten candidate, string version, string destination)
    {
        RecordEnvelope accepted = Service.Session.Load().ById[candidate.Id];
        JsonElement pin = Assert.Single(ReleaseDestinationBinding.BuildEvidence(accepted));
        ReleaseObservation release = ProviderState(version, destination);
        return CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            operation = new { id = pin.GetProperty("location").GetString()![ReleaseDestinationBinding.EvidenceLocation.Length..], hash = pin.GetProperty("hash").GetString() },
            url = release.Url,
            publishedAt = release.PublishedAt,
        }));
    }

    internal string Submit(string version, string destination, FakeReleaseProvider? provider = null)
    {
        provider ??= Provider;
        ReleaseGateSource.Prepare(Service, destination, provider.HeadSha);
        ReleaseResponse submitted = Service.ReleaseSubmit(new ReleaseSubmitRequest(Product.Id, version, destination, by,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: Product.Hash) { ClientBuild = EstateService.Version });
        Assert.True(submitted.Ok, submitted.Message);
        return Assert.IsType<string>(submitted.Run);
    }

    internal static string Artifact(string version, string destination) => $"widget-{version}-{destination[(destination.IndexOf('/') + 1)..]}-linux-x64.zip";

    internal void CompleteBuild(string version, string destination, string run) =>
        Provider.CompleteRun(destination, run, true, version, [Artifact(version, destination)]);

    internal ReleaseResponse Observe(string version, string destination) =>
        Service.ReleaseObserve(new ReleaseObserveRequest(version, destination, by, Product: Product.Id, Provider: Provider.Provider));

    internal ReleaseObservation ProviderState(string version, string destination) =>
        Assert.IsType<ReleaseObservation>(Provider.ObserveRelease(destination, "v" + version, new Dictionary<string, string>(StringComparer.Ordinal)));

    internal void Accept(RecordWritten candidate) =>
        RunEstate.Ok(Service.NewRecord(new NewRecordRequest("acceptance", by,
            RunEstate.Json("""{"statement":"Accept the exact candidate.","basis":[],"self":true}"""), $"release:{candidate.Id}:{candidate.Hash}")));

    public void Dispose()
    {
        run?.Dispose();
        if (localRoot is null) return;
        Service.Dispose();
        Directory.Delete(localRoot, recursive: true);
    }
}
