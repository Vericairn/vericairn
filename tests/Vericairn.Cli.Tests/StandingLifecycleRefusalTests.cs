// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class StandingLifecycleRefusalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusedStandingPausesReportEachGoalsFindings(bool json)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(3);
        TemplateDefinition flow = FlowFixture.Install(estate, StandingFlows.Researcher());
        string[] goals = [AddStanding(estate, flow, "RES-1", "the book"), AddStanding(estate, flow, "RES-2", "the album")];
        using EstateService service = EstateService.Open(estate.Root);
        Assert.Equal(0, service.Check().Errors);
        string path = string.Join('/', "", "Users", "example", "notes");
        string note = "See " + path + ". " + new string('a', 4001);
        string[] command = ["--estate", estate.Root, "goal", "pause", "--standing", "--by", estate.OperatorId, "--note", note];

        CliHarness.Outcome refusal = CliHarness.RunWithApi(service, null, json ? [.. command, "--json"] : command);

        Assert.Equal(CommandContext.Clean, refusal.Code);
        Assert.All(service.Goals(), goal => Assert.Equal("active", goal.Status));
        Assert.Equal(2, estate.Load().OfType("goal-status").Count());

        if (json)
        {
            JsonElement[] receipts = refusal.Json.GetProperty("standing").EnumerateArray().ToArray();
            Assert.Equal(goals.Order(StringComparer.Ordinal), receipts.Select(row => row.GetProperty("goal").GetString()!).Order(StringComparer.Ordinal));
            foreach (JsonElement receipt in receipts)
            {
                Assert.False(receipt.GetProperty("paused").GetBoolean());
                Assert.Equal(JsonValueKind.Null, receipt.GetProperty("record").ValueKind);
                Assert.Equal("Not written: the estate would be invalid with this record (2 errors).", receipt.GetProperty("problem").GetString());
                FindingDto[] findings = receipt.GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!;
                Assert.Equal(2, findings.Length);
                Assert.All(findings, finding => Assert.Equal("error", finding.Severity));
                Assert.Contains(findings, f => f.Code == "body.length" && f.Message == "'note' must be 1 to 4000 characters."
                    && f.Location.StartsWith("records/goal-status/", StringComparison.Ordinal) && f.Location.EndsWith("#body.note", StringComparison.Ordinal));
                Assert.Contains(findings, f => f.Code == "portability.absolute-path" && f.Message.StartsWith("Machine-specific absolute path.", StringComparison.Ordinal)
                    && f.Location.StartsWith("records/goal-status/", StringComparison.Ordinal));
            }
        }
        else
        {
            string[] rows = refusal.Out.Split("not paused  ", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, rows.Length);
            foreach (string goal in goals)
            {
                string row = Assert.Single(rows, line => line.StartsWith(goal, StringComparison.Ordinal));
                Assert.Matches(@"ERROR body\.length records/goal-status/[^ ]+#body\.note: 'note' must be 1 to 4000 characters\.", row);
                Assert.Matches(@"ERROR portability\.absolute-path records/goal-status/[^ ]+: Machine-specific absolute path\.", row);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStandingPauseThatFailsOnALaterGoalKeepsTheEarlierGoalsFindings(bool json)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(3);
        TemplateDefinition flow = FlowFixture.Install(estate, StandingFlows.Researcher());
        string[] goals = [AddStanding(estate, flow, "RES-1", "the book"), AddStanding(estate, flow, "RES-2", "the album")];
        using EstateService service = EstateService.Open(estate.Root);
        // The first goal's pause is refused with typed findings; reading the second goal then fails.
        IEstateApi api = DispatchProxy.Create<IEstateApi, SecondGoalReadFails>();
        ((SecondGoalReadFails)api).Inner = service;
        string note = "See " + string.Join('/', "", "Users", "example", "notes") + ".";
        string[] command = ["--estate", estate.Root, "goal", "pause", "--standing", "--by", estate.OperatorId, "--note", note];

        CliHarness.Outcome failed = CliHarness.RunWithApi(api, null, json ? [.. command, "--json"] : command);

        Assert.Equal(CommandContext.Failed, failed.Code);
        Assert.Contains("error: " + SecondGoalReadFails.Failure, failed.Err, StringComparison.Ordinal);
        Assert.All(service.Goals(), goal => Assert.Equal("active", goal.Status));
        if (json)
        {
            JsonElement result = failed.Json;
            Assert.False(result.GetProperty("ok").GetBoolean());
            Assert.Equal("failed", result.GetProperty("status").GetString());
            Assert.Equal(SecondGoalReadFails.Failure, result.GetProperty("problem").GetProperty("message").GetString());
            JsonElement receipt = Assert.Single(result.GetProperty("standing").EnumerateArray());
            Assert.Contains(receipt.GetProperty("goal").GetString(), goals);
            Assert.False(receipt.GetProperty("paused").GetBoolean());
            Assert.Equal("Not written: the estate would be invalid with this record (1 error).", receipt.GetProperty("problem").GetString());
            FindingDto finding = Assert.Single(receipt.GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!);
            Assert.Equal(("error", "portability.absolute-path"), (finding.Severity, finding.Code));
            Assert.StartsWith("records/goal-status/", finding.Location, StringComparison.Ordinal);
        }
        else
        {
            string row = Assert.Single(failed.Out.Split("not paused  ", StringSplitOptions.RemoveEmptyEntries));
            Assert.Matches(@"ERROR portability\.absolute-path records/goal-status/[^ ]+: Machine-specific absolute path\.", row);
        }
    }

    // From 0.9.7 (FIX-220): the runtime, except that its second goal read fails as a local read can.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852", Justification = "DispatchProxy generates a subclass at runtime.")]
    public class SecondGoalReadFails : DispatchProxy
    {
        internal const string Failure = "Synthetic goal read failure.";
        private int reads;

        internal IEstateApi Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is nameof(IEstateApi.Goal) or nameof(IEstateApi.GoalAsync) && ++reads == 2)
                return targetMethod.Name == nameof(IEstateApi.Goal) ? throw new IOException(Failure) : Task.FromException<GoalResponse?>(new IOException(Failure));
            try { return targetMethod.Invoke(Inner, args); }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception.InnerException);
                throw;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StandingStopKeepsItsReceiptAndEveryRefusedRetirementFinding(bool json)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(3);
        TemplateDefinition flow = FlowFixture.Install(estate, StandingFlows.Researcher());
        string goal = AddStanding(estate, flow, "RES-1", "the book");
        using EstateService service = EstateService.Open(estate.Root);
        Assert.Equal(0, service.Check().Errors);
        string[] journalIds = [Ulid.NewUlid().Value, Ulid.NewUlid().Value];
        string journals = Directory.CreateDirectory(BatchJournal.Directory(service.Session)).FullName;
        string[] files = [.. journalIds.Select(id => Path.Combine(journals, id + ".json"))];
        // Introduce the local journal problem after the goal-status has passed its journal check.
        service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "goal-status"))
                foreach (string file in files) File.WriteAllText(file, "{");
        };
        string[] command = ["--estate", estate.Root, "goal", "stop", goal, "--by", estate.OperatorId];

        CliHarness.Outcome stop;
        try
        {
            stop = CliHarness.RunWithApi(service, null, json ? [.. command, "--json"] : command);
        }
        finally
        {
            foreach (string file in files) File.Delete(file);
        }

        Assert.Equal(CommandContext.Clean, stop.Code);
        RecordEnvelope stored = Assert.Single(estate.Load().OfType("goal-status"), record => EstateModel.BodyString(record, "status") == "abandoned");
        Assert.Equal(goal, stored.Subject!.Id);
        Assert.Empty(estate.Load().OfType("work-status"));
        Assert.Contains("Work order RES-1 was not retired", stop.Err, StringComparison.Ordinal);
        const string journalMessage = "The journal contains malformed or truncated JSON.";
        if (json)
        {
            Assert.Equal(stored.Id, stop.Id);
            Assert.Equal(stored.ComputedHash, stop.Hash);
            Problem problem = stop.Json.GetProperty("retirementProblem").Deserialize<Problem>(ProtocolJson.Options)!;
            Assert.Equal("reconcile-required", problem.Code);
            Assert.Equal(2, problem.Findings.Count);
            foreach (string id in journalIds)
            {
                FindingDto finding = Assert.Single(problem.Findings, finding => finding.Location == "batch-journal:" + id);
                Assert.Equal("batch.unreadable", finding.Code);
                Assert.StartsWith(journalMessage, finding.Message, StringComparison.Ordinal);
            }
        }
        else
        {
            Assert.Contains(stored.Id, stop.Out, StringComparison.Ordinal);
            Assert.Contains(stored.ComputedHash, stop.Out, StringComparison.Ordinal);
            foreach (string id in journalIds)
                Assert.Contains($"WARNING batch.unreadable batch-journal:{id}: {journalMessage}", stop.Out, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OpenApiDescribesTheTypedRetirementRefusal()
    {
        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement writeOutcome = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("WriteOutcome");
        Assert.Equal("#/components/schemas/Problem", writeOutcome.GetProperty("properties").GetProperty("retirementProblem").GetProperty("$ref").GetString());
        if (writeOutcome.TryGetProperty("required", out JsonElement required))
            Assert.DoesNotContain(required.EnumerateArray(), name => name.GetString() == "retirementProblem");
    }

    private static string AddStanding(TestEstate estate, TemplateDefinition flow, string key, string topic)
    {
        string op = estate.OperatorId;
        string work = estate.Add("work-order", op, $$"""
            {"key":"{{key}}","kind":"ordinary","title":"Research the subject","intent":"Keep researching the subject.",
             "scope":["path:research/"],"exitQuestion":"Is each occurrence researched?","inputs":[],"deliverables":["Findings"]}
            """).Id;
        var body = new JsonObject
        {
            ["title"] = "Research " + topic, ["objective"] = "Keep researching " + topic + ".",
            ["completion"] = new JsonArray(new JsonObject { ["record"] = FlowFixture.Marker("RESEARCHED") }),
            ["constraints"] = new JsonArray(), ["kind"] = "stewardship", ["sponsor"] = op,
            ["budget"] = new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 2 },
            ["roles"] = new JsonArray(FlowFixture.Role("researcher", estate.BuilderId)),
            ["plan"] = new JsonObject
            {
                ["policy"] = "given", ["approval"] = "sponsor-approves", ["workOrders"] = new JsonArray(work),
                ["standing"] = new JsonObject
                {
                    ["pin"] = FlowFixture.Pin(flow), ["subject"] = new JsonObject { ["topic"] = topic },
                    ["triggers"] = new JsonArray(StandingFlows.Monthly()),
                    ["period"] = new JsonObject { ["unit"] = "months", ["runs"] = 4, ["wallMinutes"] = 120 },
                    ["until"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddYears(1)),
                },
            },
            ["inputs"] = new JsonArray(),
        };
        RecordEnvelope goal = estate.Add("goal", op, body.ToJsonString());
        estate.Add("goal-status", op, """{"status":"active","note":"Activated for the test."}""", subject: goal.Reference);
        return goal.Id;
    }
}
