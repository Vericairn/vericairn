// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class WritePresenceCommandTests
{
    private static readonly string[] DecisionEffects = ["Proceed."];
    private static readonly string[] DecisionPaths = ["ship"];

    public WritePresenceCommandTests() => _ = CliHarness.BuiltExecutable;

    [Theory]
    [InlineData("required", false, null)]
    [InlineData("declared", false, null)]
    [InlineData("none", false, null)]
    [InlineData("none", true, null)]
    [InlineData("none", true, "per-action")]
    public void CliJudgmentsCheckPairedSignersAndDeviceRequests(string presence, bool authenticateRequest, string? charterPresence)
    {
        using var fixture = new OperatorCloseFixture();
        TestEstate estate = fixture.Estate;
        RecordEnvelope result = fixture.Add("TEST-1").Result;
        using var phone = new WritePresenceSigner(estate, fixture.Api, presence, charterPresence, holdKey: !authenticateRequest);
        Assert.Equal(charterPresence, EstateType.PresencePolicy(estate.Load()));
        if (authenticateRequest)
            Assert.False(Assert.Single(fixture.Api.Devices(), d => d.Id == phone.Device).HeldHere);

        // The CLI borrows the runtime that already authenticated the request. Its local file key remains the proposed signer.
        using var scope = authenticateRequest ? fixture.Api.ForDeviceRequest(phone.Device, phone.PublicKey, "local-network") : null;
        CliHarness.Outcome outcome = RunWrite(estate, fixture.Api, """{"statement":"Accept the inspected result.","basis":[],"self":false}""",
            "records", "new", "acceptance", "--by", estate.OperatorId,
            "--subject", Subject(result), "--body", "-");
        if (presence == "required")
        {
            Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
            RecordEnvelope accepted = Assert.Single(estate.Load().OfType("acceptance"));
            Assert.Equal(phone.Device, Assert.Single(accepted.Signatures).Device);
            return;
        }

        Assert.True(outcome.Code != 0, outcome.Out + outcome.Err);
        JsonElement problem = outcome.Json.GetProperty("problem");
        Assert.Equal("presence-required", problem.GetProperty("code").GetString());
        Assert.Contains(authenticateRequest ? fixture.Device! : phone.Device, problem.GetProperty("message").GetString()!, StringComparison.Ordinal);
        Assert.Empty(estate.Load().OfType("acceptance"));
        Assert.Equal(0, phone.Signatures);
    }

    public static TheoryData<string, string> Paths()
    {
        var cases = new TheoryData<string, string>();
        foreach (string path in new[] { "records new decision", "records new acceptance", "records new reviewed pause",
            "records new result decision", "work result decision", "decisions new", "goal accept", "goal accept and close", "goal decide", "goal decide with attempt", "operator act", "operator answer", "operator close", "operator record",
            "operator done", "operator dismiss", "operator act dismiss",
            "prompt use --ask", "work review", "docs review", "goal evaluate" })
        {
            foreach (string presence in new[] { "required", "declared", "none" }) cases.Add(path, presence);
            if (path is "records new decision" or "decisions new" or "goal accept and close" or "goal decide" or "operator act" or
                "operator record" or "prompt use --ask" or "work review" or "docs review")
                cases.Add(path, "desktop");
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task AWriteThatRequiresPresenceUsesTheVerifiedDevice(string path, string presence)
    {
        if (path == "decisions new")
        {
            using var f = new DecisionFixture();
            DecisionNewRequest r = f.Request;
            Check(f.Estate, f.Service, presence, "decision", null,
                "decisions", "new", "--by", r.By, "--ask", r.Ask, "--statement", r.Statement, "--answered-at", r.AnsweredAt,
                "--base", r.BaseCommit, "--title", r.Title, "--summary", r.Summary, "--synthesis", r.Synthesis,
                "--effect", Assert.Single(r.Effects), "--document", Assert.Single(r.Documents));
            return;
        }

        if (path == "operator record")
        {
            await OperatorRecordTests.AcceptanceFixture.RunAsync((estate, service, request) =>
            {
                Check(estate, service, presence, "acceptance", request.Body.GetRawText(),
                    "operator", "record", request.Type, "--by", request.By, "--subject", request.Subject!, "--body", "-", "--wait-seconds", "0");
                return Task.CompletedTask;
            });
            return;
        }

        if (path == "goal accept and close")
        {
            using var flow = new FlowFixture();
            using EstateService flowApi = EstateService.Open(flow.Estate.Root);
            flowApi.KeyStores = [flow.Policies.OperatorSigner.Store];
            flow.Estate.Add("work-order", flow.Estate.OperatorId,
                """{"key":"PUBLISHED","kind":"ordinary","title":"Published","intent":"Test the publication record.","scope":["marker"],"exitQuestion":"Is it published?","inputs":[],"deliverables":["release"]}""");
            WriteOutcome evaluation = flowApi.GoalEvaluate(flow.Goal.Id, new(flow.Estate.BuilderId, "Read the publication record."));
            Assert.True(evaluation.Ok, evaluation.Problem?.Message);
            Check(flow.Estate, flowApi, presence, "acceptance", null, "goal", "accept", flow.Goal.Id, "--by", flow.Estate.OperatorId,
                "--statement", "The condition holds.", "--reason", "The workflow's unfinished steps are no longer needed.");
            return;
        }

        if (path is "goal decide" or "goal decide with attempt")
        {
            using var flow = new GoalDecisionPresenceFixture(withOpenAttempt: path == "goal decide with attempt");
            Check(flow.Estate, flow.Api, presence, "result", null, "goal", "decide", flow.Goal.Id, "--by", flow.Estate.OperatorId,
                "--step", "gate", "--path", "ship", "--reason", "The lyrics are ready.", "--evidence", flow.Evidence.Id);
            return;
        }

        if (path is "records new result decision" or "work result decision")
        {
            using var flow = new GoalDecisionPresenceFixture(withOpenAttempt: true);
            RecordEnvelope attempt = flow.Attempt!;
            string body = JsonSerializer.Serialize(new
            {
                outcome = "completed", summary = "Decided: ship.", outputs = Array.Empty<string>(), evidence = Array.Empty<string>(),
                checks = Array.Empty<string>(), limitations = Array.Empty<string>(), unresolvedEffects = Array.Empty<string>(), nextStep = "none",
                decision = new { paths = DecisionPaths, reasons = "The lyrics are ready.", evidence = new[] { PolicyFixture.Ref(flow.Evidence) } },
            });
            string[] command = path == "work result decision" ? ["work", "result", attempt.Id]
                : ["records", "new", "result", "--subject", Subject(attempt)];
            Check(flow.Estate, flow.Api, presence, "result", body, [.. command, "--by", flow.Estate.OperatorId, "--body", "-"]);
            return;
        }

        using var fixture = new OperatorCloseFixture(device: false);
        TestEstate estate = fixture.Estate;
        EstateService service = fixture.Api;
        string by = estate.OperatorId;
        switch (path)
        {
            case "records new decision":
                RecordEnvelope question = OperatorAnswerTests.Ask(fixture, "Proceed?", "Proceed.");
                string body = JsonSerializer.Serialize(new
                {
                    title = "Proceed", statement = "Proceed.", summary = "Proceed.", synthesis = "Proceed on the evidence.",
                    effects = DecisionEffects, affects = Array.Empty<string>(), decidedBy = by, decidedAt = question.At,
                    stake = "low", notAuthorized = Array.Empty<string>(), answers = new[] { question.Id },
                });
                Check(estate, service, presence, "decision", body, "records", "new", "decision", "--by", by, "--body", "-");
                break;
            case "records new acceptance":
                RecordEnvelope result = fixture.Add("TEST-1").Result;
                Check(estate, service, presence, "acceptance", """{"statement":"Accept the inspected result.","basis":[],"self":false}""",
                    "records", "new", "acceptance", "--by", by, "--subject", Subject(result), "--body", "-");
                break;
            case "records new reviewed pause":
                RecordEnvelope activeGoal = Goal(fixture);
                RecordEnvelope active = estate.Add("goal-status", by, """{"status":"active","note":"Begin."}""", activeGoal.Reference);
                Check(estate, service, presence, "goal-status", $$"""{"status":"paused","note":"Pause now.","activeStatusHash":"{{active.ComputedHash}}"}""",
                    "records", "new", "goal-status", "--by", by, "--subject", Subject(activeGoal), "--body", "-");
                break;
            case "goal accept":
                RecordEnvelope goal = Goal(fixture);
                estate.Add("goal-status", by, """{"status":"active","note":"Begin."}""", goal.Reference);
                WriteOutcome evaluation = service.GoalEvaluate(goal.Id, new(estate.BuilderId, "The estate's charter is present."));
                Assert.True(evaluation.Ok, evaluation.Problem?.Message);
                Check(estate, service, presence, "acceptance", null, "goal", "accept", goal.Id, "--by", by, "--statement", "The condition holds.");
                break;
            case "operator done":
            case "operator dismiss":
                RecordEnvelope request = OperatorActTests.Request(fixture, "action");
                string subcommand = path == "operator done" ? "done" : "dismiss";
                string[] reason = subcommand == "dismiss" ? ["--reason", "No longer needed."] : [];
                Check(estate, service, presence, "operator-request-close", null, ["operator", subcommand, request.Id, "--by", by, .. reason]);
                break;
            case "operator act":
            case "operator act dismiss":
                string[] choice;
                if (path == "operator act")
                {
                    fixture.Add("TEST-1");
                    choice = ["--all"];
                }
                else
                {
                    RecordEnvelope dismiss = OperatorActTests.Request(fixture, "action");
                    choice = ["--dismiss", $"request:{dismiss.Id}=No longer needed."];
                }
                string listingPath = Path.Combine(estate.Root, "listing.json");
                CliHarness.Outcome listing = CliHarness.RunWithApi(service, null, "--estate", estate.Root, "--json", "operator", "act", "--ready", "--by", by);
                Assert.Equal(0, listing.Code);
                File.WriteAllText(listingPath, listing.Out);
                string recordType = path == "operator act" ? "acceptance" : "operator-request-close";
                Check(estate, service, presence, recordType, null, ["operator", "act", "--ready", "--by", by, "--from", listingPath, .. choice]);
                break;
            case "operator answer":
                OperatorAnswerTests.Ask(fixture, "Proceed?", "Proceed.");
                Check(estate, service, presence, "decision", null, "operator", "answer", "--all", "--by", by);
                break;
            case "operator close":
                fixture.Add("TEST-1");
                Check(estate, service, presence, "acceptance", null, "operator", "close", "--all", "--by", by);
                break;
            case "prompt use --ask":
                RecordEnvelope ask = OperatorAnswerTests.Ask(fixture, "Proceed?", "Proceed.");
                Check(estate, service, presence, "decision", null, "prompt", "use", "foundation:summarize-evidence", "--by", by,
                    "--ask", ask.Id, "--value", "topic=the evidence");
                break;
            case "work review":
                RecordEnvelope reviewed = fixture.Add("TEST-1").Result;
                string review = JsonSerializer.Serialize(new
                {
                    independence = "operator", outcome = "pass", summary = "Read the result and checked the work.",
                    findings = Array.Empty<string>(), read = new[] { new { type = reviewed.Type, id = reviewed.Id, hash = reviewed.ComputedHash } },
                });
                Check(estate, service, presence, "review", review, "work", "review", reviewed.Id, "--by", by,
                    "--expected", reviewed.ComputedHash, "--body", "-");
                break;
            case "goal evaluate":
                RecordEnvelope evaluating = Goal(fixture);
                Check(estate, service, presence, "review", null, "goal", "evaluate", evaluating.Id, "--by", by, "--summary", "Read the charter.");
                break;
            case "docs review":
                const string guide = "docs/guide.md";
                estate.WriteFile(guide, "# Guide\n\nA guide.\n");
                estate.Add("living-document", by, $$"""{"path":"{{guide}}","title":"Guide","kind":"authored","source":"estate-file","triggers":[{"on":"decision","level":"warn"}],"summary":"A guide."}""");
                Check(estate, service, presence, "document-review", null,
                    "docs", "review", guide, "--by", by, "--outcome", "current", "--summary", "Read the guide.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(path), path, "Unknown test path.");
        }
    }

    private static RecordEnvelope Goal(OperatorCloseFixture fixture) => fixture.Estate.Add("goal", fixture.Estate.OperatorId, $$$"""
        {"title":"Check the estate","objective":"Check the charter.","completion":[{"record":{"type":"estate","min":1}}],
         "constraints":["no publication"],"kind":"finite","sponsor":"{{{fixture.Estate.OperatorId}}}",
         "budget":{"wallMinutes":60,"attemptsPerStep":2},"plan":{"policy":"proposed-by-planner","approval":"sponsor-approves"},"inputs":[]}
        """);

    private static string Subject(RecordEnvelope record) => $"{record.Type}:{record.Id}:{record.ComputedHash}";

    private static void Check(TestEstate estate, EstateService service, string presence, string type, string? input, params string[] arguments)
    {
        using var signer = new WritePresenceSigner(estate, service, presence);
        HashSet<string> before = [.. estate.Load().Records.Select(record => record.Id)];
        CliHarness.Outcome outcome = RunWrite(estate, service, input, arguments);
        RecordEnvelope[] written = [.. estate.Load().Records.Where(record => !before.Contains(record.Id))];

        if (presence is "required" or "desktop")
        {
            Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
            Assert.Equal(signer.Device, Assert.Single(Assert.Single(written, record => record.Type == type).Signatures).Device);
            Assert.True(signer.Signatures > 0);
            return;
        }

        Assert.True(outcome.Code != 0, outcome.Out + outcome.Err);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Out), outcome.Err);
        JsonElement problem = outcome.Json.GetProperty("problem");
        Assert.Equal("presence-required", problem.GetProperty("code").GetString());
        Assert.Contains(signer.Device, problem.GetProperty("message").GetString()!, StringComparison.Ordinal);
        Assert.Contains("verified", problem.GetProperty("message").GetString()!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(written);
        Assert.Equal(0, signer.Signatures);
    }

    private static CliHarness.Outcome RunWrite(TestEstate estate, EstateService service, string? input, params string[] arguments)
    {
        string scratch = CliHarness.TempDirectory("write-presence-input");
        try
        {
            if (input is not null)
                arguments[Array.IndexOf(arguments, "--body") + 1] = CliHarness.WriteJson(scratch, "body.json", input);
            return CliHarness.RunWithApi(service, null, ["--estate", estate.Root, "--json", .. arguments]);
        }
        finally { CliHarness.Delete(scratch); }
    }
}
