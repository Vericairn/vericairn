// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>OPS-24 (0.9.4): vericairn operator act --ready lists the ready items and signs the chosen ones in one reviewed act.</summary>
[Collection("cli")]
public sealed class OperatorActCommandTests
{
    public OperatorActCommandTests() => _ = CliHarness.BuiltExecutable;

    [Fact]
    public void ActIsAReadOnlyListingWithExplicitChoices()
    {
        RootCommand root = CliApp.Build(cancellationToken: TestContext.Current.CancellationToken);
        Command act = Assert.IsType<OperatorActCommand>(root.Subcommands.Single(c => c.Name == "operator").Subcommands.Single(c => c.Name == "act"));
        Assert.Equal(["--ready", "--all", "--select", "--skip", "--dismiss", "--link", "--by", "--stake", "--from", "--review-request", "--device", "--out", "--replay-items", "--encoded-args"], act.Options.Select(o => o.Name));
        Assert.Empty(root.Parse(["operator", "act", "--ready"]).Errors);
        Assert.Empty(root.Parse(["operator", "act", "--ready", "--all", "--skip", "a", "--dismiss", "b=gone", "--by", "operator"]).Errors);
    }

    [Fact]
    public void TheListingShowsWhatEachSignatureRecordsAndWritesNothing()
    {
        using var f = new OperatorCloseFixture(device: false);
        var step = f.Add("STEP-1");
        RecordEnvelope request = OperatorActTests.Request(f, "action");
        RecordEnvelope publication = f.Estate.AddRepositoryPublicationRequest();
        int before = f.Estate.Load().Records.Count;

        CliHarness.Outcome human = Run(f, "--ready");

        Assert.Equal(0, human.Code);
        Assert.Contains("Ready for " + f.Estate.OperatorId + ": 2 items", human.Out, StringComparison.Ordinal);
        Assert.Contains("close:STEP-1  [close] STEP-1 result", human.Out, StringComparison.Ordinal);
        Assert.Contains("  Signs: an acceptance of result " + step.Result.Id, human.Out, StringComparison.Ordinal);
        Assert.Contains("  Basis: " + step.Review.Id + " at " + step.Review.ComputedHash, human.Out, StringComparison.Ordinal);
        Assert.Contains($"  Review {step.Review.Id} at {step.Review.ComputedHash} by {step.Review.By}: pass, operator, of {step.Result.ComputedHash}", human.Out, StringComparison.Ordinal);
        Assert.Contains("request:" + request.Id, human.Out, StringComparison.Ordinal);
        Assert.Contains("  May be dismissed with a reason.", human.Out, StringComparison.Ordinal);
        Assert.Contains($"vericairn operator done {publication.Id} --by {f.Estate.OperatorId} --expected {publication.ComputedHash}",
            human.Out, StringComparison.Ordinal);
        JsonElement listed = Run(f, "--ready", "--json").Json;
        Assert.Equal(2, listed.GetProperty("items").GetArrayLength());
        JsonElement held = Assert.Single(listed.GetProperty("held").EnumerateArray());
        Assert.Equal("request:" + publication.Id, held.GetProperty("id").GetString());
        Assert.Equal(2, Run(f).Code);
        Assert.Equal(before, f.Estate.Load().Records.Count);
    }

    [Fact]
    public void AllSignsEveryItemButTheSkippedAndDismissesTheNamedRequest()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(f, "Ship it?", "Ship it now.");
        RecordEnvelope request = OperatorActTests.Request(f, "action");

        string listing = Save(f);
        CliHarness.Outcome outcome = Run(f, "--ready", "--all", "--by", f.Estate.OperatorId, "--from", listing, "--skip", "answer:" + ask.Id, "--dismiss", "request:" + request.Id + "=No longer needed.", "--json");

        Assert.Equal(0, outcome.Code);
        Assert.Equal(["close:STEP-1", "request:" + request.Id], outcome.Json.GetProperty("written").EnumerateArray().Select(s => s.GetProperty("item").GetString()));
        Assert.Contains("signs 1 and dismisses 1 of 3 ready items", outcome.Err, StringComparison.Ordinal);
        Assert.Contains("answer:" + ask.Id + "  [answer] Ship it?  -> wait", outcome.Err, StringComparison.Ordinal);
        EstateModel model = f.Estate.Load();
        Assert.Equal("open", Asks.State(model, ask).State);
        Assert.Equal("No longer needed.", EstateModel.BodyString(Assert.Single(model.OfType("operator-request-close")), "reason"));
    }

    [Fact]
    public void PublicationLinksAndPinnedAuditEvidenceStayWithTheirItemsInOneAct()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope first = OperatorActTests.Request(f, "publication");
        RecordEnvelope second = OperatorActTests.Request(f, "publication");
        const string finding = "A target commit has no recorded checked merge.";
        const string recommendation = "Review the target history.";
        RecordEnvelope audit = f.Estate.Add("operation", f.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            provider = "fixture", action = "inspect-items", identity = "fixture:target-audit", intent = "Inspect the target.",
            status = "not-started", target = new { showEvidenceInAsk = "true" }, evidence = new[] { new { summary = finding } },
        }));
        RecordEnvelope ask = f.Estate.Add("ask", f.Estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = f.Estate.OperatorId, question = "How should the target findings be resolved?", recommendation,
            consequence = "The work waits.", state = "open",
        }), audit.Reference);
        string listing = Save(f);
        using var saved = JsonDocument.Parse(File.ReadAllText(listing));
        Assert.All(new[] { first, second }, request =>
        {
            JsonElement item = Assert.Single(saved.RootElement.GetProperty("items").EnumerateArray(),
                row => row.GetProperty("id").GetString() == "request:" + request.Id);
            Assert.Equal(EstateModel.BodyString(request, "destination"), item.GetProperty("publicationDestination").GetString());
            Assert.Equal(request.ComputedHash, item.GetProperty("subject").GetProperty("hash").GetString());
            Assert.False(item.TryGetProperty("subjectEvidence", out _));
        });
        JsonElement answer = Assert.Single(saved.RootElement.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetString() == "answer:" + ask.Id);
        Assert.Equal(finding, Assert.Single(answer.GetProperty("subjectEvidence").EnumerateArray()).GetString());
        Assert.Equal(ask.ComputedHash, answer.GetProperty("subject").GetProperty("hash").GetString());
        Assert.Equal(OperatorAnswers.RecommendationHash(ask), answer.GetProperty("recommendationHash").GetString());
        Assert.False(answer.TryGetProperty("publicationDestination", out _));
        const string firstLink = "https://example.test/books?edition=print&region=us";
        const string secondLink = "https://example.test/music?edition=live";
        string[] review = ["--ready", "--by", f.Estate.OperatorId, "--from", listing, "--all", "--json",
            "--link", $"request:{first.Id}={firstLink}"];

        CliHarness.Outcome refused = Run(f, review);
        Assert.Equal(CommandContext.HasErrors, refused.Code);
        Assert.Empty(refused.Json.GetProperty("written").EnumerateArray());
        Assert.Equal("open", Asks.State(f.Estate.Load(), ask).State);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));

        CliHarness.Outcome outcome = Run(f, [.. review, "--link", $"REQUEST:{second.Id}={secondLink}"]);

        Assert.Equal(0, outcome.Code);
        Assert.Equal(3, outcome.Json.GetProperty("written").GetArrayLength());
        Assert.Contains($"answer:{ask.Id}  [answer] How should the target findings be resolved?  -> sign", outcome.Err, StringComparison.Ordinal);
        Assert.Contains($"Recommendation {OperatorAnswers.RecommendationHash(ask)}: {recommendation}", outcome.Err, StringComparison.Ordinal);
        Assert.Contains($"Pinned evidence: {finding}", outcome.Err, StringComparison.Ordinal);
        Assert.Contains($"Requested publication destination: {EstateModel.BodyString(first, "destination")}", outcome.Err, StringComparison.Ordinal);
        Assert.Contains($"Observed link: {firstLink}", outcome.Err, StringComparison.Ordinal);
        Assert.Contains($"Observed link: {secondLink}", outcome.Err, StringComparison.Ordinal);
        EstateModel model = f.Estate.Load();
        Assert.Equal("answered", Asks.State(model, ask).State);
        RecordEnvelope[] closes = [.. model.OfType("operator-request-close")];
        Assert.Equal(2, closes.Length);
        Assert.Equal(firstLink, EstateModel.BodyString(Assert.Single(closes, close => close.Subject == first.Reference), "link"));
        Assert.Equal(secondLink, EstateModel.BodyString(Assert.Single(closes, close => close.Subject == second.Reference), "link"));
    }

    [Fact]
    public void ASelectedPublicationWithoutOneObservedLinkRefusesTheWholeCliAct()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope first = OperatorActTests.Request(f, "publication");
        RecordEnvelope second = OperatorActTests.Request(f, "publication");
        string listing = Save(f);

        CliHarness.Outcome outcome = Run(f, "--ready", "--by", f.Estate.OperatorId, "--from", listing, "--all", "--json",
            "--link", $"request:{first.Id}=https://example.test/observed");

        Assert.Equal(CommandContext.HasErrors, outcome.Code);
        Assert.Empty(outcome.Json.GetProperty("written").EnumerateArray());
        Assert.Contains($"--link request:{second.Id}", outcome.Json.GetProperty("problem").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
    }

    [Fact]
    public void ACorrectedSameFileCommandKeepsTheObservedPublicationLink()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope request = OperatorActTests.Request(f, "publication");
        string listing = Save(f), id = "request:" + request.Id;
        string link = id + "=https://example.test/record?edition=first&format=audio";

        CliHarness.Outcome outcome = Run(f, "--by", f.Estate.OperatorId, "--from", listing, "--select", id, "--link", link);

        Assert.Equal(2, outcome.Code);
        string replay = Assert.Single(outcome.Err.Split('\n'), line => line.StartsWith("Run: ", StringComparison.Ordinal));
        Assert.Contains(OperatorShellCommand.QuoteOption("--from", listing, OperatingSystem.IsWindows(), out _), replay, StringComparison.Ordinal);
        Assert.Contains(OperatorShellCommand.QuoteOption("--link", link, OperatingSystem.IsWindows(), out _), replay, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));

        JsonObject revision = JsonNode.Parse(request.Body.GetRawText())!.AsObject();
        revision["destination"] = "Another publication destination.";
        f.Estate.Add("operator-request", request.By, revision.ToJsonString(), request.Subject, request.Id);

        CliHarness.Outcome stale = Run(f, "--by", f.Estate.OperatorId, "--from", listing, "--select", id, "--link", link);

        Assert.Equal(2, stale.Code);
        Assert.Contains("supply its observed link again", stale.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("then: ", stale.Err, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
    }

    [Fact]
    public void AnActBindsToTheListingTheOperatorReadAndRefusesAnItemThatArrivedSince()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        string listing = Save(f);

        // Without a saved listing, and with no terminal to confirm one, nothing is signed.
        CliHarness.Outcome unbound = Run(f, "--ready", "--all", "--by", f.Estate.OperatorId);
        Assert.NotEqual(0, unbound.Code);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        // An ask that arrived after the listing was read refuses an act on all of it.
        OperatorAnswerTests.Ask(f, "Arrived later?", "Take it.");
        Assert.Equal(1, Run(f, "--ready", "--all", "--by", f.Estate.OperatorId, "--from", listing).Code);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        Assert.Empty(f.Estate.Load().OfType("decision"));
        // A selection from the listing read still signs only what it names.
        Assert.Equal(0, Run(f, "--ready", "--select", "close:STEP-1", "--by", f.Estate.OperatorId, "--from", listing).Code);
        Assert.Single(f.Estate.Load().OfType("acceptance"));
        Assert.Empty(f.Estate.Load().OfType("decision"));
    }

    [Fact]
    public void AChoiceThatCannotBeMadeRefusesWithoutAnyRecord()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        string listing = Save(f);

        Assert.Equal(1, Run(f, "--ready", "--dismiss", "close:STEP-1=Not this.", "--by", f.Estate.OperatorId, "--from", listing).Code);
        Assert.Equal(1, Run(f, "--ready", "--select", "close:NONE", "--by", f.Estate.OperatorId, "--from", listing).Code);
        Assert.Equal(2, Run(f, "--ready", "--select", "close:STEP-1").Code);
        Assert.Equal(2, Run(f, "--ready", "--skip", "close:STEP-1", "--by", f.Estate.OperatorId).Code);
        Assert.Equal(2, Run(f, "--ready", "--dismiss", "close:STEP-1", "--by", f.Estate.OperatorId).Code);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
    }

    [Fact]
    public void ARefusedMultiRecordActPrintsEveryFinding()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope first = OperatorActTests.Request(f, "action");
        RecordEnvelope second = OperatorActTests.Request(f, "action");
        string listing = Save(f);
        Finding[] expected = [];
        f.Api.BeforeValidatingRecords = records => expected = [.. records.SelectMany(record =>
            EstateChecks.Content(record.RelativePath, record.Bytes)).Where(finding => finding.Severity == Severity.Error)];

        // Each otherwise valid dismissal carries a synthetic machine path, checked when the entire batch is judged.
        string localPath = string.Join('/', "", "Users", "example", "notes");
        string[] inputs = ["--ready", "--by", f.Estate.OperatorId, "--from", listing,
            "--dismiss", $"request:{first.Id}=See {localPath}/first.", "--dismiss", $"request:{second.Id}=See {localPath}/second."];

        CliHarness.Outcome json = Run(f, [.. inputs, "--json"]);
        Assert.Equal(CommandContext.HasErrors, json.Code);
        Assert.Empty(json.Json.GetProperty("written").EnumerateArray());
        Assert.Equal(2, expected.Length);
        Assert.All(expected, finding => Assert.Equal("portability.absolute-path", finding.Code));
        JsonElement problem = json.Json.GetProperty("problem");
        Assert.Equal("rejected", problem.GetProperty("code").GetString());
        Assert.Equal(expected.OrderBy(finding => finding.Location, StringComparer.Ordinal)
                .Select(finding => new FindingDto("error", finding.Code, finding.Location, finding.Message)),
            problem.GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));

        CliHarness.Outcome human = Run(f, inputs);
        Assert.Equal(CommandContext.HasErrors, human.Code);
        Assert.Contains("2 errors", CliHarness.Unfold(human.Err), StringComparison.Ordinal);
        Assert.Equal(2, expected.Length);
        foreach (Finding finding in expected)
            Assert.Contains($"ERROR {finding.Code} {finding.Location}: {finding.Message}", human.Out, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
    }

    [Fact]
    public void AnActRefusedByAnUnrecoverableGeneratedBatchPrintsItsJournalFinding()
    {
        using var f = new OperatorCloseFixture();
        RecordEnvelope first = OperatorActTests.Request(f, "action");
        RecordEnvelope second = OperatorActTests.Request(f, "action");
        string listing = Save(f);
        string journal = BatchJournalRecoveryTests.UnrecoverableGeneratedBatch(f.Api.Session, f.Estate.OperatorId);
        FindingDto expected = Assert.Single(f.Api.Check().Findings, finding => finding.Code == "batch.outputs-incomplete");
        Assert.Equal("batch-journal:" + journal, expected.Location);
        string[] inputs = ["--ready", "--by", f.Estate.OperatorId, "--from", listing,
            "--dismiss", $"request:{first.Id}=No longer needed.", "--dismiss", $"request:{second.Id}=Also not needed."];

        CliHarness.Outcome json = Run(f, [.. inputs, "--json"]);
        Assert.NotEqual(0, json.Code);
        Assert.Empty(json.Json.GetProperty("written").EnumerateArray());
        JsonElement problem = json.Json.GetProperty("problem");
        Assert.Equal("reconcile-required", problem.GetProperty("code").GetString());
        Assert.Equal([expected], problem.GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!);

        CliHarness.Outcome human = Run(f, inputs);
        Assert.Equal(json.Code, human.Code);
        Assert.Contains($"ERROR {expected.Code} {expected.Location}: {expected.Message}", human.Out, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
    }

    [Theory]
    [InlineData("unknown", false)]
    [InlineData("unknown", true)]
    [InlineData("ambiguous", false)]
    [InlineData("ambiguous", true)]
    [InlineData("dismissal", false)]
    [InlineData("dismissal", true)]
    [InlineData("repeated", false)]
    [InlineData("repeated", true)]
    public void ASavedActWhoseNamesCannotBeTakenStillPrintsTheCurrentListingsFindings(string form, bool json)
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        var milestone = f.Add("MS-1", kind: "milestone");
        f.Estate.Add("work-status", f.Estate.OperatorId, """{"status":"submitted","note":"Ready for acceptance."}""", milestone.Order.Reference);
        f.Estate.Add("review", f.Estate.BuilderId, JsonSerializer.Serialize(new { independence = "independent-agent", outcome = "pass",
            summary = "Inspected the exact milestone.", findings = Array.Empty<string>() }), milestone.Order.Reference);
        string listing = Save(f), op = f.Estate.OperatorId;
        // A stored record that cannot be read after the listing was saved: the current listing is refused with its finding.
        string directory = Directory.CreateDirectory(Path.Combine(f.Estate.Root, "records", "operator-request", f.Estate.Operator.At[..7])).FullName;
        string invalid = Path.Combine(directory, Records.Identity.Ulid.NewUlid().Value + ".json");
        File.WriteAllText(invalid, "{");
        CliHarness.Outcome current = Run(f, "--ready", "--by", op, "--json");
        Assert.Equal(CommandContext.HasErrors, current.Code);
        FindingDto[] expected = current.Json.GetProperty("problem").GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!;
        Assert.Contains(expected, finding => finding.Location.EndsWith(Path.GetFileName(invalid), StringComparison.Ordinal));
        // Each names something the saved listing cannot take: no item, two items, a dismissal of no request, or one item twice.
        string[] names = form switch
        {
            "unknown" => ["--select", "STEP-9"],
            "ambiguous" => ["--select", "MS-1"],
            "dismissal" => ["--dismiss", "close:STEP-1=Not this."],
            _ => ["--select", "STEP-1", "--select", "close:STEP-1"],
        };

        CliHarness.Outcome refused = Run(f, ["--ready", "--by", op, "--from", listing, .. names, .. (json ? (string[])["--json"] : [])]);

        Assert.Equal(CommandContext.HasErrors, refused.Code);
        if (json)
        {
            Assert.Empty(refused.Json.GetProperty("written").EnumerateArray());
            Assert.Equal(expected, refused.Json.GetProperty("problem").GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!);
        }
        else
        {
            foreach (FindingDto finding in expected)
                Assert.Contains($"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}", refused.Out, StringComparison.Ordinal);
        }
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
    }

    [Fact]
    public void ARefusedReadyListingPrintsEveryFinding()
    {
        using var f = new OperatorCloseFixture(device: false);
        RecordEnvelope request = OperatorActTests.Request(f, "action");
        string directory = Path.Combine(f.Estate.Root, "records", "operator-request", request.At[..7]);
        string invalid = Path.Combine(directory, Records.Identity.Ulid.NewUlid().Value + ".json");
        File.WriteAllText(invalid, "{");

        CliHarness.Outcome json = Run(f, "--ready", "--json");
        Assert.Equal(CommandContext.HasErrors, json.Code);
        FindingDto[] expected = json.Json.GetProperty("problem").GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!;
        Assert.Contains(expected, finding => finding.Location.EndsWith(Path.GetFileName(invalid), StringComparison.Ordinal));

        CliHarness.Outcome human = Run(f, "--ready");
        Assert.Equal(CommandContext.HasErrors, human.Code);
        foreach (FindingDto finding in expected)
            Assert.Contains($"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}", human.Out, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("operator-request-close"));
    }

    // The listing the operator read, saved as operator act --ready --json writes it.
    private static string Save(OperatorCloseFixture f)
    {
        string path = Path.Combine(f.Estate.Root, "listing-" + Records.Identity.Ulid.NewUlid().Value + ".json");
        CliHarness.Outcome listed = Run(f, "--ready", "--by", f.Estate.OperatorId, "--json");
        Assert.Equal(0, listed.Code);
        File.WriteAllText(path, listed.Out);
        return path;
    }

    private static CliHarness.Outcome Run(OperatorCloseFixture fixture, params string[] arguments) =>
        CliHarness.RunWithApi(fixture.Api, null, ["--estate", fixture.Estate.Root, "operator", "act", .. arguments]);
}
