// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseRetirementReproductionTests
{
    private const string Alpha = "Example/alpha";
    private const string Beta = "Example/beta";
    private const string Earlier = "1.0.0";
    private const string Successor = "2.0.0";

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void RetirementOfTheEarlierCarrierKeepsBothDestinationsHistoricalAndStopsReconciliation(int format)
    {
        using var fixture = new EditionFixture(format);
        fixture.Prepare(Earlier, Alpha);
        // Beta has its own draft and artifact. The missing attachment leaves a failure that could normally be reconciled.
        fixture.Prepare(Earlier, Beta, ["missing-companion.zip"]);
        ReleaseResponse alphaBuild = fixture.Observe(Earlier, Alpha);
        RecordWritten earlierCandidate = fixture.Accept(alphaBuild);
        ReleaseResponse betaFailure = fixture.Observe(Earlier, Beta);
        Assert.Equal("known-failure", betaFailure.Status);

        fixture.SetStatus(fixture.EarlierCarrier, "retired", "Prepare the next edition.");
        fixture.SetStatus(fixture.SuccessorCarrier, "active", "Prepare the next edition.");
        ReleaseResponse unbacked = fixture.Observe(Earlier, Alpha);
        Assert.Equal("candidate", unbacked.Status);
        Assert.Equal(earlierCandidate.Id, unbacked.ReleaseId);
        Assert.NotNull(unbacked.Publish);

        RecordWritten decision = fixture.SelectSuccessor();
        fixture.SetStatus(fixture.EarlierCarrier, "retired", $"Retired under decision {decision.Id}; successor {Successor}. Keep both drafts.");
        Assert.Equal("candidate", fixture.Observe(Earlier, Alpha).Status);
        fixture.SetStatus(fixture.SuccessorCarrier, "active", $"Active under decision {decision.Id}; succeeds {Earlier}.");

        fixture.Prepare(Successor, Alpha);
        fixture.Prepare(Successor, Beta);
        RecordWritten nextCandidate = fixture.Accept(fixture.Observe(Successor, Alpha));
        ReleaseResponse nextBetaBuild = fixture.Observe(Successor, Beta);
        Assert.Equal("observed-success", nextBetaBuild.Status);
        fixture.Provider.Publish(Alpha, "v" + Successor);
        ReleaseResponse published = fixture.Observe(Successor, Alpha);
        Assert.True(published.Ok, published.Message);
        Assert.Equal("published", published.Status);

        fixture.SetStatus(fixture.EarlierCarrier, "active", "Ordinary work status without a decision.");
        ReleaseResponse activeBeta = fixture.Observe(Successor, Beta);
        ReleaseResponse historicalAlpha = fixture.Observe(Earlier, Alpha);
        ReleaseResponse historicalBeta = fixture.Observe(Earlier, Beta);
        int beforeRetry = fixture.Provider.Dispatches.Count;
        ReleaseResponse retry = fixture.Api.ReleaseSubmit(fixture.Request(Earlier, Beta) with
        {
            Reconciliation = "Reviewed the missing attachment on the old draft.",
        });

        Assert.Equal(4, beforeRetry);
        Assert.NotNull(fixture.Api.Record(earlierCandidate.Id));
        Assert.NotNull(fixture.Api.Record(nextCandidate.Id));
        Assert.True(fixture.DraftAt(Earlier, Alpha));
        Assert.True(fixture.DraftAt(Earlier, Beta));
        Assert.True(fixture.DraftAt(Successor, Beta));
        Assert.Equal(0, fixture.Api.Validate().Errors);

        if (format == 2)
        {
            // Preserve the full legacy path, including its product-version lookup and retry of the old operation.
            Assert.Equal(nextCandidate.Id, nextBetaBuild.ReleaseId);
            Assert.Equal("published", activeBeta.Status);
            Assert.Equal(Assert.IsType<RecordWritten>(published.Release).Id, activeBeta.ReleaseId);
            Assert.Equal("candidate", historicalAlpha.Status);
            Assert.Equal(earlierCandidate.Id, historicalAlpha.ReleaseId);
            Assert.NotNull(historicalAlpha.Publish);
            Assert.Equal("known-failure", historicalBeta.Status);
            Assert.True(retry.Ok, retry.Message);
            Assert.Equal("dispatched", retry.Status);
            Assert.Equal(beforeRetry + 1, fixture.Provider.Dispatches.Count);
            Assert.NotNull(fixture.Api.Record(Assert.IsType<RecordWritten>(betaFailure.Operation).Id));
            return;
        }

        Assert.True(activeBeta.Status != "published" && historicalAlpha.Status == "retired" && historicalBeta.Status == "retired"
            && retry.Status == "retired" && !retry.Ok && beforeRetry == fixture.Provider.Dispatches.Count,
            $"Version 2 Beta returned {activeBeta.Status}. Version 1 Alpha returned {historicalAlpha.Status}. " +
            $"Version 1 Beta returned {historicalBeta.Status}. Retrying it returned {retry.Status}, accepted: {retry.Ok}, " +
            $"with {beforeRetry} dispatches before retry and {fixture.Provider.Dispatches.Count} after.");
        Assert.Null(nextBetaBuild.ReleaseId);
        Assert.Null(activeBeta.ReleaseId);
        Assert.Null(activeBeta.Publish);
        Assert.Null(historicalAlpha.Publish);
        Assert.Null(historicalBeta.Publish);
        Assert.Equal(alphaBuild.Operation!, historicalAlpha.Operation);
        Assert.Equal(betaFailure.Operation!, historicalBeta.Operation);
    }

    [Theory]
    [InlineData("withholding")]
    [InlineData("mention")]
    [InlineData("decision mismatch")]
    [InlineData("successor mismatch")]
    [InlineData("earlier mismatch")]
    public void CarrierNotesWithoutTheSameDecisionAndBothVersionsDoNotChangeReleaseAuthority(string citation)
    {
        using var fixture = new EditionFixture(3);
        fixture.Prepare(Earlier, Alpha);
        RecordWritten candidate = fixture.Accept(fixture.Observe(Earlier, Alpha));
        RecordWritten decision = fixture.SelectSuccessor(withhold: citation == "withholding");
        string retired = $"Retired under decision {decision.Id}; successor {Successor}.";
        string active = $"Active under decision {decision.Id}; succeeds {Earlier}.";

        switch (citation)
        {
            case "withholding":
                retired = active = $"The operator withheld release authority in decision {decision.Id}.";
                break;
            case "mention":
                retired = "Previously discussed: " + retired;
                active = "Previously discussed: " + active;
                break;
            case "decision mismatch":
                RecordWritten other = fixture.SelectSuccessor();
                active = $"Active under decision {other.Id}; succeeds {Earlier}.";
                break;
            case "successor mismatch":
                retired = $"Retired under decision {decision.Id}; successor 2.1.0.";
                break;
            case "earlier mismatch":
                active = $"Active under decision {decision.Id}; succeeds 1.1.0.";
                break;
        }

        fixture.SetStatus(fixture.EarlierCarrier, "retired", retired);
        fixture.SetStatus(fixture.SuccessorCarrier, "active", active);

        ReleaseResponse observation = fixture.Observe(Earlier, Alpha);
        Assert.Equal("candidate", observation.Status);
        Assert.Equal(candidate.Id, observation.ReleaseId);
        Assert.NotNull(observation.Publish);
        Assert.Equal(0, fixture.Api.Validate().Errors);
    }

    private sealed class EditionFixture : IDisposable
    {
        private readonly RunEstate run;
        private readonly RecordWritten product;

        internal EditionFixture(long format)
        {
            run = new RunEstate(recordFormat: format, keepOperatorKey: true);
            Api.Providers.Register(Provider);
            ReleaseGateSource.Prepare(Api, Alpha, Provider.HeadSha);
            ReleaseGateSource.Prepare(Api, Beta, Provider.HeadSha);
            product = RunEstate.Ok(Api.NewRecord(new("product", By, JsonSerializer.SerializeToElement(ReleaseLineFixture.ProductBody()))));
            EarlierCarrier = Carrier("REL-1", Earlier, format);
            SuccessorCarrier = Carrier("REL-2", Successor, format);
        }

        private string By => run.Estate.OperatorId;

        internal EstateService Api => run.Service;

        internal FakeReleaseProvider Provider { get; } = new();

        internal RecordWritten EarlierCarrier { get; }

        internal RecordWritten SuccessorCarrier { get; }

        internal ReleaseSubmitRequest Request(string version, string destination) => new(product.Id, version, destination, By,
            Provider: Provider.Provider, Commit: Provider.HeadSha, Expected: product.Hash) { ClientBuild = EstateService.Version };

        internal ReleaseResponse Observe(string version, string destination) =>
            Api.ReleaseObserve(new(version, destination, By, Product: product.Id, Provider: Provider.Provider));

        internal void Prepare(string version, string destination, IReadOnlyList<string>? unattached = null)
        {
            ReleaseResponse submitted = Api.ReleaseSubmit(Request(version, destination));
            Assert.True(submitted.Ok, submitted.Message);
            Provider.CompleteRun(destination, submitted.Run!, true, version,
                [$"{destination.Split('/')[1]}-{version}-linux-x64.zip"], unattached: unattached);
        }

        internal bool? DraftAt(string version, string destination) =>
            Provider.ObserveRelease(destination, "v" + version, new Dictionary<string, string>(StringComparer.Ordinal))?.Draft;

        internal RecordWritten Accept(ReleaseResponse observation)
        {
            Assert.True(observation.Ok, observation.Message);
            RecordWritten candidate = Assert.IsType<RecordWritten>(observation.Candidate);
            RunEstate.Ok(Api.NewRecord(new("acceptance", By,
                RunEstate.Json("""{"statement":"Approve the observed candidate.","basis":[],"self":true}"""),
                $"release:{candidate.Id}:{candidate.Hash}")));
            return candidate;
        }

        internal RecordWritten SelectSuccessor(bool withhold = false) => RunEstate.Ok(Api.NewRecord(new("decision", By, JsonSerializer.SerializeToElement(new
        {
            title = "Select the first public edition",
            statement = withhold
                ? "Withhold retirement of version 1 and selection of version 2."
                : "Retire version 1 and select version 2 as the first public edition.",
            summary = withhold ? "Release authority is withheld." : "Version 2 is the first public edition.",
            synthesis = "Both version 1 drafts and their earlier observations stay in history.",
            effects = new[] { withhold
                ? "Keep both carriers' existing release authority."
                : "Retire the version 1 release carrier and activate the version 2 carrier." },
            affects = new[] { EarlierCarrier.Id, SuccessorCarrier.Id },
            decidedBy = By,
            decidedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            stake = "low",
            notAuthorized = Array.Empty<string>(),
        }))));

        internal void SetStatus(RecordWritten carrier, string status, string note) => RunEstate.Ok(Api.NewRecord(new("work-status", By,
            JsonSerializer.SerializeToElement(new { status, note }), $"work-order:{carrier.Id}:{carrier.Hash}")));

        private RecordWritten Carrier(string key, string version, long format)
        {
            var body = new JsonObject
            {
                ["key"] = key,
                ["kind"] = "ordinary",
                ["title"] = "Prepare release " + version,
                ["intent"] = "Prepare an edition for publication.",
                ["scope"] = new JsonArray("Prepare drafts at the named destinations."),
                ["exitQuestion"] = "Is this edition ready to publish?",
                ["deliverables"] = new JsonArray("Draft release artifacts"),
                ["inputs"] = new JsonArray(),
            };
            if (format >= 3)
                body["releasePlan"] = new JsonObject { ["product"] = product.Id, ["version"] = version };

            JsonElement element = JsonSerializer.SerializeToElement(body);
            return RunEstate.Ok(Api.NewRecord(new("work-order", By, element, Expected: format >= 3 ? PolicyBasis.Hash(element) : null)));
        }

        public void Dispose() => run.Dispose();
    }
}
