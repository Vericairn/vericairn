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
    private static readonly string[] DecisionEffects = ["Retire the version 1 release carrier and activate the version 2 carrier."];

    [Fact]
    public void RetirementOfTheEarlierCarrierKeepsBothDestinationsHistoricalAndStopsReconciliation()
    {
        using var fixture = new EditionFixture(3);
        fixture.Prepare(Earlier, Alpha);
        // Beta has its own draft and artifact. The missing attachment leaves a failure that could normally be reconciled.
        fixture.Prepare(Earlier, Beta, ["missing-companion.zip"]);
        ReleaseResponse alphaBuild = fixture.Observe(Earlier, Alpha);
        RecordWritten earlierCandidate = fixture.Accept(alphaBuild);
        ReleaseResponse betaFailure = fixture.Observe(Earlier, Beta);
        Assert.Equal("known-failure", betaFailure.Status);

        fixture.SetBothStatuses("Prepare the next edition.");
        ReleaseResponse unbacked = fixture.Observe(Earlier, Alpha);
        Assert.Equal("candidate", unbacked.Status);
        Assert.Equal(earlierCandidate.Id, unbacked.ReleaseId);
        Assert.NotNull(unbacked.Publish);

        RecordWritten decision = fixture.SelectSuccessor();
        string citation = $"Implements the operator's decision {decision.Id}.";
        fixture.SetStatus(fixture.EarlierCarrier, "retired", citation);
        Assert.Equal("candidate", fixture.Observe(Earlier, Alpha).Status);
        fixture.SetStatus(fixture.SuccessorCarrier, "active", citation);

        fixture.Prepare(Successor, Alpha);
        fixture.Prepare(Successor, Beta);
        RecordWritten nextCandidate = fixture.Accept(fixture.Observe(Successor, Alpha));
        Assert.Equal("observed-success", fixture.Observe(Successor, Beta).Status);
        fixture.Provider.Publish(Alpha, "v" + Successor);
        ReleaseResponse published = fixture.Observe(Successor, Alpha);
        Assert.True(published.Ok, published.Message);
        Assert.Equal("published", published.Status);

        ReleaseResponse activeBeta = fixture.Observe(Successor, Beta);
        ReleaseResponse historicalAlpha = fixture.Observe(Earlier, Alpha);
        ReleaseResponse historicalBeta = fixture.Observe(Earlier, Beta);
        int beforeRetry = fixture.Provider.Dispatches.Count;
        ReleaseResponse retry = fixture.Api.ReleaseSubmit(fixture.Request(Earlier, Beta) with
        {
            Reconciliation = "Reviewed the missing attachment on the old draft.",
        });

        Assert.True(activeBeta.Status != "published" && historicalAlpha.Status == "retired" && historicalBeta.Status == "retired"
            && retry.Status == "retired" && !retry.Ok && beforeRetry == fixture.Provider.Dispatches.Count,
            $"Version 2 Beta returned {activeBeta.Status}. Version 1 Alpha returned {historicalAlpha.Status}. " +
            $"Version 1 Beta returned {historicalBeta.Status}. Retrying it returned {retry.Status}, accepted: {retry.Ok}, " +
            $"with {beforeRetry} dispatches before retry and {fixture.Provider.Dispatches.Count} after.");
        Assert.Null(activeBeta.ReleaseId);
        Assert.Null(activeBeta.Publish);
        Assert.Null(historicalAlpha.Publish);
        Assert.Null(historicalBeta.Publish);
        Assert.Equal(alphaBuild.Operation!, historicalAlpha.Operation);
        Assert.Equal(betaFailure.Operation!, historicalBeta.Operation);
        Assert.NotNull(fixture.Api.Record(earlierCandidate.Id));
        Assert.NotNull(fixture.Api.Record(nextCandidate.Id));
        Assert.True(fixture.DraftAt(Earlier, Alpha));
        Assert.True(fixture.DraftAt(Earlier, Beta));
        Assert.True(fixture.DraftAt(Successor, Beta));
        Assert.Equal(0, fixture.Api.Validate().Errors);
    }

    [Fact]
    public void DecisionBackedCarrierStatusesHaveReleaseAuthorityOnlyInFormatThree()
    {
        using (var legacy = new EditionFixture(2))
        {
            legacy.Prepare(Earlier, Alpha);
            RecordWritten candidate = legacy.Accept(legacy.Observe(Earlier, Alpha));
            RecordWritten decision = legacy.SelectSuccessor();
            legacy.SetBothStatuses($"Implements the operator's decision {decision.Id}.");
            ReleaseResponse observation = legacy.Observe(Earlier, Alpha);
            Assert.Equal("candidate", observation.Status);
            Assert.Equal(candidate.Id, observation.ReleaseId);
            Assert.NotNull(observation.Publish);
            Assert.Equal(0, legacy.Api.Validate().Errors);
        }

        using var fixture = new EditionFixture(3);
        fixture.Prepare(Earlier, Alpha);
        fixture.Accept(fixture.Observe(Earlier, Alpha));
        RecordWritten selected = fixture.SelectSuccessor();
        fixture.SetBothStatuses($"This mentions a different identifier: X{selected.Id}.");
        Assert.Equal("candidate", fixture.Observe(Earlier, Alpha).Status);

        fixture.SetBothStatuses($"Implements the operator's decision `{selected.Id}`.");
        fixture.SetStatus(fixture.EarlierCarrier, "active", "Ordinary work status without a decision.");
        ReleaseResponse historical = fixture.Observe(Earlier, Alpha);
        Assert.Equal("retired", historical.Status);
        Assert.Null(historical.Publish);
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

        internal RecordWritten SelectSuccessor() => RunEstate.Ok(Api.NewRecord(new("decision", By, JsonSerializer.SerializeToElement(new
        {
            title = "Select the first public edition",
            statement = "Retire version 1 and select version 2 as the first public edition.",
            summary = "Version 2 is the first public edition.",
            synthesis = "Both version 1 drafts and their earlier observations stay in history.",
            effects = DecisionEffects,
            affects = new[] { EarlierCarrier.Id, SuccessorCarrier.Id },
            decidedBy = By,
            decidedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            stake = "low",
            notAuthorized = Array.Empty<string>(),
        }))));

        internal void SetBothStatuses(string note)
        {
            SetStatus(EarlierCarrier, "retired", note);
            SetStatus(SuccessorCarrier, "active", note);
        }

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
