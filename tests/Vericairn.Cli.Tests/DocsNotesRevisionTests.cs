// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Cli;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

/// <summary>Release notes show current wording at the window end and retain the revisions they intentionally enumerate.</summary>
[Collection("cli")]
public class DocsNotesRevisionTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    public void ADecisionAppearsOnceNamingEveryReplacedRevision(int revisionCount, int beforeWindow)
    {
        using var notes = new NotesFixture();
        var revisions = new List<RecordEnvelope>();
        for (int i = 0; i < revisionCount; i++)
            revisions.Add(notes.Decision($"Wording {i + 1}", revisions.LastOrDefault()?.Id));

        RecordEnvelope current = revisions[^1];
        string rendered = notes.Render(current.At, beforeWindow == 0 ? null : revisions[beforeWindow - 1].At);
        string entry = Assert.Single(Items(rendered, "Decisions"));

        Assert.Contains($"**Wording {revisionCount}**", entry, StringComparison.Ordinal);
        Assert.Contains($"decision {current.Id}", entry, StringComparison.Ordinal);
        Assert.Equal(1, entry.Split(current.Id, StringSplitOptions.None).Length - 1);
        if (revisionCount == 1)
            Assert.DoesNotContain("revised", entry, StringComparison.Ordinal);
        else
            Assert.Contains($"(revised; replaces {string.Join(", ", revisions.SkipLast(1).Select(r => r.Id))})", entry, StringComparison.Ordinal);
        foreach (RecordEnvelope earlier in revisions.SkipLast(1))
        {
            Assert.DoesNotContain(EstateModel.BodyString(earlier, "title")!, rendered, StringComparison.Ordinal);
            Assert.Equal(1, entry.Split(earlier.Id, StringSplitOptions.None).Length - 1);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARevisionAfterTheWindowLeavesTheWordingCurrentAtItsEnd(bool published)
    {
        using var notes = new NotesFixture();
        RecordEnvelope first = notes.Decision("Original wording");
        RecordEnvelope second = notes.Decision("Wording at the end", first.Id);
        string end = published ? notes.Publish("0.2.0").At : second.At;
        RecordEnvelope later = notes.Decision("Later wording", second.Id);

        string rendered = notes.Render(end);
        string entry = Assert.Single(Items(rendered, "Decisions"));

        Assert.Contains($"decision {second.Id}", entry, StringComparison.Ordinal);
        Assert.Contains("**Wording at the end**", entry, StringComparison.Ordinal);
        Assert.Contains($"(revised; replaces {first.Id})", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("Original wording", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Later wording", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(later.Id, rendered, StringComparison.Ordinal);
        string estate = notes.Estate.Estate.Id;
        string hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(rendered));
        IReadOnlyList<RecordReference> carried = Assert.IsAssignableFrom<IReadOnlyList<RecordReference>>(
            ReleaseNoteExposure.Read(VericairnHome.Path(), estate, hash));
        Assert.Contains(second.Reference, carried);
        Assert.DoesNotContain(first.Reference, carried);
        Assert.DoesNotContain(later.Reference, carried);
        Assert.Null(ReleaseNoteExposure.Read(VericairnHome.Path(), estate, ContentHash.Sha256(Encoding.UTF8.GetBytes(rendered + "\n"))));
    }

    [Fact]
    public void PublishedDecisionsUseTheSuccessorKeptWhenTwoCopiesAreReconciled()
    {
        using var notes = new NotesFixture(recordFormat: 3);
        TestEstate estate = notes.Estate;
        RecordEnvelope original = notes.Decision("Original decision");
        RecordEnvelope withdrawn = notes.Decision("Decision from the other copy", original.Id);
        RecordEnvelope publication = notes.Publish("0.2.0");
        RecordEnvelope kept = notes.Decision("Decision kept after publication", original.Id);
        estate.Add("reconciliation", estate.OperatorId,
            $$"""{"kept":"{{kept.Id}}","withdrawn":["{{withdrawn.Id}}"],"note":"Keep this copy's decision revision."}""",
            original.Reference);

        string rendered = notes.Render(publication.At);
        Assert.Collection(Items(rendered, "Decisions"),
            row => Assert.Contains($"decision {original.Id}", row, StringComparison.Ordinal),
            row => Assert.Contains($"decision {withdrawn.Id}", row, StringComparison.Ordinal));
        Assert.DoesNotContain($"decision {kept.Id}", rendered, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("work-order", "Work orders opened or revised")]
    [InlineData("principal", "Identity and policy")]
    [InlineData("acceptance", "Milestone and release acceptances")]
    [InlineData("migration", "Upgrading")]
    public void OtherRecordSectionsShowOneCurrentEntryAndItsReplacedId(string type, string section)
    {
        using var notes = new NotesFixture();
        TestEstate estate = notes.Estate;
        RecordReference? subject = type == "acceptance" ? estate.Add("work-order", estate.BuilderId, OrderBody("Notes")).Reference : null;
        string body = type switch
        {
            "work-order" => OrderBody("Original wording"),
            "principal" => """{"kind":"human","name":"Original wording","roles":["reviewer"]}""",
            "acceptance" => """{"statement":"Original wording","basis":[],"self":false}""",
            _ => """{"fromPin":"release 0.1.0","toPin":"release 0.2.0","fromFormat":2,"toFormat":2,"migrations":[],"changes":["Original wording"]}""",
        };
        RecordEnvelope original = estate.Add(type, estate.OperatorId, body, subject);
        RecordEnvelope current = estate.Add(type, estate.OperatorId, body.Replace("Original wording", "Corrected wording", StringComparison.Ordinal), subject, supersedes: original.Id);
        estate.Add(type, estate.OperatorId, body.Replace("Original wording", "Later wording", StringComparison.Ordinal), subject, supersedes: current.Id);

        string entry = Assert.Single(Items(notes.Render(current.At), section));

        Assert.Contains("Corrected wording", entry, StringComparison.Ordinal);
        Assert.Contains(current.Id, entry, StringComparison.Ordinal);
        Assert.Contains($"(revised; replaces {original.Id})", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("Original wording", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("Later wording", entry, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CurrentResultsKeepTheirExistingSelectionAndAcceptanceRules(bool accepted)
    {
        using var notes = new NotesFixture();
        TestEstate estate = notes.Estate;
        RecordEnvelope order = notes.Order();
        RecordEnvelope original = notes.Result(order, "Original wording");
        RecordEnvelope current = estate.Add("result", estate.BuilderId, ResultBody("Corrected wording"), original.Subject, supersedes: original.Id);
        if (accepted)
            estate.Add("acceptance", estate.OperatorId, """{"statement":"Accepted.","basis":[],"self":false}""", current.Reference);

        string rendered = notes.Render(RecordParser.FormatTimestamp(estate.Clock));
        string result = Assert.Single(rendered.Split('\n'), line => line.StartsWith("Result ", StringComparison.Ordinal));

        Assert.Contains($"Result {current.Id}", result, StringComparison.Ordinal);
        Assert.Contains("Corrected wording", result, StringComparison.Ordinal);
        Assert.DoesNotContain(original.Id, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Original wording", rendered, StringComparison.Ordinal);
        Assert.Contains(accepted ? "## Work accepted\n\n### W-1:" : "## Work recorded, not yet accepted", rendered, StringComparison.Ordinal);
        if (accepted)
            Assert.DoesNotContain("## Work recorded, not yet accepted", rendered, StringComparison.Ordinal);
        else
            Assert.Contains("## Work accepted\n\nNone in this window.", rendered, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProgressReportTests.LaterAcceptance.ExactOneSecondLater)]
    [InlineData(ProgressReportTests.LaterAcceptance.ExactOneHourLater)]
    [InlineData(ProgressReportTests.LaterAcceptance.WorkOrder)]
    [InlineData(ProgressReportTests.LaterAcceptance.Replaced)]
    [InlineData(ProgressReportTests.LaterAcceptance.ExactAfterEarlierOrderAcceptance)]
    public void PublishedRowsCountAcceptancesThatStillStandAfterPublication(ProgressReportTests.LaterAcceptance change)
    {
        using var notes = new NotesFixture(recordFormat: 3);
        var (order, result, acceptance, publication) =
            ProgressReportTests.PublishWorkBeforeAcceptance(notes.Estate, notes.Product, change);
        string rendered = notes.Render(publication.At, checkRecordCount: false);

        if (change == ProgressReportTests.LaterAcceptance.Replaced)
        {
            Assert.Contains("## Work accepted\n\nNo accepted work in the release plan.", rendered, StringComparison.Ordinal);
            Assert.Contains("## Work recorded, not yet accepted", rendered, StringComparison.Ordinal);
            Assert.Contains($"Result {result.Id}", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain($"Acceptance {acceptance.Id}", rendered, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("## Work recorded, not yet accepted", rendered, StringComparison.Ordinal);
            Assert.Contains($"Result {result.Id}", rendered, StringComparison.Ordinal);
            Assert.Contains($"Acceptance {acceptance.Id}", rendered, StringComparison.Ordinal);
            Assert.Contains($"(work order {order.Id}).", rendered, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PublishedRowsKeepTheWorkOrderRevisionThatStoodAtExactAcceptance()
    {
        foreach (bool keepAcceptedRevision in new[] { true, false })
        {
            using var notes = new NotesFixture(recordFormat: 3);
            ProgressReportTests.PublishedWorkReconciliation.Check(notes.Estate, notes.Product, keepAcceptedRevision,
                (order, result, acceptance, publication) =>
                {
                    string rendered = notes.Render(publication.At, checkRecordCount: false);
                    string accepted = rendered.Split("## Work accepted\n", StringSplitOptions.None)[1]
                        .Split("\n## ", StringSplitOptions.None)[0];
                    Assert.DoesNotContain("## Work recorded, not yet accepted", rendered, StringComparison.Ordinal);
                    Assert.Contains($"Result {result.Id}", accepted, StringComparison.Ordinal);
                    Assert.Contains($"Acceptance {acceptance.Id} pins this result.", accepted, StringComparison.Ordinal);
                    Assert.Contains($"(work order {order.Id}).", accepted, StringComparison.Ordinal);
                    Assert.Contains("### W-20: Accepted wording\n", accepted, StringComparison.Ordinal);
                });
        }
    }

    [Fact]
    public void PublishedNotesNameTheWorkOrderRevisionPinnedByDirectAcceptance()
    {
        using var notes = new NotesFixture(recordFormat: 3);
        RecordEnvelope plan = notes.Plan("REL-020", "0.2.0");
        RecordEnvelope order = notes.Place("W-20", plan, notes.Product, "0.2.0");
        RecordEnvelope result = notes.Result(order, "Work inspected through its order");
        RecordEnvelope acceptance = notes.Estate.Add("acceptance", notes.Estate.OperatorId,
            """{"statement":"Accepted the order revision.","basis":[],"self":true}""", order.Reference);
        RecordEnvelope publication = notes.Publish("0.2.0");
        JsonObject revised = PolicyFixture.Body(order);
        revised["title"] = "Later wording";
        notes.Estate.Add("work-order", notes.Estate.OperatorId, revised.ToJsonString(), supersedes: order.Id);

        string rendered = notes.Render(publication.At, checkRecordCount: false);
        Assert.Contains($"Result {result.Id}", rendered, StringComparison.Ordinal);
        Assert.Contains($"Acceptance {acceptance.Id} pins work-order revision {order.Id}.", rendered, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProgressReportTests.PublicationChange.LaterSecondEdit)]
    [InlineData(ProgressReportTests.PublicationChange.SameSecondEdit)]
    [InlineData(ProgressReportTests.PublicationChange.EditAfterPublication)]
    [InlineData(ProgressReportTests.PublicationChange.ReplaceAfterPublication)]
    public void PublishedAcceptanceRowsUseTheWorkThatWasAccepted(ProgressReportTests.PublicationChange change)
    {
        using var notes = new NotesFixture(recordFormat: 3);
        (RecordEnvelope order, RecordEnvelope result, RecordEnvelope acceptance, RecordEnvelope publication, RecordEnvelope later) =
            ProgressReportTests.PublishWorkWithLaterChange(notes.Estate, notes.Product, change);

        string rendered = notes.Render(publication.At, checkRecordCount: false);
        string acceptanceRow = Assert.Single(Items(rendered, "Milestone and release acceptances"),
            row => row.Contains($"acceptance {acceptance.Id}", StringComparison.Ordinal));
        Assert.StartsWith($"- {result.Id}: \"Accepted this work.\"", acceptanceRow, StringComparison.Ordinal);
        string accepted = rendered.Split("## Work accepted\n", StringSplitOptions.None)[1].Split("\n## ", StringSplitOptions.None)[0];
        Assert.Contains("### W-20: Accepted wording\n", accepted, StringComparison.Ordinal);
        Assert.Contains($"Result {result.Id}", accepted, StringComparison.Ordinal);
        Assert.Contains($"Acceptance {acceptance.Id} pins this result.", accepted, StringComparison.Ordinal);
        Assert.Contains($"(work order {order.Id}).", accepted, StringComparison.Ordinal);
        Assert.DoesNotContain(later.Id, accepted, StringComparison.Ordinal);
        Assert.DoesNotContain("Accepted different work.", rendered, StringComparison.Ordinal);
        if (change == ProgressReportTests.PublicationChange.EditAfterPublication)
            Assert.Contains($"(work order {order.Id})", Assert.Single(Items(rendered, "Work placed in the release")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheNextReleaseOmitsPriorWorkAcceptedAfterThePreviousNotes(bool published)
    {
        using var notes = new NotesFixture(recordFormat: 3, publishPrevious: false);
        RecordEnvelope previousPlan = notes.Plan("REL-010", "0.1.0");
        RecordEnvelope nextPlan = notes.Plan("REL-020", "0.2.0");
        RecordEnvelope previousWork = notes.Place("W-10", previousPlan, notes.Product, "0.1.0");
        RecordEnvelope previousNotesEnd = notes.Decision("Last decision in the previous notes");
        RecordEnvelope lateResult = notes.Result(previousWork, "Completed for the previous release");
        notes.PublishPrevious();
        RecordEnvelope lateAcceptance = notes.Accept(lateResult, "Accepted for the previous release");
        RecordEnvelope nextWork = notes.Place("W-20", nextPlan, notes.Product, "0.2.0");
        RecordEnvelope nextResult = notes.Result(nextWork, "Completed for the next release");
        RecordEnvelope nextAcceptance = notes.Accept(nextResult, "Accepted for the next release");

        string end = published ? notes.Publish("0.2.0").At : nextAcceptance.At;
        string rendered = notes.Render(end, previousNotesEnd.At);

        Assert.DoesNotContain(lateResult.Id, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(previousWork.Id, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("W-10", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(lateAcceptance.Id, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Accepted for the previous release", rendered, StringComparison.Ordinal);
        Assert.Contains($"Result {nextResult.Id}", rendered, StringComparison.Ordinal);
        Assert.Contains($"Acceptance {nextAcceptance.Id}", rendered, StringComparison.Ordinal);
        IReadOnlyList<RecordReference> carried = notes.Carried(rendered);
        Assert.DoesNotContain(previousWork.Reference, carried);
        Assert.DoesNotContain(lateResult.Reference, carried);
        Assert.DoesNotContain(lateAcceptance.Reference, carried);
        Assert.Contains(nextWork.Reference, carried);
        Assert.Contains(nextResult.Reference, carried);
        Assert.Contains(nextAcceptance.Reference, carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlacedWorkPredatingTheWindowIsListedAndDecisionsKeepTheirWindow(bool published)
    {
        using var notes = new NotesFixture(recordFormat: 3);
        RecordEnvelope plan = notes.Plan("REL-020", "0.2.0");
        RecordEnvelope order = notes.Place("W-20", plan, notes.Product, "0.2.0");
        RecordEnvelope result = notes.Result(order, "Completed early for the target release");
        RecordEnvelope acceptance = notes.Accept(result, "Accepted before the decision window");
        RecordEnvelope cutoff = notes.Decision("Before this release's decision window");
        RecordEnvelope within = notes.Decision("In this release's decision window");
        string end = published ? notes.Publish("0.2.0").At : within.At;
        RecordEnvelope later = notes.Decision("After this release's decision window");

        string rendered = notes.Render(end, cutoff.At);

        Assert.Contains($"Result {result.Id}", rendered, StringComparison.Ordinal);
        Assert.Contains($"Acceptance {acceptance.Id}", rendered, StringComparison.Ordinal);
        Assert.Contains($"decision {within.Id}", Assert.Single(Items(rendered, "Decisions")), StringComparison.Ordinal);
        Assert.DoesNotContain(cutoff.Id, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(later.Id, rendered, StringComparison.Ordinal);
        IReadOnlyList<RecordReference> carried = notes.Carried(rendered);
        Assert.Contains(result.Reference, carried);
        Assert.Contains(acceptance.Reference, carried);
        Assert.Contains(within.Reference, carried);
        Assert.DoesNotContain(cutoff.Reference, carried);
        Assert.DoesNotContain(later.Reference, carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWorkListIncludesPlacedOrdersWithoutResultsAndExcludesOtherWork(bool published)
    {
        using var notes = new NotesFixture(recordFormat: 3);
        RecordEnvelope plan = notes.Plan("REL-020", "0.2.0");
        RecordEnvelope planned = notes.Place("W-20", plan, notes.Product, "0.2.0");
        RecordEnvelope backlog = FirstPartyTemplateTests.Work(notes.Estate, "W-30", new JsonObject { ["kind"] = "backlog", ["key"] = "later" });
        RecordEnvelope unplaced = FirstPartyTemplateTests.Work(notes.Estate, "W-40");
        RecordEnvelope otherProduct = notes.Estate.Add("product", notes.Estate.OperatorId, notes.Product.Body.GetRawText()
            .Replace("\"Example\"", "\"Other Product\"", StringComparison.Ordinal)
            .Replace("\"example\"", "\"other-product\"", StringComparison.Ordinal));
        RecordEnvelope otherPlan = notes.Plan("REL-030", "0.2.0", otherProduct);
        RecordEnvelope otherWork = notes.Place("W-50", otherPlan, otherProduct, "0.2.0");
        RecordEnvelope otherAcceptance = notes.Accept(notes.Result(otherWork, "Completed for the other product"), "Accepted for the other product");
        string end = published ? notes.Publish("0.2.0").At : otherAcceptance.At;

        string rendered = notes.Render(end);

        Assert.Contains(planned.Id, rendered, StringComparison.Ordinal);
        IReadOnlyList<RecordReference> carried = notes.Carried(rendered);
        Assert.Contains(planned.Reference, carried);
        foreach (RecordEnvelope excluded in new[] { backlog, unplaced, otherWork, otherAcceptance })
        {
            Assert.DoesNotContain(excluded.Id, rendered, StringComparison.Ordinal);
            Assert.DoesNotContain(excluded.Reference, carried);
        }
    }

    [Fact]
    public void DocumentAndReleaseHistorySectionsStillListEachRevision()
    {
        using var notes = new NotesFixture();
        TestEstate estate = notes.Estate;
        RecordEnvelope first = estate.Add("document-revision", estate.OperatorId, DocumentBody(1, "Original document wording"));
        estate.Add("document-revision", estate.OperatorId, DocumentBody(2, "Corrected document wording"), supersedes: first.Id);
        RecordEnvelope published = notes.Publish("0.2.0");

        string rendered = notes.Render(published.At, notes.Product.At);

        Assert.Equal([
            "- Guide revision 1 (`docs/guide.md`): Original document wording",
            "- Guide revision 2 (`docs/guide.md`): Corrected document wording",
        ], Items(rendered, "Design documents revised"));
        foreach ((string version, string section) in new[] { ("0.1.0", "Other releases recorded in this window"), ("0.2.0", "The release itself") })
        {
            string[] entries = Items(rendered, section);
            Assert.Equal(2, entries.Length);
            Assert.StartsWith($"- {version} candidate (", entries[0], StringComparison.Ordinal);
            Assert.StartsWith($"- {version} published (", entries[1], StringComparison.Ordinal);
            Assert.All(entries, entry => Assert.DoesNotContain("replaces", entry, StringComparison.Ordinal));
        }
    }

    private static string OrderBody(string title) =>
        $$"""{"key":"W-1","kind":"ordinary","title":"{{title}}","intent":"Exercise the notes.","scope":["notes"],"exitQuestion":"Done?","inputs":[],"deliverables":["notes"]}""";

    private static string ResultBody(string summary) =>
        $$"""{"outcome":"completed","summary":"{{summary}}","outputs":[],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"Review."}""";

    private static string DocumentBody(int revision, string summary) =>
        $$"""{"path":"docs/guide.md","title":"Guide","hash":"sha256:{{new string('1', 64)}}","bytes":10,"mediaType":"text/markdown","revision":{{revision}},"summary":"{{summary}}"}""";

    private static string[] Items(string notes, string section) =>
        notes.Split("## " + section + "\n", StringSplitOptions.None)[1].Split("\n## ", StringSplitOptions.None)[0]
            .Split('\n').Where(line => line.StartsWith("- ", StringComparison.Ordinal)).ToArray();

    private sealed class NotesFixture : IDisposable
    {
        private readonly string directory = CliHarness.TempDirectory("notes-revisions");
        private RecordEnvelope? previous;
        public TestEstate Estate { get; }
        public RecordEnvelope Product { get; }

        public NotesFixture(int recordFormat = 2, bool publishPrevious = true)
        {
            Estate = new TestEstate(recordFormat);
            Product = FirstPartyTemplateTests.Product(Estate);
            if (publishPrevious)
                PublishPrevious();
        }

        public RecordEnvelope Decision(string title, string? supersedes = null) =>
            Estate.Add("decision", Estate.OperatorId, $$"""{"title":"{{title}}","stake":"low","notAuthorized":[],"statement":"Use the recorded wording.","summary":"{{title}}.","synthesis":"Release note correction.","effects":["Use the wording in the notes."],"affects":[],"decidedBy":"{{Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z"}""", supersedes: supersedes);

        public RecordEnvelope Order() => Estate.Add("work-order", Estate.OperatorId, OrderBody("Notes"));

        public RecordEnvelope Plan(string key, string version, RecordEnvelope? product = null) =>
            FirstPartyTemplateTests.Work(Estate, key, plan: new JsonObject { ["product"] = (product ?? Product).Id, ["version"] = version });

        public RecordEnvelope Place(string key, RecordEnvelope plan, RecordEnvelope product, string version) =>
            FirstPartyTemplateTests.Work(Estate, key, new JsonObject
            {
                ["kind"] = "release", ["carrier"] = plan.Id, ["product"] = product.Id, ["version"] = version,
            });

        public RecordEnvelope Result(RecordEnvelope order, string summary)
        {
            RecordEnvelope assignment = Estate.Add("assignment", Estate.OperatorId, $$$"""{"contributor":"{{{Estate.BuilderId}}}","brief":{"outcome":"Render notes.","sources":[],"permittedChanges":["notes"],"prohibitedEffects":[],"workspace":["test estate"],"limits":[],"expectedOutputs":["notes"],"reviewCriteria":["Revisions named."],"recovery":"Read the notes."}}""", order.Reference);
            RecordEnvelope attempt = Estate.Add("attempt", Estate.BuilderId, """{"startedAt":"2026-10-13T12:00:00Z","workspace":"test estate","note":"Render notes."}""", assignment.Reference);
            return Estate.Add("result", Estate.BuilderId, ResultBody(summary), attempt.Reference);
        }

        public RecordEnvelope Accept(RecordEnvelope result, string statement) =>
            Estate.Add("acceptance", Estate.OperatorId, $$"""{"statement":"{{statement}}","basis":[],"self":false}""", result.Reference);

        public void PublishPrevious() => previous = Publish("0.1.0");

        public RecordEnvelope Publish(string version)
        {
            string body = $$"""{"version":"{{version}}","repository":"Example/example","commit":"0123456789abcdef0123456789abcdef01234567","status":"candidate","artifacts":[{"name":"example-{{version}}-linux-x64.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[{{(Estate.RecordFormat == 3 ? "1,2,3" : "1,2")}}],"writes":{{Estate.RecordFormat}}},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}""";
            RecordEnvelope candidate = Estate.Add("release", Estate.OperatorId, body, Product.Reference);
            Estate.Add("acceptance", Estate.OperatorId, """{"statement":"Accepted release.","basis":[],"self":true}""", candidate.Reference);
            string published = body.Replace("\"status\":\"candidate\"", $"\"status\":\"published\",\"publishedAt\":\"{RecordParser.FormatTimestamp(Estate.Clock.AddSeconds(1))}\",\"url\":\"https://example.invalid/releases/{version}\"", StringComparison.Ordinal);
            return Estate.Add("release", Estate.OperatorId, published, Product.Reference, supersedes: candidate.Id);
        }

        public string Render(string end, string? after = null, bool checkRecordCount = true)
        {
            EstateModel model = Estate.Load();
            Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
            string start = after ?? Assert.IsType<RecordEnvelope>(previous).At;
            string earlier = Path.Combine(directory, "0.1.0");
            Directory.CreateDirectory(earlier);
            File.WriteAllText(Path.Combine(earlier, "manifest.json"), JsonSerializer.Serialize(new { format = Docs.ManifestFormat, version = "0.1.0", notes = new { from = Estate.Estate.At, to = start } }));
            string output = Path.Combine(directory, "0.2.0");
            using var response = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            int code = Docs.Notes(new CommandContext(response, error), Estate.Root, "0.1.0", "0.2.0", output, null, json: true,
                at: DateTimeOffset.Parse(end, CultureInfo.InvariantCulture).AddSeconds(1));
            Assert.True(code == 0, error.ToString());
            using JsonDocument written = JsonDocument.Parse(response.ToString());
            if (checkRecordCount)
                Assert.Equal(ReleaseContents.Window(model, start, end).Count, written.RootElement.GetProperty("records").GetInt32());
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")));
            Assert.Equal(start, manifest.RootElement.GetProperty("notes").GetProperty("from").GetString());
            Assert.Equal(end, manifest.RootElement.GetProperty("notes").GetProperty("to").GetString());
            return File.ReadAllText(Path.Combine(output, "release-notes.md"));
        }

        public IReadOnlyList<RecordReference> Carried(string rendered) => Assert.IsAssignableFrom<IReadOnlyList<RecordReference>>(
            ReleaseNoteExposure.Read(VericairnHome.Path(), Estate.Estate.Id, ContentHash.Sha256(Encoding.UTF8.GetBytes(rendered))));

        public void Dispose()
        {
            Estate.Dispose();
            CliHarness.Delete(directory);
        }
    }
}
