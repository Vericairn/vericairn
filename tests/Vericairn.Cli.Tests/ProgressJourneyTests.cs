// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

/// <summary>
/// <c>vericairn progress</c> over an estate built through the command line: every section from the records alone, the same bytes on a
/// fresh copy, the states status derives, what each release contained as <c>vericairn docs notes</c> derives it, and a document that
/// carries the report in a generated region the estate check holds to a fresh generation.
/// </summary>
[Collection("cli")]
public class ProgressJourneyTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void NotesPutOnlyTheLatestResultsUnderTheirAcceptedCurrentWorkOrders()
    {
        string root = CliHarness.TempDirectory("notes-current-results");
        string scratch = CliHarness.TempDirectory("notes-current-results-scratch");
        try
        {
            string op = Init(root);
            string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            string product = CliHarness.Ok("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", CliHarness.WriteJson(scratch, "product.json", """{"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""")).Id;
            Publish(root, scratch, op, product, "0.1.0", "2026-09-01T01:00:00Z");
            RecordEnvelope plan = Plan(root, op, "REL-020", product, "0.2.0", "2026-09-01T01:30:00Z");
            RecordEnvelope order = Worked(root, scratch, op, builder, "W-1", "2026-09-01T02:00:00Z", plan, accepted: false);
            var first = Assert.Single(EstateLoader.Load(root).Current("result"));
            CliHarness.Outcome result = CliHarness.Ok("--estate", root, "--json", "records", "new", "result", "--by", builder, "--subject", $"attempt:{first.Subject!.Id}:{first.Subject.Hash}", "--supersedes", first.Id, "--at", "2026-09-01T02:04:00Z", "--body", CliHarness.WriteJson(scratch, "corrected-result.json", first.Body.GetRawText().Replace("Done.", "Corrected result.", StringComparison.Ordinal)));
            RecordEnvelope revised = FixtureOrder(root, op, order.Body.GetRawText().Replace("Order W-1", "Current W-1", StringComparison.Ordinal), "2026-09-01T02:05:00Z", order.Id);
            CliHarness.Ok("--estate", root, "--json", "records", "new", "acceptance", "--by", op, "--subject", $"work-order:{revised.Id}:{revised.ComputedHash}", "--at", "2026-09-01T02:06:00Z", "--body", CliHarness.WriteJson(scratch, "accept-order.json", """{"statement":"Accepted work.","basis":[],"self":true}"""));
            Worked(root, scratch, op, builder, "W-2", "2026-09-01T02:10:00Z", plan, accepted: false);
            Publish(root, scratch, op, product, "0.2.0", "2026-09-01T03:00:00Z");

            string set = Path.Combine(scratch, "sets", "0.2.0");
            CliHarness.Ok("--estate", root, "docs", "notes", "--from", "0.1.0", "--to", "0.2.0", "--out", set);
            string notes = File.ReadAllText(Path.Combine(set, "release-notes.md"));
            string accepted = notes[notes.IndexOf("## Work accepted", StringComparison.Ordinal)..notes.IndexOf("## Work recorded, not yet accepted", StringComparison.Ordinal)];
            string open = notes[notes.IndexOf("## Work recorded, not yet accepted", StringComparison.Ordinal)..notes.IndexOf("## Decisions", StringComparison.Ordinal)];
            Assert.Contains("### W-1: Current W-1", accepted, StringComparison.Ordinal);
            Assert.Contains($"Result {result.Id} (completed)", accepted, StringComparison.Ordinal);
            Assert.DoesNotContain(first.Id, notes, StringComparison.Ordinal);
            Assert.DoesNotContain("### W-1:", open, StringComparison.Ordinal);
            Assert.Contains("### W-2:", open, StringComparison.Ordinal);
            Assert.DoesNotContain(EstateLoader.Load(root).Current("acceptance"), a => a.Subject?.Id == result.Id);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void ProgressRendersEverySectionFromTheRecordsTheSameOnACopyAgreeingWithStatusAndTheNotes()
    {
        string root = CliHarness.TempDirectory("progress");
        string scratch = CliHarness.TempDirectory("progress-scratch");
        string? copy = null;
        try
        {
            string op = Init(root);
            string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            string product = CliHarness.Ok("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", CliHarness.WriteJson(scratch, "product.json", """{"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""")).Id;

            // W-1 is accepted before 0.1.0 is published; W-2 before 0.2.0, and W-3's result is not accepted. W-1 and W-2 are closed as
            // operator close closes work, by an acceptance of each one's current result, and read as accepted (FIX-128).
            RecordEnvelope firstPlan = Plan(root, op, "REL-010", product, "0.1.0", "2026-08-31T23:59:00Z");
            Worked(root, scratch, op, builder, "W-1", "2026-09-01T00:00:00Z", firstPlan, accepted: true);
            Publish(root, scratch, op, product, "0.1.0", "2026-09-01T01:00:00Z");
            RecordEnvelope secondPlan = Plan(root, op, "REL-020", product, "0.2.0", "2026-09-01T01:30:00Z");
            Worked(root, scratch, op, builder, "W-2", "2026-09-01T02:00:00Z", secondPlan, accepted: true);
            Worked(root, scratch, op, builder, "W-3", "2026-09-01T02:10:00Z", secondPlan, accepted: false);
            Publish(root, scratch, op, product, "0.2.0", "2026-09-01T03:00:00Z");

            // A release work order carrying two, a work order that starts after one of them, a milestone submitted and an open ask.
            CliHarness.Outcome w4 = Order(root, scratch, op, "W-4", "ordinary", "[]");
            CliHarness.Ok("--estate", root, "--json", "records", "new", "acceptance", "--by", op, "--subject", $"work-order:{w4.Id}:{w4.Hash}", "--body", CliHarness.WriteJson(scratch, "accept-w4.json", """{"statement":"Done.","basis":[],"self":true}"""));
            CliHarness.Outcome w5 = Order(root, scratch, op, "W-5", "ordinary", "[]");
            Order(root, scratch, op, "REL-030", "ordinary", $$"""[{"type":"work-order","id":"{{w4.Id}}"},{"type":"work-order","id":"{{w5.Id}}"}]""");
            Order(root, scratch, op, "W-6", "ordinary", "[]", $$""","after":["{{w5.Id}}"]""");
            CliHarness.Outcome milestone = Order(root, scratch, op, "M-1", "milestone", "[]");
            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-status", "--by", op, "--subject", $"work-order:{milestone.Id}", "--body", CliHarness.WriteJson(scratch, "submitted.json", """{"status":"submitted","note":"For the operator's acceptance."}"""));
            string ask = CliHarness.Ok("--estate", root, "--json", "records", "new", "ask", "--by", builder, "--body", CliHarness.WriteJson(scratch, "ask.json", $$"""{"to":"{{op}}","question":"Ship the widget in blue?","recommendation":"Yes, blue reads best.","consequence":"The widget stays grey.","state":"open"}""")).Id;

            CliHarness.Outcome text = CliHarness.Ok("--estate", root, "progress");
            Assert.Contains("Progress of Example (example), rendered from its records [estate ", text.Out, StringComparison.Ordinal);
            Assert.Contains("  Check: 0 errors, 0 warnings [every record and the repository, as vericairn estate check runs them]\n", text.Out, StringComparison.Ordinal);
            Assert.Contains("Work orders by state: 10 current\n  planned: 6\n", text.Out, StringComparison.Ordinal);
            Assert.Contains("\n  accepted: 3\n", text.Out, StringComparison.Ordinal);
            Assert.Contains("Published releases and what each contained: 2 published of 2 releases recorded\n", text.Out, StringComparison.Ordinal);
            Assert.Contains("      accepted: W-2 Order W-2 [result ", text.Out, StringComparison.Ordinal);
            Assert.Contains("      recorded, not yet accepted: W-3 Order W-3 [result ", text.Out, StringComparison.Ordinal);
            Assert.Contains("  REL-030  planned  Order REL-030 [work-order ", text.Out, StringComparison.Ordinal);
            Assert.Contains("    2 work orders, 1 accepted\n", text.Out, StringComparison.Ordinal);
            Assert.Contains("The next eligible work: 5 of 6 planned work orders\n", text.Out, StringComparison.Ordinal);
            Assert.Contains($"      after W-5: planned, holds it [work-order {w5.Id}]\n", text.Out, StringComparison.Ordinal);
            Assert.Contains($"    open: Ship the widget in blue? [ask {ask}]\n      recommendation: Yes, blue reads best.\n", text.Out, StringComparison.Ordinal);
            Assert.Contains($"    milestone work orders submitted: 1\n      M-1  Order M-1 [work-order {milestone.Id}, work-status ", text.Out, StringComparison.Ordinal);
            Assert.Contains("    results submitted toward milestone work orders: none\n", text.Out, StringComparison.Ordinal);

            // The machine form is the same report; the API gives both, and a fresh copy of the estate gives the same bytes.
            CliHarness.Outcome json = CliHarness.Ok("--estate", root, "--json", "progress");
            Assert.Equal("vericairn.progress/1", json.Json.GetProperty("format").GetString());
            using (EstateService service = EstateService.Open(root))
            {
                Assert.Contains(service.Progress().Text, text.Out, StringComparison.Ordinal);
            }

            copy = CliHarness.Clone(root, "progress-copy");
            Assert.Equal(text.Out, CliHarness.Ok("--estate", copy, "progress").Out);
            Assert.Equal(json.Out, CliHarness.Ok("--estate", copy, "--json", "progress").Out);

            // Every work order's state is the one status derives.
            Dictionary<string, string> status = CliHarness.Ok("--estate", root, "--json", "status").Json.GetProperty("workOrders").EnumerateArray()
                .ToDictionary(w => w.GetProperty("key").GetString()!, w => w.GetProperty("status").GetString()!, StringComparer.Ordinal);
            Dictionary<string, string> reported = json.Json.GetProperty("workOrders").GetProperty("states").EnumerateArray()
                .SelectMany(s => s.GetProperty("workOrders").EnumerateArray()).ToDictionary(w => w.GetProperty("key").GetString()!, w => w.GetProperty("status").GetString()!, StringComparer.Ordinal);
            Assert.Equal(status.OrderBy(p => p.Key, StringComparer.Ordinal), reported.OrderBy(p => p.Key, StringComparer.Ordinal));

            // What 0.2.0 contained is what its notes list as accepted, with no documentation set of 0.1.0 beside them.
            string set = Path.Combine(scratch, "sets", "0.2.0");
            CliHarness.Ok("--estate", root, "docs", "notes", "--from", "0.1.0", "--to", "0.2.0", "--out", set);
            string notes = File.ReadAllText(Path.Combine(set, "release-notes.md"));
            string accepted = notes[notes.IndexOf("## Work accepted", StringComparison.Ordinal)..notes.IndexOf("## Work recorded, not yet accepted", StringComparison.Ordinal)];
            List<string> fromNotes = accepted.Split('\n').Where(l => l.StartsWith("### ", StringComparison.Ordinal)).Select(l => l[4..].Split(':')[0]).ToList();
            JsonElement release = json.Json.GetProperty("releases").GetProperty("published").EnumerateArray().Single(r => r.GetProperty("version").GetString() == "0.2.0");
            Assert.Equal(["W-2"], fromNotes);
            Assert.Equal(fromNotes, release.GetProperty("accepted").EnumerateArray().Select(a => a.GetProperty("key").GetString()));
            Assert.Contains("### W-3:", notes[notes.IndexOf("## Work recorded, not yet accepted", StringComparison.Ordinal)..], StringComparison.Ordinal);
            Assert.Equal(["W-3"], release.GetProperty("notAccepted").EnumerateArray().Select(a => a.GetProperty("key").GetString()));
        }
        finally
        {
            CliHarness.Delete(root, scratch, copy ?? string.Empty);
        }
    }

    [Fact]
    public void ADocumentCarriesTheReportInARegionTheEstateCheckHoldsToAFreshGeneration()
    {
        string root = CliHarness.TempDirectory("progress-region");
        string scratch = CliHarness.TempDirectory("progress-region-scratch");
        try
        {
            string op = Init(root);
            Order(root, scratch, op, "W-1", "ordinary", "[]");
            string document = Path.Combine(root, "docs", "progress.md");
            Directory.CreateDirectory(Path.GetDirectoryName(document)!);
            File.WriteAllText(document, "# Progress\n\nWritten by hand.\n<!-- vericairn:generated progress -->\n<!-- vericairn:end progress -->\nMore by hand.\n");
            CliHarness.Ok("--estate", root, "--json", "docs", "declare", "--by", op, "--body", CliHarness.WriteJson(scratch, "declaration.json", """{"path":"docs/progress.md","title":"Progress","kind":"authored","source":"estate-file","triggers":[{"on":"decision","level":"remind"}],"regions":[{"id":"progress","generator":"vericairn.records/progress"}],"checks":["matches-generator"],"summary":"Carries the progress report."}"""));

            // Empty, the region is not what its generator makes; regenerated, it holds the report and the estate check passes.
            Assert.Contains("document.generated-edited", CliHarness.Run("--estate", root, "estate", "check").Out, StringComparison.Ordinal);
            Assert.Contains("rewrote progress", CliHarness.Ok("--estate", root, "docs", "regenerate", "docs/progress.md").Out, StringComparison.Ordinal);
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
            string text = File.ReadAllText(document);
            Assert.StartsWith("# Progress\n\nWritten by hand.\n<!-- vericairn:generated progress -->\n```text\nProgress of Example (example), rendered from its records", text, StringComparison.Ordinal);
            Assert.EndsWith("```\n<!-- vericairn:end progress -->\nMore by hand.\n", text, StringComparison.Ordinal);

            // The generated region is the records-only report. DESIGN-18's on-demand policy and
            // writing views include repository bytes, so embedding them here would hash this region itself.
            string region = GeneratedRegions.Content(text, "progress")!;
            using EstateService service = EstateService.Open(root);
            string printed = service.Progress().Text;
            int liveSections = printed.IndexOf("  Recurring duties and linked asks:\n", StringComparison.Ordinal);
            Assert.True(liveSections > 0);
            string onDemand = printed[liveSections..];
            Assert.Contains("\nPolicies\n", onDemand, StringComparison.Ordinal);
            Assert.Contains("\nWriting exceptions\n", onDemand, StringComparison.Ordinal);
            Assert.Contains(service.Policies().Basis.Digest, onDemand, StringComparison.Ordinal);
            Assert.DoesNotContain("\nPolicies\n", region, StringComparison.Ordinal);
            Assert.DoesNotContain("\nWriting exceptions\n", region, StringComparison.Ordinal);
            List<string> differing = printed[..liveSections].Split('\n').Except(region.Split('\n'), StringComparer.Ordinal).ToList();
            Assert.Equal(["  Check: 0 errors, 0 warnings [every record and the repository, as vericairn estate check runs them]"], differing);
            Assert.Contains("  Check: 0 errors, 0 warnings in the records [every record; the repository checks, which read this document, are vericairn estate check's]\n", region, StringComparison.Ordinal);

            // A new record makes it stale until it is generated again; nothing outside the markers changes.
            Order(root, scratch, op, "W-2", "ordinary", "[]");
            CliHarness.Outcome stale = CliHarness.Run("--estate", root, "estate", "check");
            Assert.Equal(1, stale.Code);
            Assert.Contains("region progress differs from a fresh generation by vericairn.records/progress", stale.Out, StringComparison.Ordinal);
            CliHarness.Ok("--estate", root, "docs", "regenerate", "docs/progress.md");
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
            Assert.Contains("    W-2  ordinary   Order W-2 [work-order ", File.ReadAllText(document), StringComparison.Ordinal);
            Assert.EndsWith("<!-- vericairn:end progress -->\nMore by hand.\n", File.ReadAllText(document), StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void ProgressExitsWithErrorsWhenTheCheckItShowsFindsThem()
    {
        string root = CliHarness.TempDirectory("progress-errors");
        try
        {
            Init(root);
            ContextJourneyTests.Git(root, "init", "-q");
            File.WriteAllText(Path.Combine(root, ".gitignore"), ".DS_Store\n");
            File.WriteAllText(Path.Combine(root, ".DS_Store"), "ignored residue");
            Assert.Equal(0, CliHarness.Run("--estate", root, "progress").Code);
            Assert.Equal(0, CliHarness.Run("--estate", root, "status").Code);
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);

            File.WriteAllText(Path.Combine(root, "scratch.txt"), "not estate content\n");
            CliHarness.Outcome outcome = CliHarness.Run("--estate", root, "progress");
            Assert.Equal(1, outcome.Code);
            Assert.Contains("  Check: 1 error, 0 warnings [every record and the repository, as vericairn estate check runs them]\n    ERROR layout.unexpected scratch.txt: ", outcome.Out, StringComparison.Ordinal);
            Assert.Equal(1, CliHarness.Run("--estate", root, "status").Code);
            Assert.Equal(1, CliHarness.Run("--estate", root, "estate", "check").Code);
            Assert.Equal(2, CliHarness.Run("--estate", Path.Combine(root, "records"), "progress").Code);
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    private static string Init(string root) =>
        CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Progress.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;

    private static string OrderBody(string key, string kind, string inputs, string extra) =>
        $$"""{"key":"{{key}}","kind":"{{kind}}","title":"Order {{key}}","intent":"Work.","scope":["work"],"exitQuestion":"Done?","inputs":{{inputs}},"deliverables":["work"]{{extra}}}""";

    private static CliHarness.Outcome Order(string root, string scratch, string op, string key, string kind, string inputs, string extra = "") =>
        CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body",
            CliHarness.WriteJson(scratch, key + ".json", OrderBody(key, kind, inputs, extra)));

    private static RecordEnvelope Plan(string root, string op, string key, string product, string version, string at) =>
        FixtureOrder(root, op, OrderBody(key, "ordinary", "[]", $$""","releasePlan":{"product":"{{product}}","version":"{{version}}"}"""), at);

    // The journey's historical fixture gives its plan and placements explicit dates. Live policy writes use the runtime's clock.
    private static RecordEnvelope FixtureOrder(string root, string op, string body, string at, string? supersedes = null)
    {
        using JsonDocument json = JsonDocument.Parse(body);
        AuthoredRecord authored = RecordAuthor.Create(new("work-order", op, json.RootElement, Supersedes: supersedes,
            At: DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), Format: RecordFormats.Current));
        RecordAuthor.Write(root, authored);
        return authored.Envelope;
    }

    /// <summary>A work order assigned to the builder, its attempt and result, and the operator's acceptance of the result when asked, a minute apart from <paramref name="at"/>.</summary>
    private static RecordEnvelope Worked(string root, string scratch, string op, string builder, string key, string at, RecordEnvelope carrier, bool accepted)
    {
        DateTimeOffset start = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        string Minute(int minutes) => RecordParser.FormatTimestamp(start.AddMinutes(minutes));
        JsonElement plan = carrier.Body.GetProperty("releasePlan");
        string placement = $$""","placement":{"kind":"release","carrier":"{{carrier.Id}}","product":{{plan.GetProperty("product").GetRawText()}},"version":{{plan.GetProperty("version").GetRawText()}}}""";
        RecordEnvelope order = FixtureOrder(root, op, OrderBody(key, "ordinary", "[]", placement), Minute(0));
        CliHarness.Outcome assignment = CliHarness.Ok("--estate", root, "--json", "records", "new", "assignment", "--by", op, "--subject", $"work-order:{order.Id}:{order.ComputedHash}", "--at", Minute(1), "--body", CliHarness.WriteJson(scratch, key + "-assignment.json", $$$"""{"contributor":"{{{builder}}}","brief":{"outcome":"The work.","sources":[],"permittedChanges":["the work"],"prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["work"],"reviewCriteria":["it is done"],"recovery":"Record a result."}}"""));
        CliHarness.Outcome attempt = CliHarness.Ok("--estate", root, "--json", "records", "new", "attempt", "--by", builder, "--subject", $"assignment:{assignment.Id}:{assignment.Hash}", "--at", Minute(2), "--body", CliHarness.WriteJson(scratch, key + "-attempt.json", $$"""{"startedAt":"{{Minute(2)}}","workspace":"example repository, work branch","note":"Do it."}"""));
        CliHarness.Outcome result = CliHarness.Ok("--estate", root, "--json", "records", "new", "result", "--by", builder, "--subject", $"attempt:{attempt.Id}:{attempt.Hash}", "--at", Minute(3), "--body", CliHarness.WriteJson(scratch, key + "-result.json", """{"outcome":"completed","summary":"Done.","outputs":[],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}"""));
        if (accepted)
        {
            CliHarness.Ok("--estate", root, "--json", "records", "new", "acceptance", "--by", op, "--subject", $"result:{result.Id}:{result.Hash}", "--at", Minute(4), "--body", CliHarness.WriteJson(scratch, key + "-acceptance.json", """{"statement":"Accepted.","basis":[],"self":false}"""));
        }
        return order;
    }

    /// <summary>A candidate, the operator's acceptance of its exact hash and its publication, a minute apart from <paramref name="at"/>.</summary>
    private static void Publish(string root, string scratch, string op, string product, string version, string at)
    {
        DateTimeOffset start = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        string Minute(int minutes) => RecordParser.FormatTimestamp(start.AddMinutes(minutes));
        string body = $$"""{"version":"{{version}}","repository":"Example/widget","commit":"{{Commit}}","status":"candidate","artifacts":[{"name":"widget-{{version}}-linux-x64.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}""";
        CliHarness.Outcome candidate = CliHarness.Ok("--estate", root, "--json", "records", "new", "release", "--by", op, "--subject", $"product:{product}", "--at", Minute(0), "--body", CliHarness.WriteJson(scratch, version + "-candidate.json", body));
        CliHarness.Ok("--estate", root, "--json", "records", "new", "acceptance", "--by", op, "--subject", $"release:{candidate.Id}:{candidate.Hash}", "--at", Minute(1), "--body", CliHarness.WriteJson(scratch, version + "-accept.json", """{"statement":"Accepted.","basis":[],"self":true}"""));
        CliHarness.Ok("--estate", root, "--json", "records", "new", "release", "--by", op, "--subject", $"product:{product}", "--supersedes", candidate.Id, "--at", Minute(2), "--body", CliHarness.WriteJson(scratch, version + "-published.json", body.Replace("\"status\":\"candidate\"", $"\"status\":\"published\",\"publishedAt\":\"{Minute(2)}\",\"url\":\"https://example.invalid/releases/{version}\"", StringComparison.Ordinal)));
    }
}
