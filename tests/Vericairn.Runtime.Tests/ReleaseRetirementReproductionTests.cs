// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseRetirementReproductionTests
{
    private const string Alpha = "Example/alpha";
    private const string Beta = "Example/beta";
    private const string Earlier = "1.0.0";
    private const string Successor = "2.0.0";

    [Fact]
    public void AHolderCannotRecoverThePublishedEditionAfterRetirement()
    {
        using var fixture = new EditionFixture(3);
        RunEstate run = fixture.Run;
        string op = run.Estate.OperatorId;
        string builder = run.Estate.BuilderId;
        RecordWritten grant = RunEstate.Ok(fixture.Api.NewRecord(new("decision", op,
            PolicyFixture.Element(TemplateFixture.Decision(run.Estate, "Delegate release work.")))));
        RunEstate.Ok(fixture.Api.NewRecord(new("authority", op, RunEstate.Json($$"""
            {"grantee":"{{builder}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{grant.Id}}"}
            """))));
        fixture.Prepare(Earlier, Alpha);
        RecordWritten candidate = fixture.Accept(fixture.Observe(Earlier, Alpha));
        fixture.Provider.Publish(Alpha, "v" + Earlier);
        ReleaseObservation live = Assert.IsType<ReleaseObservation>(fixture.Provider.ObserveRelease(Alpha, "v" + Earlier,
            Assert.Single(fixture.Provider.Dispatches).Settings));
        RecordWritten published = ReleasePublicationReservationTests.RecordEarlierPublication(run, candidate, live);
        JsonObject flow = FlowFixture.Gate();
        flow["steps"] = new JsonArray(ReleasePublicationReservationTests.Publish(fixture.Product.Id, version: Earlier));
        string goal = ReleasePublicationReservationTests.Start(run, flow);
        EstateModel model = fixture.Api.Session.Load();
        Assert.Equal("stopped", Assert.Single(FlowPosition.Derive(model, model.ById[goal], DateTimeOffset.UtcNow).Steps).State);

        RecordWritten decision = fixture.SelectSuccessor();
        fixture.SetStatus(fixture.EarlierCarrier, "retired", $"Retired under decision {decision.Id}; successor {Successor}.");
        fixture.SetStatus(fixture.SuccessorCarrier, "active", $"Active under decision {decision.Id}; succeeds {Earlier}.");
        string[] objects = [.. fixture.Api.Session.Objects.List().Order(StringComparer.Ordinal)];
        RecordReference[] records = [.. fixture.Api.Session.Load().Records.OrderBy(record => record.Id, StringComparer.Ordinal).Select(record => record.Reference)];

        ReleaseResponse retired = fixture.Observe(Earlier, Alpha);

        Assert.Equal("retired", retired.Status);
        Assert.Null(retired.Publish);
        Assert.Null(retired.Release);
        Assert.Equal(records, fixture.Api.Session.Load().Records.OrderBy(record => record.Id, StringComparer.Ordinal).Select(record => record.Reference));
        Assert.Equal(objects, fixture.Api.Session.Objects.List().Order(StringComparer.Ordinal));
        Assert.Empty(fixture.Api.Session.Load().About(published.Id, "observation"));
    }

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
            // Preserve the legacy path, including its product-version lookup. The checked path dispatches a version once (CODE-179).
            Assert.Equal(nextCandidate.Id, nextBetaBuild.ReleaseId);
            Assert.Equal("published", activeBeta.Status);
            Assert.Equal(Assert.IsType<RecordWritten>(published.Release).Id, activeBeta.ReleaseId);
            Assert.Equal("candidate", historicalAlpha.Status);
            Assert.Equal(earlierCandidate.Id, historicalAlpha.ReleaseId);
            Assert.NotNull(historicalAlpha.Publish);
            Assert.Equal("known-failure", historicalBeta.Status);
            Assert.False(retry.Ok, retry.Message);
            Assert.Contains(retry.Problem!.Findings, finding => finding.Code == "release.reconcile");
            Assert.Equal(beforeRetry, fixture.Provider.Dispatches.Count);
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

    [Theory]
    [InlineData("1.0.0", "2.0.0-rc.1", "Keep. Then preserve the drafts.")]
    [InlineData("1.0.0", "2.0.0-rc.1", "")]
    [InlineData("1.0.0", "2.0.0", "1.Keep the drafts.")]
    [InlineData("1.0.0-beta.2", "1.0.0-rc.1", " Keep.both-drafts.")]
    [InlineData("1.0.0-rc", "1.0.0-rc.1", " Keep both drafts.")]
    [InlineData("1.0.0-alpha-1.x", "2.0.0-rc-1.2", "Keep-the.drafts.")]
    public void TheOpeningNamesThePairedCarriersVersionWhateverTextFollowsIt(string earlier, string successor, string following)
    {
        using var fixture = new EditionFixture(3, earlier, successor);
        fixture.Prepare(earlier, Alpha);
        fixture.Accept(fixture.Observe(earlier, Alpha));
        RecordWritten decision = fixture.SelectSuccessor();
        fixture.SetStatus(fixture.EarlierCarrier, "retired", $"Retired under decision {decision.Id}; successor {successor}.{following}");
        fixture.SetStatus(fixture.SuccessorCarrier, "active", $"Active under decision {decision.Id}; succeeds {earlier}.{following}");

        ReleaseResponse historical = fixture.Observe(earlier, Alpha);
        Assert.Equal("retired", historical.Status);
        Assert.Null(historical.Publish);
        ReleaseDestinationStatus retired = fixture.Destination(earlier);
        Assert.Equal("retired", retired.EditionStatus);
        Assert.Equal(successor, retired.ActiveVersion);

        fixture.Prepare(successor, Alpha);
        RecordWritten next = fixture.Accept(fixture.Observe(successor, Alpha));
        ReleaseResponse authorized = fixture.Observe(successor, Alpha);
        Assert.Equal("candidate", authorized.Status);
        Assert.Equal(next.Id, authorized.ReleaseId);
        Assert.NotNull(authorized.Publish);
        Assert.Equal("active", fixture.Destination(successor).EditionStatus);
        Assert.Equal(0, fixture.Api.Validate().Errors);
    }

    [Theory]
    [InlineData("2.0.0-rc.10.")]
    [InlineData("2.0.0-rc.")]
    [InlineData("2.0.0-rc.1-Keep.")]
    [InlineData("2.0.0-RC.1.")]
    [InlineData("2.0.0-rc.1")]
    [InlineData("2.0.0-rc.1, then keep the drafts.")]
    [InlineData("2.0.0.")]
    public void AnOpeningThatDoesNotNameThePairedCarriersVersionChangesNothing(string named)
    {
        using var fixture = new EditionFixture(3, successor: "2.0.0-rc.1");
        fixture.Prepare(Earlier, Alpha);
        RecordWritten candidate = fixture.Accept(fixture.Observe(Earlier, Alpha));
        RecordWritten decision = fixture.SelectSuccessor();
        fixture.SetStatus(fixture.EarlierCarrier, "retired", $"Retired under decision {decision.Id}; successor {named}");
        fixture.SetStatus(fixture.SuccessorCarrier, "active", $"Active under decision {decision.Id}; succeeds {Earlier}.");

        ReleaseResponse observation = fixture.Observe(Earlier, Alpha);
        Assert.Equal("candidate", observation.Status);
        Assert.Equal(candidate.Id, observation.ReleaseId);
        Assert.NotNull(observation.Publish);
        Assert.Null(fixture.Destination(Earlier).EditionStatus);
        Assert.Equal(0, fixture.Api.Validate().Errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOpeningNamesTheLongerOfTwoCarriersOfItsDecision(bool activateTheNamedCarrier)
    {
        using var fixture = new EditionFixture(3, successor: "2.0.0-rc.1");
        // This version followed by a period is the start of the successor's version, and it is planned under the same decision.
        RecordWritten shorter = fixture.AddCarrier("REL-3", "2.0.0-rc");
        fixture.Prepare(Earlier, Alpha);
        fixture.Accept(fixture.Observe(Earlier, Alpha));
        RecordWritten decision = fixture.SelectSuccessor(also: shorter);
        fixture.SetStatus(fixture.EarlierCarrier, "retired", $"Retired under decision {decision.Id}; successor 2.0.0-rc.1.");
        fixture.SetStatus(activateTheNamedCarrier ? fixture.SuccessorCarrier : shorter, "active", $"Active under decision {decision.Id}; succeeds {Earlier}.");

        ReleaseResponse observation = fixture.Observe(Earlier, Alpha);
        Assert.Equal(activateTheNamedCarrier ? "retired" : "candidate", observation.Status);
        Assert.Equal(activateTheNamedCarrier ? "2.0.0-rc.1" : null, fixture.Destination(Earlier).ActiveVersion);
    }

    private sealed class EditionFixture : IDisposable
    {
        private readonly RunEstate run;
        private readonly RecordWritten product;
        private readonly long format;

        internal EditionFixture(long format, string earlier = Earlier, string successor = Successor)
        {
            this.format = format;
            run = new RunEstate(recordFormat: format, keepOperatorKey: true);
            Api.Providers.Register(Provider);
            ReleaseGateSource.Prepare(Api, Alpha, Provider.HeadSha);
            ReleaseGateSource.Prepare(Api, Beta, Provider.HeadSha);
            product = RunEstate.Ok(Api.NewRecord(new("product", By, JsonSerializer.SerializeToElement(ReleaseLineFixture.ProductBody()))));
            EarlierCarrier = AddCarrier("REL-1", earlier);
            SuccessorCarrier = AddCarrier("REL-2", successor);
        }

        private string By => run.Estate.OperatorId;

        internal EstateService Api => run.Service;

        internal RunEstate Run => run;

        internal RecordWritten Product => product;

        internal FakeReleaseProvider Provider { get; } = new();

        internal RecordWritten EarlierCarrier { get; }

        internal RecordWritten SuccessorCarrier { get; }

        internal ReleaseSubmitRequest Request(string version, string destination) => new(product.Id, version, destination, By,
            Provider: Provider.Provider, Commit: Provider.HeadSha, Expected: product.Hash) { ClientBuild = EstateService.Version };

        internal ReleaseResponse Observe(string version, string destination) =>
            Api.ReleaseObserve(new(version, destination, By, Product: product.Id, Provider: Provider.Provider));

        internal ReleaseDestinationStatus Destination(string version) => Assert.IsType<ReleaseDestinationStatus>(
            Assert.Single(Api.Records("operation"), record => record.Envelope.GetProperty("body").TryGetProperty("target", out JsonElement target)
                && target.TryGetProperty("version", out JsonElement named) && named.GetString() == version).ReleaseDestination);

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

        internal RecordWritten SelectSuccessor(bool withhold = false, RecordWritten? also = null) => RunEstate.Ok(Api.NewRecord(new("decision", By, JsonSerializer.SerializeToElement(new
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
            affects = also is null ? new[] { EarlierCarrier.Id, SuccessorCarrier.Id } : new[] { EarlierCarrier.Id, SuccessorCarrier.Id, also.Id },
            decidedBy = By,
            decidedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            stake = "low",
            notAuthorized = Array.Empty<string>(),
        }))));

        internal void SetStatus(RecordWritten carrier, string status, string note) => RunEstate.Ok(Api.NewRecord(new("work-status", By,
            JsonSerializer.SerializeToElement(new { status, note }), $"work-order:{carrier.Id}:{carrier.Hash}")));

        internal RecordWritten AddCarrier(string key, string version)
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
