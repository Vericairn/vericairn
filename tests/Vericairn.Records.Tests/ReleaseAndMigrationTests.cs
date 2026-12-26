// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public class ReleaseAndMigrationTests
{
    private const string Product = """{"name":"Example","slug":"example","summary":"A product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""";
    private const string Candidate = """{"version":"0.1.0","repository":"Example/example","commit":"0123456789abcdef0123456789abcdef01234567","status":"candidate","artifacts":[{"name":"vericairn-0.1.0-linux-x64.zip","hash":"sha256:1111111111111111111111111111111111111111111111111111111111111111","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[1],"writes":1},"evidence":[{"summary":"Tests passed."}],"qualified":["linux-x64"],"signing":"unsigned developer build","limitations":[]}""";

    [Fact]
    public void PublicationNeedsTheOperatorsAcceptanceOfTheExactCandidate()
    {
        using var estate = new TestEstate();
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        RecordEnvelope candidate = estate.Add("release", estate.BuilderId, Candidate, new RecordReference("product", product.Id, null));
        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.Contains("Releases:", EstateStatus.Render(model, EstateChecks.Run(model)), StringComparison.Ordinal);

        string published = Candidate.Replace("\"status\":\"candidate\"", "\"status\":\"published\",\"publishedAt\":\"2026-10-13T20:00:00Z\",\"url\":\"https://example.invalid/releases/0.1.0\"", StringComparison.Ordinal);
        RecordEnvelope premature = estate.Add("release", estate.BuilderId, published, new RecordReference("product", product.Id, null), supersedes: candidate.Id);
        Assert.Contains(estate.Load().Findings, f => f.Code == "release.unaccepted" && f.Severity == Severity.Error && f.Location == premature.ExpectedPath);
        estate.Add("acceptance", estate.BuilderId, """{"statement":"I accept my own release.","basis":[],"self":true}""", candidate.Reference);
        Assert.Contains(estate.Load().Findings, f => f.Code == "acceptance.policy");

        using var accepted = new TestEstate();
        Grant(accepted);
        RecordEnvelope product2 = accepted.Add("product", accepted.OperatorId, Product);
        RecordEnvelope candidate2 = accepted.Add("release", accepted.BuilderId, Candidate, new RecordReference("product", product2.Id, null));
        accepted.Add("acceptance", accepted.OperatorId, """{"statement":"Accepted from the recorded evidence.","basis":[],"self":false}""", candidate2.Reference);
        RecordEnvelope release = accepted.Add("release", accepted.BuilderId, published, new RecordReference("product", product2.Id, null), supersedes: candidate2.Id);
        accepted.Add("migration", accepted.BuilderId, $$"""{"fromPin":"source Example/example@0123456789ab","toPin":"release 0.1.0","fromFormat":1,"toFormat":1,"migrations":[],"changes":["manifest pinned to release 0.1.0"],"release":"{{release.Id}}"}""");
        model = accepted.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.Contains("\"releases\"", EstateStatus.RenderJson(model, EstateChecks.Run(model)), StringComparison.Ordinal);
        Assert.DoesNotContain(model.Findings, f => f.Code is "acceptance.unresolved" or "record.subject-stale");
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void AStoredPublicationKeepsItsAdmissionInEitherRecordOrder(int seconds, bool acceptanceFirst)
    {
        using var estate = new TestEstate(3);
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        RecordEnvelope candidate = estate.Add("release", estate.BuilderId, Candidate, product.Reference);
        var publicationAt = new DateTimeOffset(2026, 10, 13, 20, 0, 0, TimeSpan.Zero);
        estate.SetClock(publicationAt.AddSeconds(seconds - 1));
        RecordEnvelope acceptance = estate.Add("acceptance", estate.OperatorId,
            """{"statement":"Accepted from the recorded evidence.","basis":[],"self":false}""", candidate.Reference,
            id: acceptanceFirst ? "01M00000000000000000000001" : "01M00000000000000000000003");
        estate.SetClock(publicationAt.AddSeconds(-1));
        string body = Candidate.Replace("\"status\":\"candidate\"", "\"status\":\"published\",\"publishedAt\":\"2026-10-13T20:00:00Z\",\"url\":\"https://example.invalid/releases/0.1.0\"", StringComparison.Ordinal);
        RecordEnvelope publication = estate.Add("release", estate.BuilderId, body, product.Reference, supersedes: candidate.Id,
            id: "01M00000000000000000000002");

        Assert.Equal(acceptanceFirst, GoalRules.Before(acceptance, publication));
        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
    }

    [Theory]
    [InlineData("01M00000000000000000000001", false)]
    [InlineData("01M00000000000000000000003", true)]
    [InlineData("01M00000000000000000000005", false)]
    public void PublicationUsesTheAcceptanceStandingAtItsPlaceInTheRecordOrder(string publicationId, bool accepted)
    {
        using var estate = new TestEstate();
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        var subject = new RecordReference("product", product.Id, null);
        RecordEnvelope candidate = estate.Add("release", estate.BuilderId, Candidate, subject);
        RecordEnvelope other = estate.Add("release", estate.BuilderId, Candidate.Replace("\"version\":\"0.1.0\"", "\"version\":\"0.2.0\"", StringComparison.Ordinal), subject);
        const string Accept = """{"statement":"Accepted from the recorded evidence.","basis":[],"self":false}""";
        var clock = new DateTimeOffset(2026, 10, 13, 20, 0, 0, TimeSpan.Zero);
        estate.SetClock(clock);
        RecordEnvelope first = estate.Add("acceptance", estate.OperatorId, Accept, candidate.Reference, id: "01M00000000000000000000002");
        estate.SetClock(clock);
        RecordEnvelope replacement = estate.Add("acceptance", estate.OperatorId, Accept, other.Reference, supersedes: first.Id, id: "01M00000000000000000000004");
        Assert.False(estate.Load().Findings.HasErrors);

        // The acceptance, publication and replacement share a second. The publication's recorded position decides.
        estate.SetClock(clock);
        string published = Candidate.Replace("\"status\":\"candidate\"", "\"status\":\"published\",\"publishedAt\":\"2026-10-13T20:00:00Z\",\"url\":\"https://example.invalid/releases/0.1.0\"", StringComparison.Ordinal);
        RecordEnvelope publication = estate.Add("release", estate.BuilderId, published, subject, supersedes: candidate.Id, id: publicationId);
        Assert.Equal(first.At, publication.At);
        Assert.Equal(replacement.At, publication.At);
        AssertPublicationAdmission(estate, publication, accepted);
    }

    [Theory]
    [InlineData("01M00000000000000000000002", false)]
    [InlineData("01M00000000000000000000004", true)]
    public void ReconciliationChangesPublicationAdmissionOnlyAtItsRecordedPosition(string reconciliationId, bool remainsValid)
    {
        using var estate = new TestEstate(3);
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        var subject = new RecordReference("product", product.Id, null);
        RecordEnvelope candidate = estate.Add("release", estate.BuilderId, Candidate, subject);
        RecordEnvelope other = estate.Add("release", estate.BuilderId, Candidate.Replace("\"version\":\"0.1.0\"", "\"version\":\"0.2.0\"", StringComparison.Ordinal), subject);
        const string Accept = """{"statement":"Accepted from the recorded evidence.","basis":[],"self":false}""";
        RecordEnvelope initial = estate.Add("acceptance", estate.OperatorId, Accept, other.Reference);
        RecordEnvelope accepted = estate.Add("acceptance", estate.OperatorId, Accept, candidate.Reference, supersedes: initial.Id);
        DateTimeOffset beforeKept = estate.Clock;
        var publicationSecond = new DateTimeOffset(2026, 10, 13, 20, 0, 0, TimeSpan.Zero);
        estate.SetClock(publicationSecond.AddSeconds(-1));
        string published = Candidate.Replace("\"status\":\"candidate\"", "\"status\":\"published\",\"publishedAt\":\"2026-10-13T20:00:00Z\",\"url\":\"https://example.invalid/releases/0.1.0\"", StringComparison.Ordinal);
        RecordEnvelope publication = estate.Add("release", estate.BuilderId, published, subject, supersedes: candidate.Id, id: "01M00000000000000000000003");
        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));

        // A separate line wrote the sibling earlier. Reconciliation withdraws the acceptance used to publish.
        estate.SetClock(beforeKept);
        RecordEnvelope kept = estate.Add("acceptance", estate.OperatorId, Accept, other.Reference, supersedes: initial.Id);
        estate.SetClock(publicationSecond.AddSeconds(-1));
        RecordEnvelope reconciliation = estate.Add("reconciliation", estate.OperatorId,
            $$"""{"kept":"{{kept.Id}}","withdrawn":["{{accepted.Id}}"],"note":"Keep the other acceptance going forward."}""",
            new RecordReference("acceptance", initial.Id, null), id: reconciliationId);
        estate.SetClock(publicationSecond.AddSeconds(-1));
        RecordEnvelope after = estate.Add("acceptance", estate.OperatorId, Accept, other.Reference, id: "01M00000000000000000000005");
        Assert.Equal(publication.At, reconciliation.At);
        Assert.Equal(reconciliation.At, after.At);

        model = estate.Load();
        AssertPublicationAdmission(estate, publication, remainsValid);
        Assert.Equal(remainsValid, model.IsCurrentAt(accepted, publication));
        Assert.True(model.IsCurrentAt(accepted, reconciliation));
        Assert.False(model.IsCurrentAt(accepted, after));
        Assert.False(model.IsCurrent(accepted));
        Assert.Equal(kept.Id, model.Latest(accepted).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReconciliationCannotRestoreAnAcceptanceReplacedBeforePublication(bool keepFirst)
    {
        using var estate = new TestEstate(3);
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        var subject = new RecordReference("product", product.Id, null);
        RecordEnvelope candidate = estate.Add("release", estate.BuilderId, Candidate, subject);
        RecordEnvelope other = estate.Add("release", estate.BuilderId, Candidate.Replace("\"version\":\"0.1.0\"", "\"version\":\"0.2.0\"", StringComparison.Ordinal), subject);
        const string accept = """{"statement":"Accepted from the recorded evidence.","basis":[],"self":false}""";
        RecordEnvelope original = estate.Add("acceptance", estate.OperatorId, accept, candidate.Reference);
        RecordEnvelope first = estate.Add("acceptance", estate.OperatorId, accept, other.Reference, supersedes: original.Id);
        DateTimeOffset beforePublication = estate.Clock;

        estate.SetClock(beforePublication.AddSeconds(1));
        RecordEnvelope second = estate.Add("acceptance", estate.OperatorId, accept, other.Reference, supersedes: original.Id);
        RecordEnvelope kept = keepFirst ? first : second;
        RecordEnvelope withdrawn = keepFirst ? second : first;
        estate.Add("reconciliation", estate.OperatorId,
            $$"""{"kept":"{{kept.Id}}","withdrawn":["{{withdrawn.Id}}"],"note":"Keep one revision."}""",
            new RecordReference("acceptance", original.Id, null));
        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.Equal(kept.Id, model.Latest(original).Id);

        // The attempted publication falls between the first and second replacements.
        estate.SetClock(beforePublication);
        string published = Candidate.Replace("\"status\":\"candidate\"", "\"status\":\"published\",\"publishedAt\":\"2026-10-13T20:00:00Z\",\"url\":\"https://example.invalid/releases/0.1.0\"", StringComparison.Ordinal);
        RecordEnvelope publication = estate.Add("release", estate.BuilderId, published, subject, supersedes: candidate.Id);
        model = estate.Load();
        AssertPublicationAdmission(estate, publication, accepted: false);
        Assert.False(model.IsCurrentAt(original, publication));
    }

    private static void AssertPublicationAdmission(TestEstate estate, RecordEnvelope publication, bool accepted)
    {
        EstateModel stored = estate.Load();
        Assert.False(stored.Findings.HasErrors, string.Join("\n", stored.Findings));
        if (accepted)
        {
            Assert.DoesNotContain(stored.Findings, f => f.Location == publication.ExpectedPath && f.Code == "release.acceptance-history");
        }
        else
        {
            Finding information = Assert.Single(stored.Findings,
                f => f.Location == publication.ExpectedPath && f.Code == "release.acceptance-history");
            Assert.Equal(Severity.Info, information.Severity);
            Assert.Contains("record order", information.Message, StringComparison.Ordinal);
        }

        EstateModel proposed = EstateLoader.Load(estate.Root, EstateLoader.EnumerateRecordFiles(estate.Root), null,
            proposedRecords: new HashSet<RecordReference> { publication.Reference });
        if (accepted)
        {
            Assert.False(proposed.Findings.HasErrors, string.Join("\n", proposed.Findings));
        }
        else
        {
            Finding error = Assert.Single(proposed.Findings, f => f.Severity == Severity.Error);
            Assert.Equal("release.unaccepted", error.Code);
            Assert.Equal(publication.ExpectedPath, error.Location);
        }
    }

    [Fact]
    public void EarlierUnboundPublicationKeepsItsAcceptanceAcrossProductRevisions()
    {
        using var fixture = new ReleaseLineFixture();
        var candidateBody = ReleaseLineFixture.Body();
        RecordEnvelope candidate = fixture.Candidate(candidateBody);
        RecordEnvelope acceptance = fixture.Estate.Add("acceptance", fixture.Estate.OperatorId,
            """{"statement":"Accepted the candidate.","basis":[],"self":true}""", candidate.Reference);

        var revisedProduct = ReleaseLineFixture.ProductBody();
        revisedProduct["summary"] = "The same product with an updated description.";
        fixture.ReviseProduct(revisedProduct);
        candidateBody["status"] = "published";
        candidateBody["publishedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        candidateBody["url"] = "https://example.invalid/releases/2.1.0";
        RecordEnvelope published = fixture.Candidate(candidateBody, candidate.Id);

        EstateModel model = fixture.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.NotEqual(candidate.Subject!.Id, published.Subject!.Id);
        // The two revisions name different product records. Only the estate shows that they are one product.
        Assert.False(ReleaseType.IsPublicationOf(candidate, published));
        Assert.True(InEstate(model, candidate, published));
        Assert.DoesNotContain(model.Findings, finding => finding.Location == acceptance.ExpectedPath
            && finding.Code is "acceptance.unresolved" or "record.subject-stale");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AnUnboundPublicationKeepsItsCandidatesProductFromFormatThree(long format)
    {
        using var fixture = new ReleaseLineFixture(format);
        RecordEnvelope other = fixture.Estate.Add("product", fixture.Estate.OperatorId, Product.Replace("\"slug\":\"example\"", "\"slug\":\"other\"", StringComparison.Ordinal));
        var body = ReleaseLineFixture.Body();
        RecordEnvelope candidate = fixture.Candidate(body);
        body["status"] = "published";
        body["publishedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        body["url"] = "https://example.invalid/releases/2.1.0";
        RecordEnvelope published = fixture.Candidate(body, candidate.Id);
        RecordEnvelope elsewhere = Publication(new RecordReference("product", other.Id, null));
        EstateModel model = fixture.Estate.Load();

        Assert.True(ReleaseType.IsPublicationOf(candidate, published));
        // Earlier formats keep their reading, which compares the release bodies alone.
        Assert.Equal(format < 3, ReleaseType.IsPublicationOf(candidate, elsewhere));
        Assert.Equal(format < 3, ReleaseType.IsPublicationOf(candidate, Publication(null)));
        Assert.True(InEstate(model, candidate, published));
        Assert.Equal(format < 3, InEstate(model, candidate, elsewhere));
        Assert.Equal(format < 3, InEstate(model, candidate, Publication(null)));

        RecordEnvelope Publication(RecordReference? subject) => new(published.Type, published.Id, published.At, published.By, subject, published.Supersedes,
            published.Body, published.DeclaredHash, published.ComputedHash, published.Signatures, published.Format);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PublicationNeverCountsWhenItsBuildPinsDisagree(long format)
    {
        using var fixture = new ReleaseLineFixture(format);
        var body = ReleaseLineFixture.Body();
        string first = Vericairn.Records.Identity.Ulid.NewUlid().Value;
        string second = Vericairn.Records.Identity.Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        body["evidence"] = new JsonArray(
            new JsonObject { ["summary"] = "Build.", ["location"] = "release-build-operation:" + first, ["hash"] = hash },
            new JsonObject { ["summary"] = "Earlier build.", ["location"] = "operation:" + second, ["hash"] = hash });
        RecordEnvelope candidate = fixture.Candidate(body);
        body["status"] = "published";
        body["publishedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        body["url"] = "https://example.invalid/releases/2.1.0";
        RecordEnvelope published = fixture.Candidate(body, candidate.Id);

        EstateModel model = fixture.Estate.Load();
        Assert.False(ReleaseType.IsPublicationOf(candidate, published));
        Assert.False(InEstate(model, candidate, published));
        Assert.Contains(model.Findings, finding => finding.Location == candidate.ExpectedPath && finding.Code == "release.build-operation");
        Assert.Contains(model.Findings, finding => finding.Location == published.ExpectedPath && finding.Code == "release.build-operation");
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public void APublicationKeepsItsCandidatesOneBuildWhicheverAcceptanceAdmitsIt(long format, bool acceptedFirst)
    {
        // The publication itself pins one build. Only its candidate's two forms disagree, whether its acceptance stood then or came later.
        using var fixture = new ReleaseLineFixture(format);
        var body = ReleaseLineFixture.Body();
        string hash = "sha256:" + new string('a', 64);
        var pin = new JsonObject { ["summary"] = "Build.", ["location"] = "release-build-operation:01M00000000000000000000001", ["hash"] = hash };
        body["evidence"] = new JsonArray(pin.DeepClone(),
            new JsonObject { ["summary"] = "Earlier build.", ["location"] = "operation:01M00000000000000000000002", ["hash"] = hash });
        RecordEnvelope candidate = fixture.Candidate(body);
        if (acceptedFirst) Accept();
        body["evidence"] = new JsonArray(pin.DeepClone());
        body["status"] = "published";
        body["publishedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        body["url"] = "https://example.invalid/releases/2.1.0";
        RecordEnvelope published = fixture.Candidate(body, candidate.Id);
        if (!acceptedFirst) Accept();

        Finding[] findings = [.. fixture.Estate.Load().Findings.Where(finding => finding.Location == published.ExpectedPath)];

        Assert.Equal("release.build-operation", Assert.Single(findings, finding => finding.Severity == Severity.Error).Code);
        Assert.Equal(!acceptedFirst, findings.Any(finding => finding.Code == "release.acceptance-history"));

        void Accept() => fixture.Estate.Add("acceptance", fixture.Estate.OperatorId,
            """{"statement":"Accept the exact build.","basis":[],"self":true}""", candidate.Reference);
    }

    // Read as a client reads it: the estate-aware check is part of the public type.
    private static bool InEstate(EstateModel model, RecordEnvelope candidate, RecordEnvelope latest) => (bool)Assert.Single(
        typeof(ReleaseType).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static),
        method => method.Name == nameof(ReleaseType.IsPublicationOf) && method.GetParameters().Length == 3).Invoke(null, [model, candidate, latest])!;

    [Fact]
    public void ARecordAboutAReleaseWithdrawnSinceIsInformationNamingTheWithdrawal()
    {
        using var estate = new TestEstate();
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        var subject = new RecordReference("product", product.Id, null);
        const string Review = """{"independence":"operator","outcome":"findings","summary":"Reviewed the candidate.","findings":[]}""";

        // A first candidate is reviewed and corrected: the review refers to an earlier revision and needs reconsideration.
        RecordEnvelope first = estate.Add("release", estate.BuilderId, Candidate, subject);
        RecordEnvelope ofFirst = estate.Add("review", estate.OperatorId, Review, first.Reference);
        RecordEnvelope corrected = estate.Add("release", estate.BuilderId, Candidate.Replace("Tests passed.", "Tests passed, corrected.", StringComparison.Ordinal), subject, supersedes: first.Id);
        RecordEnvelope ofCorrected = estate.Add("review", estate.OperatorId, Review, corrected.Reference);
        Assert.Contains(estate.Load().Findings, f => f.Code == "record.subject-stale" && f.Severity == Severity.Warning && f.Location == ofFirst.ExpectedPath);

        // Then the correction is withdrawn, which answers both reviews: each is information naming the withdrawal.
        string withdrawnBody = Candidate.Replace("Tests passed.", "Tests passed, corrected.", StringComparison.Ordinal).Replace("\"status\":\"candidate\"", "\"status\":\"withdrawn\"", StringComparison.Ordinal);
        RecordEnvelope withdrawn = estate.Add("release", estate.BuilderId, withdrawnBody, subject, supersedes: corrected.Id);
        EstateModel model = estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.DoesNotContain(model.Findings, f => f.Code == "record.subject-stale");
        Assert.All(new[] { ofFirst, ofCorrected }, review => Assert.Contains(model.Findings, f =>
            f.Code == "record.subject-withdrawn" && f.Severity == Severity.Info && f.Location == review.ExpectedPath && f.Message.Contains(withdrawn.Id, StringComparison.Ordinal)));
    }

    [Fact]
    public void DuplicateVersionsAndBackwardMigrationsAreRejected()
    {
        using var estate = new TestEstate();
        Grant(estate);
        RecordEnvelope product = estate.Add("product", estate.OperatorId, Product);
        estate.Add("release", estate.BuilderId, Candidate, new RecordReference("product", product.Id, null));
        estate.Add("release", estate.BuilderId, Candidate, new RecordReference("product", product.Id, null));
        estate.Add("migration", estate.BuilderId, """{"fromPin":"release 0.2.0","toPin":"release 0.1.0","fromFormat":2,"toFormat":1,"migrations":[],"changes":[]}""");
        EstateModel model = estate.Load();
        Assert.Contains(model.Findings, f => f.Code == "release.duplicate-version");
        Assert.Contains(model.Findings, f => f.Code == "migration.backward");
    }

    private static void Grant(TestEstate estate)
    {
        string formatFields = estate.RecordFormat >= 2 ? ""","stake":"low","notAuthorized":[]""" : "";
        RecordEnvelope decision = estate.Add("decision", estate.BuilderId, $$"""{"title":"Delegate","statement":"Engineer.","summary":"Delegation.","synthesis":"Standing delegation.","effects":["builder engineers"],"affects":[],"decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z"{{formatFields}} }""");
        estate.Add("authority", estate.OperatorId, $$"""{"grantee":"{{estate.BuilderId}}","scope":["local-engineering"],"reserved":["publication"],"conditions":["label self-review"],"basis":"{{decision.Id}}"}""");
    }
}
