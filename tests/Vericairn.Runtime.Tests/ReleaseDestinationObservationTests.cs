// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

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
        string run = fixture.Submit(Version, destination);
        fixture.CompleteBuild(Version, destination, run);
        RecordWritten candidate = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Candidate);
        fixture.Accept(candidate);
        fixture.Provider.Publish(destination, "v" + Version);
        RecordWritten published = Assert.IsType<RecordWritten>(fixture.Observe(Version, destination).Release);

        var model = fixture.Estate.Load();
        RecordEnvelope accepted = model.ById[candidate.Id], observed = model.ById[published.Id];
        Assert.True(ReleaseType.IsPublicationOf(accepted, observed));

        JsonElement url = observed.Body.GetProperty("url");
        string otherUrl = url.GetString()!.Replace(destination, ReleaseDestinationFixture.Beta, StringComparison.Ordinal);
        Assert.NotEqual(url.GetString(), otherUrl);
        using JsonDocument mixedBody = JsonDocument.Parse(observed.Body.GetRawText()
            .Replace(url.GetRawText(), JsonSerializer.Serialize(otherUrl), StringComparison.Ordinal));
        var mixed = new RecordEnvelope(observed.Type, observed.Id, observed.At, observed.By, observed.Subject, observed.Supersedes,
            mixedBody.RootElement, observed.DeclaredHash, observed.ComputedHash, observed.Signatures, observed.Format);
        Assert.False(ReleaseType.IsPublicationOf(accepted, mixed));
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

    private readonly RunEstate run;

    internal ReleaseDestinationFixture(long recordFormat = 3)
    {
        run = new RunEstate(recordFormat: recordFormat, keepOperatorKey: true);
        Product = RunEstate.Ok(Service.NewRecord(new("product", Estate.OperatorId,
            JsonSerializer.SerializeToElement(ReleaseLineFixture.ProductBody()))));
        Service.Providers.Register(Provider);
    }

    internal TestEstate Estate => run.Estate;
    internal RecordWritten Product { get; }
    internal EstateService Service => run.Service;
    internal FakeReleaseProvider Provider { get; } = new();

    internal string Submit(string version, string destination, FakeReleaseProvider? provider = null)
    {
        provider ??= Provider;
        ReleaseGateSource.Prepare(Service, destination, provider.HeadSha);
        ReleaseResponse submitted = Service.ReleaseSubmit(new ReleaseSubmitRequest(Product.Id, version, destination, Estate.OperatorId,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: Product.Hash) { ClientBuild = EstateService.Version });
        Assert.True(submitted.Ok, submitted.Message);
        return Assert.IsType<string>(submitted.Run);
    }

    internal static string Artifact(string version, string destination) => $"widget-{version}-{destination[(destination.IndexOf('/') + 1)..]}-linux-x64.zip";

    internal void CompleteBuild(string version, string destination, string run) =>
        Provider.CompleteRun(destination, run, true, version, [Artifact(version, destination)]);

    internal ReleaseResponse Observe(string version, string destination) =>
        Service.ReleaseObserve(new ReleaseObserveRequest(version, destination, Estate.OperatorId, Product: Product.Id, Provider: Provider.Provider));

    internal ReleaseObservation ProviderState(string version, string destination) =>
        Assert.IsType<ReleaseObservation>(Provider.ObserveRelease(destination, "v" + version, new Dictionary<string, string>(StringComparer.Ordinal)));

    internal void Accept(RecordWritten candidate) =>
        RunEstate.Ok(Service.NewRecord(new NewRecordRequest("acceptance", Estate.OperatorId,
            RunEstate.Json("""{"statement":"Accept the exact candidate.","basis":[],"self":true}"""), $"release:{candidate.Id}:{candidate.Hash}")));

    public void Dispose() => run.Dispose();
}
