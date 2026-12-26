// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The checked release exit (CODE-179) where a version is released at two destinations or its edition is retired (FIX-201), and where the
/// holder of the publish act records what is already public (FIX-210).
/// </summary>
public sealed class ReleaseDestinationProofTests
{
    private const string Version = "1.0.0";
    private const string Alpha = "Example/alpha";
    private const string Beta = "Example/beta";
    private static readonly string[] DecisionEffects = ["Retire version 1 and activate version 2."];
    private static readonly string[] CarrierScope = ["Prepare drafts."];
    private static readonly string[] CarrierDeliverables = ["Draft artifacts"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDraftComparisonActsOnTheSelectedDestinationAlone(bool requiresProof)
    {
        using var fixture = new Fixture(requiresProof);
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha);
        fixture.Complete(Beta, fixture.Submit(Beta));
        ReleaseResponse build = fixture.Observe(Beta);
        Assert.Equal("observed-success", build.Status);
        RecordReference[] records = fixture.Records();

        // Beta has no candidate to compare, so its missing draft is reported as what it is and refuses nothing.
        fixture.Provider.Builds.DeleteDraft(Beta, "v" + Version);
        ReleaseResponse beta = fixture.Observe(Beta);
        Assert.True(beta.Ok, beta.Message);
        Assert.Contains("the provider release is absent", beta.Message, StringComparison.Ordinal);
        Assert.True(beta is { Publish: null, ReleaseId: null, Problem: null });
        ReleaseResponse alpha = fixture.Observe(Alpha);
        Assert.Equal(candidate.Id, alpha.ReleaseId);
        Assert.Contains(Alpha, alpha.Publish, StringComparison.Ordinal);

        // Alpha's own missing draft refuses Alpha's command and says nothing about Beta.
        fixture.Provider.Builds.DeleteDraft(Alpha, "v" + Version);
        alpha = fixture.Observe(Alpha);
        Assert.Equal("release.draft-missing", alpha.Problem?.Code);
        Assert.Null(alpha.Publish);
        Assert.True(fixture.Observe(Beta).Ok);
        Assert.Equal(records, fixture.Records());
    }

    [Fact]
    public void AFailureObservedAgainActsOnTheSelectedDestinationAlone()
    {
        using var fixture = new Fixture();
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha);
        string run = fixture.FailedRun(Beta);
        int records = fixture.Records().Length;

        fixture.Complete(Beta, run);
        ReleaseResponse beta = fixture.Observe(Beta);

        Assert.True(beta.Ok, beta.Message);
        Assert.Equal(("observed-success", run), (beta.Status, beta.Run));
        Assert.Contains("no matching release record", beta.Message, StringComparison.Ordinal);
        Assert.True(beta is { Candidate: null, ReleaseId: null, Publish: null });
        EstateModel model = fixture.Service.Session.Load();
        Assert.Equal(records + 2, model.Records.Count);
        Assert.Equal(["observed-success", "uncertain", "known-failure", "dispatched", "not-started"],
            model.Chain(model.ById[beta.Operation!.Id]).Reverse().Select(id => EstateModel.BodyString(model.ById[id], "status")));
        Assert.Equal(candidate.Id, Assert.Single(model.Current("release")).Id);
        Assert.Contains(Alpha, fixture.Observe(Alpha).Publish, StringComparison.Ordinal);
        Assert.Equal(2, fixture.Provider.Builds.Dispatches.Count);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARetiredEditionsFailureObservedAgainOffersNoCommandAndRecordsNothing(bool retiredWhileReading)
    {
        using var fixture = new Fixture();
        string run = fixture.FailedRun(Alpha);
        fixture.Complete(Alpha, run);
        RecordReference[] records = [];
        void Retire()
        {
            fixture.Provider.Reading = null;
            fixture.RetireEdition();
            records = fixture.Records();
        }
        if (retiredWhileReading) fixture.Provider.Reading = Retire;
        else Retire();
        int reads = fixture.Provider.Reads;

        ReleaseResponse observed = fixture.Observe(Alpha);

        Assert.Equal("retired", observed.Status);
        Assert.False(observed.Ok, observed.Message);
        Assert.True(observed is { Publish: null, Candidate: null, ReleaseId: null });
        Assert.Equal(records, fixture.Records());
        Assert.Empty(fixture.Service.Session.Load().Current("release"));
        Assert.Equal(retiredWhileReading, fixture.Provider.Reads > reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEditionRetiredWhileItsDraftIsReadOffersNoCommand(bool deleted)
    {
        using var fixture = new Fixture();
        fixture.AcceptedCandidate(Alpha);
        Assert.NotNull(fixture.Observe(Alpha).Publish);
        if (deleted) fixture.Provider.Builds.DeleteDraft(Alpha, "v" + Version);
        fixture.Provider.Reading = () =>
        {
            fixture.Provider.Reading = null;
            fixture.RetireEdition();
        };

        ReleaseResponse observed = fixture.Observe(Alpha);

        Assert.Equal("retired", observed.Status);
        Assert.Null(observed.Publish);
        Assert.DoesNotContain("--draft=false", observed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADraftThatCanNoLongerBeProvenNeverBlocksAPublicationAlreadyPublic()
    {
        using var fixture = new Fixture();
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha);
        fixture.Provider.Unproven = true;
        ReleaseResponse draft = fixture.Observe(Alpha);
        Assert.Equal("release.draft-proof", draft.Problem?.Code);
        Assert.Null(draft.Publish);

        fixture.Provider.Builds.Publish(Alpha, "v" + Version);
        ReleaseResponse published = fixture.Observe(Alpha);

        Assert.True(published.Ok, published.Message);
        Assert.Equal(("published", candidate.Id), (published.Status, published.ReleaseId));

        // The recorded publication stands when the provider later shows no release. It has no draft left to compare.
        fixture.Provider.Builds.DeleteDraft(Alpha, "v" + Version);
        ReleaseResponse again = fixture.Observe(Alpha);
        Assert.Equal(("published", published.Release!.Id), (again.Status, again.ReleaseId));
        Assert.Contains("nothing to observe", again.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AHolderRecoversAPublicationWhoseDraftAndFilesCanNoLongerBeCompared()
    {
        using var fixture = new Fixture();
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha);
        RecordWritten earlier = fixture.PublicationByBuilder(candidate);
        JsonObject flow = FlowFixture.Gate();
        flow["steps"] = new JsonArray(ReleasePublicationReservationTests.Publish(fixture.Product.Id, version: Version));
        ReleasePublicationReservationTests.Start(fixture.Run, flow);
        fixture.Provider.Unproven = fixture.Provider.Redirected = fixture.Provider.AnotherFile = true;

        (ReleaseResponse recovered, IReadOnlyList<PresenceNotice> notices, RecordEnvelope[] added, _, int checks) = fixture.WithPresence(() => fixture.Observe(Alpha));

        Assert.True(recovered.Ok, recovered.Message);
        Assert.Contains("observed published again", recovered.Message, StringComparison.Ordinal);
        RecordEnvelope observation = Assert.Single(added);
        Assert.Equal(earlier.Id, observation.Subject?.Id);
        // One signature covers the holder's act and the redirects followed for it.
        Assert.Equal(EstateService.PublicationObservationSignature(Version), Assert.Single(notices[0].Signatures));
        Assert.Equal((1, 1, 1), (notices[0].Count, notices[^1].Made, checks));
        Assert.Equal("Provider followed HTTP 302 from https://api.example.invalid to https://assets.example.invalid.",
            Assert.Single(observation.Body.GetProperty("facts").GetProperty("redirects").EnumerateArray()).GetString());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    /// <summary>Each branch either side added, by the records it signs, with a release at the other destination or without one.</summary>
    [Theory]
    [InlineData("failure observed again", false, "operation", "operation", "release")]
    [InlineData("failure observed again", true, "operation", "operation")]
    [InlineData("missing receipt", false, "operation", "operation", "release")]
    [InlineData("missing receipt", true, "operation", "operation")]
    [InlineData("dispatched build", false, "operation", "release")]
    [InlineData("dispatched build", true, "operation")]
    [InlineData("candidate not recorded", false, "release")]
    [InlineData("redirected publication", false, "release", "observation")]
    public void AnObservationAsksForExactlyTheSignaturesItMakes(string path, bool releasedElsewhere, params string[] expected)
    {
        using var fixture = new Fixture();
        if (releasedElsewhere) fixture.AcceptedCandidate(Alpha);
        string destination = releasedElsewhere ? Beta : Alpha;
        switch (path)
        {
            case "failure observed again":
                fixture.Complete(destination, fixture.FailedRun(destination));
                break;
            case "missing receipt":
                fixture.Provider.DropReceipt = true;
                Assert.Throws<IOException>(() => fixture.Service.ReleaseSubmit(fixture.Request(destination)));
                fixture.Provider.DropReceipt = false;
                fixture.Complete(destination, fixture.Provider.LastRun!);
                break;
            case "dispatched build":
                fixture.Complete(destination, fixture.Submit(destination));
                break;
            case "candidate not recorded":
                fixture.Complete(destination, fixture.Submit(destination));
                Assert.Equal("observed-success", fixture.Service.ReleaseObserve(fixture.Observation(destination) with { Signing = new string('x', 201) }).Status);
                Assert.Empty(fixture.Service.Session.Load().Current("release"));
                break;
            case "redirected publication":
                fixture.AcceptedCandidate(destination);
                fixture.Provider.Builds.Publish(destination, "v" + Version);
                fixture.Provider.Redirected = true;
                break;
        }

        (ReleaseResponse response, IReadOnlyList<PresenceNotice> notices, RecordEnvelope[] added, int sessions, int checks) =
            fixture.WithPresence(() => fixture.Observe(destination));

        Assert.True(response.Ok, response.Message);
        Assert.Equal(expected.Order(StringComparer.Ordinal), added.Select(record => record.Type).Order(StringComparer.Ordinal));
        // Every signature is announced before it is asked for, and no more are announced than are made.
        Assert.Equal(expected.Length, notices.Last(notice => notice.Kind is "announced" or "added").Count);
        Assert.Equal(expected.Length, notices[^1].Made);
        // One list covers every record of an observed build. A single signature, and the redirects' own observation, keep their check.
        bool listed = expected.Length > 1 && path != "redirected publication";
        Assert.Equal((listed ? 1 : 0, listed ? 0 : expected.Length), (sessions, checks));
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("companion signature")]
    [InlineData("validation")]
    [InlineData("record store")]
    [InlineData("object store")]
    public void ARefusedRedirectedPublicationLeavesNeitherARecordNorAnObservation(string refusal)
    {
        using var fixture = new Fixture();
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha);
        fixture.Provider.Builds.Publish(Alpha, "v" + Version);
        fixture.Provider.Redirected = true;
        RecordReference[] records = fixture.Records();
        string[] objects = fixture.Objects();
        string staging = Path.Combine(fixture.Service.Root, ".vericairn", "record-staging");
        string held = Path.Combine(fixture.Service.Root, EstateLayout.ObjectsDirectory, fixture.PublicationHash(candidate)["sha256:".Length..]);
        string temporary = Path.Combine(Path.GetDirectoryName(held)!,
            "." + Path.GetFileName(held) + ".tmp-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        int signatures = 0;
        switch (refusal)
        {
            case "signature" or "companion signature":
                fixture.Service.BeforeSigningRecord = () =>
                {
                    if (++signatures == (refusal == "signature" ? 1 : 2)) throw new InvalidOperationException("The person declined to sign.");
                };
                break;
            case "validation":
                fixture.Service.BeforeValidatingRecords = _ => throw new IOException("The estate could not be read.");
                break;
            case "record store":
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                File.WriteAllText(staging, "not a directory");
                break;
            case "object store":
                fixture.Service.BeforeSigningRecord = () => Directory.CreateDirectory(temporary);
                break;
        }

        ReleaseResponse refused = fixture.Observe(Alpha);

        Assert.False(refused.Ok, refused.Message);
        Assert.True(refused is { Release: null, Status: "candidate" });
        Assert.Equal(records, fixture.Records());
        Assert.Equal(objects, fixture.Objects());

        fixture.Service.BeforeSigningRecord = null;
        fixture.Service.BeforeValidatingRecords = null;
        if (refusal == "record store") File.Delete(staging);
        if (refusal == "object store") Directory.Delete(temporary);
        ReleaseResponse published = fixture.Observe(Alpha);
        Assert.True(published.Ok, published.Message);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope publication = model.ById[published.Release!.Id];
        Assert.True(ReleaseType.IsPublicationOf(model, model.ById[candidate.Id], publication));
        Assert.Single(model.About(publication.Id, "observation"));
        Assert.Equal(objects.Append(fixture.PublicationHash(candidate)).Order(StringComparer.Ordinal), fixture.Objects());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("current")]
    [InlineData("earlier")]
    [InlineData("both")]
    public void ACandidatePinnedInEitherFormIsReadAsTheSameBuild(string form)
    {
        using var fixture = new Fixture();
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha, body => Pin(body, form));
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope accepted = model.ById[candidate.Id];
        JsonElement pin = Assert.Single(ReleaseDestinationBinding.BuildEvidence(accepted));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(ReleaseDestinationBinding.Resolve(model, pin));
        Assert.Equal(form != "earlier", ReleaseDestinationBinding.PinsBuild(accepted));
        Assert.Equal((candidate.Id, "candidate"), fixture.Row(Alpha));
        Assert.Contains(Alpha, fixture.Observe(Alpha).Publish, StringComparison.Ordinal);

        // A candidate written before the estate moved to record format 3 keeps its pin across the move.
        var before = new RecordEnvelope(accepted.Type, accepted.Id, accepted.At, accepted.By, accepted.Subject, accepted.Supersedes, accepted.Body,
            accepted.DeclaredHash, accepted.ComputedHash, accepted.Signatures, 2);
        Assert.True(ReleaseDestinationBinding.FromOperation(operation)!.Matches(model, before));

        fixture.Provider.Builds.Publish(Alpha, "v" + Version);
        ReleaseResponse published = fixture.Observe(Alpha);

        Assert.True(published.Ok, published.Message);
        model = fixture.Service.Session.Load();
        RecordEnvelope publication = model.ById[published.Release!.Id];
        Assert.Equal(ReleaseDestinationBinding.PublicationLocation + operation.Id,
            Assert.Single(ReleaseDestinationBinding.PublicationEvidence(publication)).GetProperty("location").GetString());
        Assert.True(ReleaseType.IsPublicationOf(model, accepted, publication));
        Assert.True(ReleaseType.IsPublicationOf(model, before, publication));
        Assert.Equal((publication.Id, "published"), fixture.Row(Alpha));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void APublicationRecordedFromTheEarlierPinAloneStaysPublished()
    {
        using var fixture = new Fixture();
        RecordWritten candidate = fixture.AcceptedCandidate(Alpha, body => Pin(body, "earlier"));
        fixture.Provider.Builds.Publish(Alpha, "v" + Version);
        ReleaseObservation live = fixture.Provider.Builds.ObserveRelease(Alpha, "v" + Version, new Dictionary<string, string>())!;
        EstateModel model = fixture.Service.Session.Load();
        // The checked exit first recorded a publication without an observation of its own.
        RecordWritten published = RunEstate.Ok(fixture.Service.NewRecord(new("release", fixture.By,
            PolicyFixture.Element(ReleaseFlow.PublishedBody(model.ById[candidate.Id].Body, live)), "product:" + fixture.Product.Id, candidate.Id, Expected: candidate.Hash)));

        Assert.Equal((published.Id, "published"), fixture.Row(Alpha));
        ReleaseResponse observed = fixture.Observe(Alpha);
        Assert.Equal(("published", published.Id), (observed.Status, observed.ReleaseId));
        Assert.Contains("nothing to observe", observed.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACandidateWhosePinsNameDifferentBuildsIsRefused(bool bothForms)
    {
        using var fixture = new Fixture();
        fixture.Complete(Beta, fixture.Submit(Beta));
        fixture.Complete(Alpha, fixture.Submit(Alpha));
        RecordWritten candidate = Assert.IsType<RecordWritten>(fixture.Observe(Alpha).Candidate);
        RecordWritten other = Assert.IsType<RecordWritten>(fixture.Observe(Beta).Operation);
        EstateModel model = fixture.Service.Session.Load();
        JsonObject body = PolicyFixture.Body(model.ById[candidate.Id]);
        if (!bothForms) Pin(body, "earlier");
        body["evidence"]!.AsArray().Add(new JsonObject
        {
            ["summary"] = "Another build.", ["location"] = ReleaseDestinationBinding.EarlierEvidenceLocation + other.Id, ["hash"] = other.Hash,
        });
        WriteOutcome revised = fixture.Service.NewRecord(new("release", fixture.By, PolicyFixture.Element(body), "product:" + fixture.Product.Id,
            candidate.Id, Expected: candidate.Hash));

        // The record rules judge the current form. The earlier form alone was never judged by them and is refused when it is read.
        if (bothForms)
        {
            Assert.False(revised.Ok);
            Assert.Contains(revised.Problem!.Findings, finding => finding.Code == "release.build-operation");
            return;
        }

        fixture.Accept(RunEstate.Ok(revised));
        Assert.Equal((null, null), fixture.Row(Alpha));
        ReleaseResponse refused = fixture.Observe(Alpha);
        Assert.Equal("release.publication-identity", refused.Problem?.Code);
        Assert.Null(refused.Publish);
        fixture.Provider.Builds.Publish(Alpha, "v" + Version);
        Assert.Equal("release.publication-identity", fixture.Observe(Alpha).Problem?.Code);
        Assert.Equal("candidate", EstateModel.BodyString(Assert.Single(fixture.Service.Session.Load().Current("release")), "status"));
    }

    /// <summary>Restates the pin the runtime wrote in the form an earlier build of the checked exit used, or in both.</summary>
    internal static void Pin(JsonObject body, string form)
    {
        JsonArray evidence = body["evidence"]!.AsArray();
        JsonObject pin = Assert.Single(evidence.Select(item => item!.AsObject()),
            item => item["location"]?.GetValue<string>().StartsWith(ReleaseDestinationBinding.EvidenceLocation, StringComparison.Ordinal) == true);
        string earlier = ReleaseDestinationBinding.EarlierEvidenceLocation + pin["location"]!.GetValue<string>()[ReleaseDestinationBinding.EvidenceLocation.Length..];
        if (form == "earlier") pin["location"] = earlier;
        if (form == "both")
            evidence.Add(new JsonObject { ["summary"] = "Exact checked release observation.", ["location"] = earlier, ["hash"] = pin["hash"]!.GetValue<string>() });
    }

    /// <summary>The operator retires a version of a product and selects its successor.</summary>
    internal static void RetireEdition(EstateService service, string by, string product, string version)
    {
        const string successor = "2.0.0";
        RecordWritten earlier = Carrier("REL-1", version), next = Carrier("REL-2", successor);
        string decision = RunEstate.Ok(service.NewRecord(new("decision", by, JsonSerializer.SerializeToElement(new
        {
            title = "Select the first public edition", statement = "Retire version 1 and select version 2.", summary = "Version 2 is the first public edition.",
            synthesis = "The earlier observations stay in history.", effects = DecisionEffects,
            affects = new[] { earlier.Id, next.Id }, decidedBy = by, decidedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            stake = "low", notAuthorized = Array.Empty<string>(),
        })))).Id;
        Status(earlier, "retired", $"Retired under decision {decision}; successor {successor}.");
        Status(next, "active", $"Active under decision {decision}; succeeds {version}.");

        RecordWritten Carrier(string key, string planned)
        {
            JsonElement body = JsonSerializer.SerializeToElement(new
            {
                key, kind = "ordinary", title = "Prepare release " + planned, intent = "Prepare an edition for publication.",
                scope = CarrierScope, exitQuestion = "Is this edition ready?", deliverables = CarrierDeliverables,
                inputs = Array.Empty<object>(), releasePlan = new { product, version = planned },
            });
            return RunEstate.Ok(service.NewRecord(new("work-order", by, body, Expected: PolicyBasis.Hash(body))));
        }

        void Status(RecordWritten carrier, string status, string note) => RunEstate.Ok(service.NewRecord(new("work-status", by,
            JsonSerializer.SerializeToElement(new { status, note }), $"work-order:{carrier.Id}:{carrier.Hash}")));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly RunEstate run = new(recordFormat: 3, keepOperatorKey: true);

        internal Fixture(bool requiresProof = true)
        {
            Provider = new(requiresProof);
            Service.Providers.Register(Provider);
            Product = RunEstate.Ok(Service.NewRecord(new("product", By, PolicyFixture.Element(ReleaseLineFixture.ProductBody()))));
        }

        internal RunEstate Run => run;
        internal string By => run.Estate.OperatorId;
        internal EstateService Service => run.Service;
        internal ProvingProvider Provider { get; }
        internal RecordWritten Product { get; }

        internal ReleaseSubmitRequest Request(string destination)
        {
            string commit = Provider.Builds.HeadSha;
            ReleaseGateSource.Prepare(Service, destination, commit);
            return new(Product.Id, Version, destination, By, commit, "release.yml", Provider: Provider.Provider, Commit: commit, Expected: Product.Hash)
            {
                ClientBuild = EstateService.Version,
            };
        }

        internal ReleaseObserveRequest Observation(string destination) => new(Version, destination, By, Product: Product.Id, Provider: Provider.Provider);

        internal ReleaseResponse Observe(string destination) => Service.ReleaseObserve(Observation(destination));

        internal string Submit(string destination)
        {
            ReleaseResponse submitted = Service.ReleaseSubmit(Request(destination));
            Assert.True(submitted.Ok, submitted.Message);
            return submitted.Run!;
        }

        internal void Complete(string destination, string id, bool success = true) =>
            Provider.Builds.CompleteRun(destination, id, success, Version, [$"widget-{destination.Split('/')[1]}-linux-x64.zip"]);

        internal string FailedRun(string destination)
        {
            string id = Submit(destination);
            Complete(destination, id, success: false);
            Assert.Equal("known-failure", Observe(destination).Status);
            return id;
        }

        internal RecordWritten AcceptedCandidate(string destination, Action<JsonObject>? restate = null)
        {
            Complete(destination, Submit(destination));
            ReleaseResponse observed = Observe(destination);
            Assert.True(observed.Ok, observed.Message);
            RecordWritten candidate = Assert.IsType<RecordWritten>(observed.Candidate);
            if (restate is not null)
            {
                JsonObject body = PolicyFixture.Body(Service.Session.Load().ById[candidate.Id]);
                restate(body);
                candidate = RunEstate.Ok(Service.NewRecord(new("release", By, PolicyFixture.Element(body), "product:" + Product.Id, candidate.Id, Expected: candidate.Hash)));
            }

            Accept(candidate);
            return candidate;
        }

        internal void Accept(RecordWritten candidate) => RunEstate.Ok(Service.NewRecord(new("acceptance", By,
            RunEstate.Json("""{"statement":"Accept the exact candidate.","basis":[],"self":true}"""), $"release:{candidate.Id}:{candidate.Hash}")));

        /// <summary>Records the publication as an earlier runtime let a builder with a grant do.</summary>
        internal RecordWritten PublicationByBuilder(RecordWritten candidate)
        {
            string basis = RunEstate.Ok(Service.NewRecord(new("decision", By, PolicyFixture.Element(TemplateFixture.Decision(run.Estate, "Delegate engineering."))))).Id;
            RunEstate.Ok(Service.NewRecord(new("authority", By, RunEstate.Json($$"""
                {"grantee":"{{run.Estate.BuilderId}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{basis}}"}
                """))));
            Provider.Builds.Publish(Alpha, "v" + Version);
            return ReleasePublicationReservationTests.RecordEarlierPublication(run, candidate,
                Provider.Builds.ObserveRelease(Alpha, "v" + Version, new Dictionary<string, string>())!);
        }

        internal (string? Id, string? Status) Row(string destination)
        {
            ReleaseDestinationStatus row = Assert.Single(Service.Records("operation").Select(record => record.ReleaseDestination)
                .OfType<ReleaseDestinationStatus>(), row => row.Destination == destination);
            return (row.ReleaseId, row.ReleaseStatus);
        }

        internal RecordReference[] Records() =>
            [.. Service.Session.Load().Records.Select(record => record.Reference).OrderBy(record => record.Id, StringComparer.Ordinal)];

        internal string[] Objects() => [.. Service.Session.Objects.List().Order(StringComparer.Ordinal)];

        internal string PublicationHash(RecordWritten candidate)
        {
            JsonElement pin = Assert.Single(ReleaseDestinationBinding.BuildEvidence(Service.Session.Load().ById[candidate.Id]));
            ReleaseObservation live = Provider.Builds.ObserveRelease(Alpha, "v" + Version, new Dictionary<string, string>())!;
            return Vericairn.Records.Hashing.ContentHash.Sha256(ReleaseDestinationBinding.PublicationObservation(ReleaseDestinationBinding.OperationOf(pin),
                pin.GetProperty("hash").GetString()!, live.Url!, live.PublishedAt!));
        }

        internal void RetireEdition() => ReleaseDestinationProofTests.RetireEdition(Service, By, Product.Id, Version);

        /// <summary>Observes with a device that asks for presence, and reports what was announced, signed and opened.</summary>
        internal (ReleaseResponse Response, IReadOnlyList<PresenceNotice> Notices, RecordEnvelope[] Added, int Sessions, int Checks) WithPresence(Func<ReleaseResponse> observe)
        {
            string deviceId = Ulid.NewUlid().Value;
            var custody = new RecordingCustody(VericairnHome.Path());
            var store = new FileKeyStore(VericairnHome.Path());
            string publicKey = RecordSigning.EncodePublicKey(store.Create(deviceId));
            try
            {
                run.Estate.SetClock(DateTimeOffset.UtcNow.AddMinutes(-5));
                run.Estate.Add("device", By, $$"""
                    {"principal":"{{By}}","name":"Presence fixture","platform":"macos","custody":"macos-secure-enclave","algorithm":"ecdsa-p256-sha256","publicKey":"{{publicKey}}","profiles":["embedded"],"presence":"required","purpose":"signing"}
                    """, id: deviceId, signer: new StoreSigner(store, deviceId));
                RunEstate.Ok(Service.DeviceAdmit(new(deviceId, By, "Admit the fixture signer.")));
                Service.KeyStores = [custody];
                var helpers = new List<PresenceHelperStandIn>();
                Service.HostsEmbedded = true;
                Service.PresenceHost = StandInSessions.Host(helpers);
                long cursor = Service.PresencePrompts(new()).Cursor;
                HashSet<string> before = [.. Service.Session.Load().Records.Select(record => record.Id)];

                ReleaseResponse response = RunEstate.WithFixtureKeysOffWorker(observe, run.OperatorDevice);

                return (response, Service.PresencePrompts(new(cursor)).Notices,
                    [.. Service.Session.Load().Records.Where(record => !before.Contains(record.Id))], helpers.Count, custody.Reasons.Count);
            }
            finally
            {
                store.Remove(deviceId);
            }
        }

        public void Dispose() => run.Dispose();
    }

    /// <summary>The in-memory provider with a proof of its own: the receipt's run, observed again, and the draft at its destination.</summary>
    private sealed class ProvingProvider(bool requiresProof) : IReleaseProvider, IReleaseDispatchProof
    {
        internal FakeReleaseProvider Builds { get; } = new();

        /// <summary>Called at the next hosted read.</summary>
        internal Action? Reading { get; set; }

        internal int Reads { get; private set; }
        internal bool Unproven { get; set; }
        internal bool Redirected { get; set; }
        internal bool AnotherFile { get; set; }
        internal bool DropReceipt { get; set; }
        internal string? LastRun { get; private set; }

        public string Provider => Builds.Provider;
        public ProviderDescriptor Descriptor => Builds.Descriptor;
        public bool RequiresDraftProof => requiresProof;

        public DispatchReceipt Dispatch(DispatchRequest request)
        {
            DispatchReceipt receipt = Builds.Dispatch(request);
            LastRun = receipt.RunId;
            return DropReceipt ? throw new IOException("The runtime stopped before the receipt was recorded.") : receipt;
        }

        public string ProofProfile(DispatchRequest request) => "fixture-proof";

        public ReleaseDispatchEvidence? ObserveReceiptProof(DispatchRequest request, string? recordedRunId) =>
            !requiresProof || recordedRunId is null ? null : Prove(request, ObserveRun(request.Destination, recordedRunId));

        public ReleaseDispatchEvidence ObserveReconciliationProof(DispatchRequest request, string? recordedRunId) =>
            Prove(request, ObserveRun(request.Destination, recordedRunId ?? LastRun!));

        private ReleaseDispatchEvidence Prove(DispatchRequest request, RunObservation? run)
        {
            if (Unproven || run is not { Status: "completed" }) return new(Pending: "The fixture cannot prove the run.");
            if (run.Conclusion != "success") return new(FailedRun: run);
            return ObserveRelease(request.Destination, "v" + request.Inputs["version"], request.Settings) is { Draft: true } draft
                ? new(Proof: new(run, draft)) : new(Pending: "The fixture found no draft.");
        }

        public RunObservation? ObserveRun(string destination, string runId)
        {
            Read();
            return Builds.ObserveRun(destination, runId);
        }

        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings)
        {
            Read();
            ReleaseObservation? release = Builds.ObserveRelease(destination, tag, settings);
            if (AnotherFile && release is not null)
                release = release with { Assets = [.. release.Assets, new("another.zip", 1, "sha256:" + new string('d', 64))] };
            return Redirected && release is not null
                ? release with { Redirects = [new("https://api.example.invalid", "https://assets.example.invalid", 302)] } : release;
        }

        public string ManualPublicationCommand(string destination, string tag) => Builds.ManualPublicationCommand(destination, tag);

        private void Read()
        {
            Reads++;
            Reading?.Invoke();
        }
    }
}
