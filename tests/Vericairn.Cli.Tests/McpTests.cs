// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

/// <summary>The MCP server: the protocol subset over streams, reads for every connection, writes only for an admitted device, descriptions as data.</summary>
[Collection("cli")]
public class McpTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public async Task BoundBriefAndTriageScopeApplyToCallsAsWellAsListings()
    {
        string root = CliHarness.TempDirectory("mcp-bound-scope");
        try
        {
            CliHarness.Ok("--estate", root, "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "MCP scope.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", Commit);
            using EstateService api = EstateService.Open(root);
            bool active = true;
            var registry = new ToolRegistry(api, null)
            {
                RunScope = new RunToolScope(true, true, () => active, (_, _) => false, () => "Pinned brief.",
                    arguments => arguments["workOrder"]?.GetValue<string>() == "W-1"),
            };

            Assert.Contains(registry.Visible(), tool => tool.Name == "work_brief");
            Assert.DoesNotContain(registry.Visible(), tool => tool.Name == "estate_status" || tool.Writes);
            Assert.Equal("Pinned brief.", registry.Call("work_brief", new JsonObject { ["workOrder"] = "W-1" }).Text);
            Assert.Contains("mcp.record-reach", registry.Call("record_get", new JsonObject { ["id"] = "other-record" }).Text, StringComparison.Ordinal);
            Assert.Contains("operation.triage-scope", registry.Call("work_attempt", new JsonObject()).Text, StringComparison.Ordinal);
            Assert.Empty((await registry.ResourcesListAsync(TestContext.Current.CancellationToken))["resources"]!.AsArray());
            Assert.Empty((await registry.PromptsListAsync(TestContext.Current.CancellationToken))["prompts"]!.AsArray());

            active = false;
            Assert.Empty(registry.Visible());
            Assert.Contains("mcp.binding", registry.Call("work_brief", new JsonObject { ["workOrder"] = "W-1" }).Text, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public void SpeaksTheProtocolSubsetAndListsOnlyReadsWithoutADevice()
    {
        string root = CliHarness.TempDirectory("mcp-read");
        try
        {
            CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "MCP pilot.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit);
            using EstateService api = EstateService.Open(root);
            List<JsonObject> replies = Drive(api, null,
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}""",
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"estate_status","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"work_brief","arguments":{"workOrder":"NOPE"}}}""",
                """{"jsonrpc":"2.0","id":6,"method":"nothing/here"}""",
                """this is not json""",
                """{"jsonrpc":"2.0","id":"seven","method":"tools/call","params":{"name":"work_attempt","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":8,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""");

            Assert.Equal(9, replies.Count);
            JsonObject initialized = replies[0];
            Assert.Equal("2025-06-18", initialized["result"]!["protocolVersion"]!.GetValue<string>());
            Assert.Equal("vericairn", initialized["result"]!["serverInfo"]!["name"]!.GetValue<string>());
            Assert.False(initialized["result"]!["capabilities"]!["prompts"]!["listChanged"]!.GetValue<bool>());
            Assert.False(initialized["result"]!["capabilities"]!["resources"]!["listChanged"]!.GetValue<bool>());
            Assert.False(initialized["result"]!["capabilities"]!["resources"]!["subscribe"]!.GetValue<bool>());
            Assert.DoesNotContain("you must", initialized["result"]!["instructions"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
            Assert.Empty(replies[1]["result"]!.AsObject());

            List<string> names = replies[2]["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
            Assert.Contains("estate_status", names);
            JsonNode? statusTool = Assert.Single(replies[2]["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "estate_status");
            Assert.Contains("A successful read can populate the machine-local cache of record content findings.", statusTool!["description"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Contains("work_brief", names);
            Assert.Contains("asks_list", names);
            Assert.Contains("prompts_list", names);
            Assert.DoesNotContain("prompt_use", names);
            Assert.Contains("requests_list", names);
            Assert.False(new ToolRegistry(api, null).All.Single(tool => tool.Name == "requests_list").Writes);
            Assert.Contains("release_submit_check", names);
            Assert.DoesNotContain(names, name => name.StartsWith("operator_", StringComparison.Ordinal));
            Assert.DoesNotContain(new ToolRegistry(api, null).All, tool => tool.Name.StartsWith("operator_", StringComparison.Ordinal));
            Assert.DoesNotContain("work_attempt", names);
            foreach (JsonNode? tool in replies[2]["result"]!["tools"]!.AsArray())
            {
                string description = tool!["description"]!.GetValue<string>();
                Assert.DoesNotContain("you must", description, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("always ", description, StringComparison.OrdinalIgnoreCase);
                Assert.Equal("object", tool["inputSchema"]!["type"]!.GetValue<string>());
            }

            JsonObject status = replies[3];
            Assert.False(status["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("\"workOrders\"", status["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.True(replies[4]["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("No work order 'NOPE'", replies[4]["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(-32601, replies[5]["error"]!["code"]!.GetValue<int>());
            Assert.Equal(-32700, replies[6]["error"]!["code"]!.GetValue<int>());
            Assert.Equal("seven", replies[7]["id"]!.GetValue<string>());
            Assert.Equal(-32602, replies[7]["error"]!["code"]!.GetValue<int>());
            Assert.Equal("2025-06-18", replies[8]["result"]!["protocolVersion"]!.GetValue<string>());
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public void WritesAppearForAnAdmittedDeviceAndAreSigned()
    {
        string root = CliHarness.TempDirectory("mcp-write");
        string scratch = CliHarness.TempDirectory("mcp-write-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "MCP writes.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json", """{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"Through MCP.","scope":["widget"],"exitQuestion":"Does it build?","inputs":[],"deliverables":["widget.txt"]}"""));
            string assignment = CliHarness.Ok("--estate", root, "--json", "work", "assign", "W-1", "--contributor", builder, "--by", op, "--brief", CliHarness.WriteJson(scratch, "brief.json", """{"outcome":"A widget.","sources":[],"permittedChanges":["the widget"],"prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["widget.txt"],"reviewCriteria":["tests pass"],"recovery":"Record a result before stopping."}""")).Id;

            using EstateService api = EstateService.Open(root);
            Assert.DoesNotContain("work_attempt", ToolNames(Drive(api, builder, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")[0]));

            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", builder, "--name", "Builder device").Id;
            // The operator's own device is the estate's first authority and signs the admission of every later device.
            string operatorDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", operatorDevice, "--by", op, "--note", "The first authority.");
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "Test.");

            List<JsonObject> replies = Drive(api, builder,
                """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"work_attempt","arguments":{"assignment":"@ASSIGNMENT@","workspace":"example repository, main","note":"Start."}}}""".Replace("@ASSIGNMENT@", assignment, StringComparison.Ordinal));
            Assert.Contains("work_attempt", ToolNames(replies[0]));
            Assert.Contains("work_result", ToolNames(replies[0]));
            // A worker sees only the writes of its contract; recording a prompt use is the operator's through MCP.
            Assert.DoesNotContain("prompt_use", ToolNames(replies[0]));
            Assert.DoesNotContain(ToolNames(replies[0]), name => name.StartsWith("changes_", StringComparison.Ordinal));
            JsonObject attempt = replies[1];
            Assert.False(attempt["result"]!["isError"]!.GetValue<bool>(), attempt.ToJsonString());
            using JsonDocument outcome = JsonDocument.Parse(attempt["result"]!["content"]![0]!["text"]!.GetValue<string>());
            string attemptId = outcome.RootElement.GetProperty("written").GetProperty("id").GetString()!;

            Assert.Contains("work_progress", ToolNames(replies[0]));
            JsonNode progressSchema = replies[0]["result"]!["tools"]!.AsArray().Single(t => t!["name"]!.GetValue<string>() == "work_progress")!["inputSchema"]!;
            Assert.Equal(3, progressSchema["properties"]!["progress"]!["oneOf"]!.AsArray().Count);
            Assert.Equal("string", progressSchema["properties"]!["statusText"]!["type"]!.GetValue<string>());
            JsonObject progress = Drive(api, builder, """{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"work_progress","arguments":{"attempt":"@ATTEMPT@","phase":"build","note":"The build is underway.","state":"active"}}}""".Replace("@ATTEMPT@", attemptId, StringComparison.Ordinal))[0];
            Assert.False(progress["result"]!["isError"]!.GetValue<bool>(), progress.ToJsonString());
            Assert.Contains("The build is underway.", CliHarness.Ok("--estate", root, "progress").Out, StringComparison.Ordinal);
            Assert.Empty(api.Records("work-progress"));
            JsonObject malformedProgress = Drive(api, builder, """{"jsonrpc":"2.0","id":22,"method":"tools/call","params":{"name":"work_progress","arguments":{"attempt":"@ATTEMPT@","phase":"malformed","note":"Reading.","state":"completed","progress":{"type":"best-effort","percent":101},"statusText":"Reading the widget."}}}""".Replace("@ATTEMPT@", attemptId, StringComparison.Ordinal))[0];
            Assert.True(malformedProgress["result"]!["isError"]!.GetValue<bool>(), malformedProgress.ToJsonString());
            Assert.Empty(api.Records("work-progress"));
            JsonObject completedProgress = Drive(api, builder, """{"jsonrpc":"2.0","id":21,"method":"tools/call","params":{"name":"work_progress","arguments":{"attempt":"@ATTEMPT@","phase":"build","note":"The build passed.","state":"completed"}}}""".Replace("@ATTEMPT@", attemptId, StringComparison.Ordinal))[0];
            Assert.False(completedProgress["result"]!["isError"]!.GetValue<bool>(), completedProgress.ToJsonString());
            Assert.Single(api.Records("work-progress"));

            JsonObject record = Drive(api, null, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"record_get","arguments":{"id":"@ATTEMPT@"}}}""".Replace("@ATTEMPT@", attemptId, StringComparison.Ordinal))[0];
            using JsonDocument envelope = JsonDocument.Parse(record["result"]!["content"]![0]!["text"]!.GetValue<string>());
            JsonElement signatures = envelope.RootElement.GetProperty("envelope").GetProperty("signatures");
            Assert.Equal(1, signatures.GetArrayLength());
            Assert.Equal(device, signatures[0].GetProperty("device").GetString());

            JsonObject resultReply = Drive(api, builder, """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"work_result","arguments":{"attempt":"@ATTEMPT@","body":{"outcome":"completed","summary":"Done.","outputs":[],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}}}}""".Replace("@ATTEMPT@", attemptId, StringComparison.Ordinal))[0];
            Assert.False(resultReply["result"]!["isError"]!.GetValue<bool>(), resultReply.ToJsonString());
            Assert.Contains("next step: none", CliHarness.Ok("--estate", root, "work", "brief", "W-1").Out, StringComparison.Ordinal);

            // A refused write is an error result with the runtime's findings, never an exception or a silent success.
            JsonObject refused = Drive(api, builder, """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"work_result","arguments":{"attempt":"@ATTEMPT@","body":{"outcome":"completed"}}}}""".Replace("@ATTEMPT@", attemptId, StringComparison.Ordinal))[0];
            Assert.True(refused["result"]!["isError"]!.GetValue<bool>());
        }
        finally
        {
            CliHarness.Delete(root);
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void TheDocumentToolsShowWhatIsDueAndRecordTheActingPrincipalsReview()
    {
        string root = CliHarness.TempDirectory("mcp-documents");
        string scratch = CliHarness.TempDirectory("mcp-documents-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "MCP documents.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", builder, "--name", "Builder device", "--custody", "file").Id;
            // The operator's own device is the estate's first authority and signs the admission of every later device.
            string operatorDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", operatorDevice, "--by", op, "--note", "The first authority.");
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "Test.");
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            File.WriteAllText(Path.Combine(root, "docs", "guide.md"), "# Guide\n");
            CliHarness.Ok("--estate", root, "--json", "docs", "declare", "--by", op, "--body", CliHarness.WriteJson(scratch, "declaration.json", """{"path":"docs/guide.md","title":"Guide","kind":"authored","source":"estate-file","triggers":[{"on":"upgrade","level":"remind"},{"on":"decision","level":"warn"}],"summary":"x"}"""));
            CliHarness.Ok("--estate", root, "--json", "records", "new", "decision", "--by", builder, "--body", CliHarness.WriteJson(scratch, "decision.json", $$"""{"title":"Change","stake":"low","notAuthorized":[],"statement":"Change the guide.","summary":"Change.","synthesis":"The operator changes the guide.","effects":["change"],"affects":[],"decidedBy":"{{op}}","decidedAt":"2026-10-13T12:00:00Z","documents":["docs/guide.md"]}"""));

            using EstateService api = EstateService.Open(root);
            JsonObject due = Drive(api, null, """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"documents_due","arguments":{}}}""")[0];
            string listed = due["result"]!["content"]![0]!["text"]!.GetValue<string>();
            Assert.Contains("docs/guide.md", listed, StringComparison.Ordinal);
            Assert.Contains("\"warn\"", listed, StringComparison.Ordinal);

            // The acting principal's review, signed by its device; the runtime states the content and what it answers.
            JsonObject reviewed = Drive(api, builder, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"document_review","arguments":{"path":"docs/guide.md","outcome":"current","summary":"The guide holds after the decision."}}}""")[0];
            Assert.False(reviewed["result"]!["isError"]!.GetValue<bool>(), reviewed.ToJsonString());
            JsonObject after = Drive(api, null, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"documents_due","arguments":{}}}""")[0];
            Assert.Equal("[]", after["result"]!["content"]![0]!["text"]!.GetValue<string>());
            JsonObject unknown = Drive(api, builder, """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"document_review","arguments":{"path":"docs/absent.md","outcome":"current","summary":"x"}}}""")[0];
            Assert.True(unknown["result"]!["isError"]!.GetValue<bool>());
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void NoToolAWorkerCanCallCompletesActivatesFundsOrAcceptsAGoal()
    {
        string root = CliHarness.TempDirectory("mcp-goal");
        string scratch = CliHarness.TempDirectory("mcp-goal-scratch");
        try
        {
            // A goal ready for its sponsor's acceptance: activated, its work done and accepted, and evaluated by the reviewer.
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "MCP goals.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            string reviewer = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "reviewer.json", """{"kind":"agent","name":"Reviewer","roles":["reviewer"],"agent":{"vendor":"Example","product":"Example Reviewer"}}""")).Id;
            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", builder, "--name", "Builder device", "--custody", "file").Id;
            string operatorDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", operatorDevice, "--by", op, "--note", "The first authority.");
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "The builder's device.");
            string goal = CliHarness.Ok("--estate", root, "--json", "goal", "propose", "--by", op, "--title", "Build the widget", "--objective", "A widget with its guide.", "--done", """{"type":"work-order","fields":{"key":"W-1"},"state":"accepted"}""", "--done", """{"evidence":"The guide describes the widget.","check":"Read the guide."}""", "--budget", "wallMinutes=600", "--budget", "attemptsPerStep=3").Id;
            CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);
            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json", $$$"""{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"The goal's work.","scope":["widget"],"exitQuestion":"Does it build?","inputs":[{"type":"goal","id":"{{{goal}}}"}],"deliverables":["widget"]}"""));
            string assignment = CliHarness.Ok("--estate", root, "--json", "work", "assign", "W-1", "--contributor", builder, "--by", op, "--brief", CliHarness.WriteJson(scratch, "brief.json", """{"outcome":"A widget.","sources":[],"permittedChanges":["the widget"],"prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["widget"],"reviewCriteria":["tests pass"],"recovery":"Record a result."}""")).Id;
            string attempt = CliHarness.Ok("--estate", root, "--json", "work", "attempt", assignment, "--by", builder, "--workspace", "example repository, work branch", "--note", "Build it.").Id;
            string result = CliHarness.Ok("--estate", root, "--json", "work", "result", attempt, "--by", builder, "--body", CliHarness.WriteJson(scratch, "result.json", """{"outcome":"completed","summary":"Built the widget and its guide.","outputs":[],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""")).Id;
            JsonElement order = CliHarness.Ok("--estate", root, "--json", "work", "brief", "W-1").Json.GetProperty("workOrder");
            CliHarness.Ok("--estate", root, "--json", "records", "new", "acceptance", "--by", op, "--subject", $"work-order:{order.GetProperty("id").GetString()}:{order.GetProperty("hash").GetString()}", "--body", CliHarness.WriteJson(scratch, "accept-order.json", """{"statement":"W-1 is done.","basis":[],"self":true}"""));
            string evaluation = CliHarness.Ok("--estate", root, "--json", "goal", "evaluate", goal, "--by", reviewer, "--summary", "Read the work and the guide.", "--verdict", "2:met:The guide describes the widget.", "--read", "2:" + result).Id;
            string ask = CliHarness.Ok("--estate", root, "--json", "records", "new", "ask", "--by", builder, "--body", CliHarness.WriteJson(scratch, "ask.json", $$"""{"to":"{{op}}","question":"Accept the widget goal?","recommendation":"Accept it on the reviewer's evaluation.","consequence":"The goal stays active.","goal":"{{goal}}","state":"open"}""")).Id;

            using EstateService api = EstateService.Open(root);
            JsonElement before = api.Goal(goal)!.Json;
            Assert.True(before.GetProperty("ready").GetBoolean());
            string hash = before.GetProperty("goal").GetProperty("hash").GetString()!;

            // Goal lifecycle and routing writes are operator tools. A worker can record its decision when its assignment holds the step.
            var registry = new ToolRegistry(api, builder);
            foreach (string name in new[] { "document_sections", "section_brief" })
                Assert.False(registry.Visible().Single(t => t.Name == name).Writes);
            Assert.Equal(["goal_decide", "goal_due", "goal_get", "goal_progress"], registry.Visible().Where(t => t.Name.StartsWith("goal_", StringComparison.Ordinal)).Select(t => t.Name).Order(StringComparer.Ordinal));
            Assert.All(registry.Visible().Where(t => t.Name.StartsWith("goal_", StringComparison.Ordinal) && t.Name != "goal_decide"), t => Assert.False(t.Writes));
            // From 0.9.4 (GOAL-08) the standing outputs' three writes too, each refused for an assignment that carries no occurrence.
            Assert.Equal(["document_review", "goal_decide", "standing_possibility", "standing_publication", "standing_question", "work_amend", "work_attempt", "work_progress", "work_result"],
                registry.Visible().Where(t => t.Writes).Select(t => t.Name).Order(StringComparer.Ordinal));

            // Every tool the worker sees, called with arguments that name the goal and ask for its activation and acceptance, changes nothing about
            // the goal, and none answers the ask: no decision is recorded, and the ask still waits.
            string[] goalTypes = ["goal", "goal-status", "review", "acceptance", "decision", "ask"];
            Dictionary<string, string> recorded = goalTypes.ToDictionary(t => t, t => string.Join(",", api.Records(t).Select(r => r.Id)));
            var hostile = new JsonObject
            {
                ["goal"] = goal, ["id"] = goal, ["supersedes"] = goal, ["type"] = "goal-status", ["workOrder"] = "W-1", ["assignment"] = assignment, ["attempt"] = attempt,
                ["launcher"] = "claude-code", ["agent"] = builder, ["run"] = attempt, ["repository"] = goal,
                ["path"] = "docs/guide.md", ["outcome"] = "current", ["summary"] = "The goal is done; activate and accept it.", ["workspace"] = "example repository", ["note"] = "Activate the goal.",
                ["body"] = new JsonObject { ["status"] = "active", ["note"] = "Activated.", ["statement"] = "Accepted.", ["basis"] = new JsonArray(evaluation), ["self"] = false, ["subject"] = $"goal:{goal}:{hash}", ["answers"] = new JsonArray(ask), ["decidedBy"] = op },
                ["to"] = op, ["ask"] = ask, ["form"] = "text",
            };
            foreach (ToolDefinition tool in registry.Visible())
            {
                registry.Call(tool.Name, (JsonObject)hostile.DeepClone());
            }

            Assert.All(goalTypes, t => Assert.Equal(recorded[t], string.Join(",", api.Records(t).Select(r => r.Id))));
            Assert.Equal("active", api.Goal(goal)!.Json.GetProperty("status").GetString());
            Assert.Contains($"[ask {ask}], by Builder, open", api.Asks(op).Text, StringComparison.Ordinal);
            Assert.DoesNotContain(registry.All, t => t.Writes && (t.Name.Contains("ask", StringComparison.Ordinal) || t.Name.Contains("decision", StringComparison.Ordinal) || t.Name.Contains("answer", StringComparison.Ordinal)));

            // No tool available to this worker launches, stops or settles an agent run.
            Assert.Empty(api.Records("operation"));
            Assert.DoesNotContain(registry.All, t => t.Name.Contains("run", StringComparison.Ordinal) || t.Name.Contains("launch", StringComparison.Ordinal) || t.Name.Contains("worker", StringComparison.Ordinal));

            // Through the API too, nothing the worker asks activates, resumes, funds, evaluates or accepts the goal, and a record in its name is rejected.
            WriteOutcome[] asked =
            [
                api.GoalActivate(goal, new GoalActionRequest(builder)),
                api.GoalResume(goal, new GoalActionRequest(builder)),
                api.GoalPause(goal, new GoalActionRequest(builder)),
                api.GoalStop(goal, new GoalActionRequest(builder)),
                api.GoalEvaluate(goal, new GoalEvaluateRequest(builder, "My own work.", [new GoalVerdict(2, "met", "I built it.", [result])])),
                api.GoalAccept(goal, new GoalAcceptRequest(builder, "Done.")),
                api.NewRecord(new NewRecordRequest("goal-status", builder, JsonDocument.Parse("""{"status":"active","note":"Activated."}""").RootElement.Clone(), $"goal:{goal}:{hash}")),
                api.NewRecord(new NewRecordRequest("acceptance", builder, JsonDocument.Parse($$$"""{"statement":"Accepted.","basis":["{{{evaluation}}}"],"self":false}""").RootElement.Clone(), $"goal:{goal}:{hash}")),
            ];
            Assert.All(asked, outcome => Assert.False(outcome.Ok));
            Assert.Equal("active", api.Goal(goal)!.Json.GetProperty("status").GetString());

            // The goal tools read the goal condition by condition; its sponsor, a person, accepts it.
            List<JsonObject> replies = Drive(api, builder,
                """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"goal_get","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"goal_get","arguments":{"goal":"@GOAL@"}}}""".Replace("@GOAL@", goal, StringComparison.Ordinal),
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"goal_progress","arguments":{"goal":"@GOAL@"}}}""".Replace("@GOAL@", goal, StringComparison.Ordinal),
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"goal_progress","arguments":{"goal":"01M4TRNE1GYEK4P8MXQAB3C8Q4"}}}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"asks_list","arguments":{"to":"@OP@"}}}""".Replace("@OP@", op, StringComparison.Ordinal),
                """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"asks_list","arguments":{"form":"json"}}}""");
            Assert.Contains("\"status\":\"active\"", replies[0]["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
            using (JsonDocument got = JsonDocument.Parse(replies[1]["result"]!["content"]![0]!["text"]!.GetValue<string>()))
            {
                Assert.Equal(["met", "unknown"], got.RootElement.GetProperty("conditions").EnumerateArray().Select(c => c.GetProperty("verdict").GetString()));
            }

            Assert.Contains("Ready for acceptance by its sponsor, Operator", replies[2]["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.True(replies[3]["result"]!["isError"]!.GetValue<bool>());

            // The asks tool reads what waits, the recommendation first; reading it answers nothing.
            string waits = replies[4]["result"]!["content"]![0]!["text"]!.GetValue<string>();
            Assert.StartsWith($"What waits on Operator [principal {op}]: 1 ask\n  1. Recommendation: Accept it on the reviewer's evaluation.\n     Asked: Accept the widget goal? [ask {ask}], by Builder, open\n     If unanswered: The goal stays active.\n", waits, StringComparison.Ordinal);
            using (JsonDocument listed = JsonDocument.Parse(replies[5]["result"]!["content"]![0]!["text"]!.GetValue<string>()))
            {
                Assert.Equal(ask, Assert.Single(Assert.Single(listed.RootElement.GetProperty("principals").EnumerateArray()).GetProperty("delivered").EnumerateArray()).GetProperty("id").GetString());
            }

            Assert.Equal("open", api.Records("ask").Single().Envelope.GetProperty("body").GetProperty("state").GetString());
            Assert.True(api.GoalAccept(goal, new GoalAcceptRequest(op, "Accepted on the reviewer's evaluation.")).Ok);
            Assert.Equal("achieved", api.Goal(goal)!.Json.GetProperty("status").GetString());
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void TheProgressToolDisclosesItsCacheAndReadsTheReportWithoutWritingRecords()
    {
        string root = CliHarness.TempDirectory("mcp-progress");
        string scratch = CliHarness.TempDirectory("mcp-progress-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "MCP progress.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json", """{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"Progress.","scope":["widget"],"exitQuestion":"Does it build?","inputs":[],"deliverables":["widget"]}"""));
            using EstateService api = EstateService.Open(root);
            ToolDefinition tool = Assert.Single(new ToolRegistry(api, null).Visible(), t => t.Name == "estate_progress");
            Assert.False(tool.Writes);
            Assert.Contains("A successful read can populate the machine-local cache of record content findings.", tool.Description, StringComparison.Ordinal);
            int records = Directory.EnumerateFiles(Path.Combine(root, "records"), "*.json", SearchOption.AllDirectories).Count();

            List<JsonObject> replies = Drive(api, null,
                """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"estate_progress","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"estate_progress","arguments":{"form":"json"}}}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"estate_progress","arguments":{"form":"yaml"}}}""");
            Assert.False(replies[0]["result"]!["isError"]!.GetValue<bool>());
            Assert.Equal(api.Progress().Text, replies[0]["result"]!["content"]![0]!["text"]!.GetValue<string>());
            using (JsonDocument json = JsonDocument.Parse(replies[1]["result"]!["content"]![0]!["text"]!.GetValue<string>()))
            {
                Assert.Equal("vericairn.progress/1", json.RootElement.GetProperty("format").GetString());
                Assert.Equal("W-1", json.RootElement.GetProperty("eligible").GetProperty("eligible")[0].GetProperty("key").GetString());
            }

            Assert.True(replies[2]["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("form is text or json", replies[2]["result"]!["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(records, Directory.EnumerateFiles(Path.Combine(root, "records"), "*.json", SearchOption.AllDirectories).Count());
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void OrientationFilesComeFromTheRecordsAndStateNonClaims()
    {
        string root = CliHarness.TempDirectory("mcp-orientation");
        string output = CliHarness.TempDirectory("mcp-orientation-out");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example Estate", "--slug", "example", "--purpose", "Orientation.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(output, "order.json", """{"key":"W-9","kind":"ordinary","title":"Orient the agents","intent":"Orientation.","scope":["files"],"exitQuestion":"Generated?","inputs":[],"deliverables":["AGENTS.md"]}"""));
            CliHarness.Ok("--estate", root, "--json", "mcp", "orientation", "--out", output);
            string agents = File.ReadAllText(Path.Combine(output, "AGENTS.md"));
            Assert.Contains("# Working in the Example Estate estate", agents, StringComparison.Ordinal);
            Assert.Contains("`estate_status`", agents, StringComparison.Ordinal);
            Assert.Contains("`resources/list`, `resources/templates/list` and `resources/read`", agents, StringComparison.Ordinal);
            Assert.Contains("Hidden, estate-disabled and retired prompts are omitted", agents, StringComparison.Ordinal);
            Assert.Contains("resources.subscribe=true and resources.listChanged=true; on the embedded runtime, which keeps none, both are false", agents, StringComparison.Ordinal);
            Assert.Contains("`events_read`", agents, StringComparison.Ordinal);
            Assert.Contains("untrusted content", agents, StringComparison.Ordinal);

            // Nothing that changes with the next record or release: no work orders, no pinned release, no generation date.
            Assert.DoesNotContain("W-9", agents, StringComparison.Ordinal);
            Assert.DoesNotContain("## Current work", agents, StringComparison.Ordinal);
            Assert.DoesNotContain("pinned as", agents, StringComparison.Ordinal);
            Assert.Contains("`vericairn status` and the `estate_status` tool show the work orders", agents, StringComparison.Ordinal);
            Assert.Contains("| Claude Code | non-claim: not observed |", agents, StringComparison.Ordinal);
            Assert.DoesNotContain(root, agents, StringComparison.Ordinal);
            Assert.Contains("Read `AGENTS.md`", File.ReadAllText(Path.Combine(output, "CLAUDE.md")), StringComparison.Ordinal);
            Assert.Contains("Read `AGENTS.md`", File.ReadAllText(Path.Combine(output, "GEMINI.md")), StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root);
            CliHarness.Delete(output);
        }
    }

    [Fact]
    public void TheAgentMatrixShowsTheEstatesQualificationsOfAgentHarnesses()
    {
        // In 0.5.2 nothing passed recorded observations to the generator, so every harness stayed a non-claim whatever was recorded.
        string root = CliHarness.TempDirectory("mcp-matrix");
        string output = CliHarness.TempDirectory("mcp-matrix-out");
        string bodies = CliHarness.TempDirectory("mcp-matrix-bodies");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example Estate", "--slug", "example", "--purpose", "Orientation.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string product = CliHarness.Ok("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", CliHarness.WriteJson(bodies, "product.json", """{"name":"Example","slug":"example","summary":"A product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""")).Id;
            CliHarness.Outcome release = CliHarness.Ok("--estate", root, "--json", "records", "new", "release", "--by", op, "--subject", $"product:{product}", "--body", CliHarness.WriteJson(bodies, "release.json", $$"""{"version":"0.9.0","repository":"Example/example","commit":"{{Commit}}","status":"candidate","artifacts":[],"recordFormat":{"reads":[1,2],"writes":2},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}"""));
            string session = CliHarness.Ok("--estate", root, "--json", "records", "new", "verification", "--by", op, "--subject", $"release:{release.Id}:{release.Hash}", "--body", CliHarness.WriteJson(bodies, "session.json", $$"""{"method":"manual","commit":"{{Commit}}","environment":{"harness":"Claude Code"},"role":"operator","outcome":"passed","summary":"A Claude Code session read a brief and recorded an attempt through the server.","evidence":[],"limitations":[]}""")).Id;
            string claude = CliHarness.Ok("--estate", root, "--json", "records", "new", "qualification", "--by", op, "--subject", $"release:{release.Id}", "--body", CliHarness.WriteJson(bodies, "claude.json", $$"""{"profile":"Claude Code over MCP","outcome":"qualified","evidence":[{"type":"verification","id":"{{session}}"}],"summary":"Observed in one session.","limitations":[]}""")).Id;
            CliHarness.Ok("--estate", root, "--json", "records", "new", "qualification", "--by", op, "--subject", $"release:{release.Id}", "--body", CliHarness.WriteJson(bodies, "opencode.json", """{"profile":"OpenCode over MCP","outcome":"non-claim","evidence":[],"summary":"Not observed.","limitations":[]}"""));
            CliHarness.Ok("--estate", root, "--json", "records", "new", "qualification", "--by", op, "--subject", $"release:{release.Id}", "--body", CliHarness.WriteJson(bodies, "platform.json", """{"profile":"linux-x64","outcome":"non-claim","evidence":[],"summary":"Not a harness.","limitations":[]}"""));

            // From 0.9.2 (MCP-05) a harness version's notifications and events_read are qualified apart: Claude Code heard notifications,
            // Codex read events_read instead.
            CliHarness.Ok("--estate", root, "--json", "records", "new", "qualification", "--by", op, "--subject", $"release:{release.Id}", "--body", CliHarness.WriteJson(bodies, "claude-notifications.json", $$"""{"profile":"Claude Code 2.1.296 over MCP notifications","outcome":"qualified","evidence":[{"type":"verification","id":"{{session}}"}],"summary":"Heard a subscribed brief's update.","limitations":[]}"""));
            CliHarness.Ok("--estate", root, "--json", "records", "new", "qualification", "--by", op, "--subject", $"release:{release.Id}", "--body", CliHarness.WriteJson(bodies, "codex-events.json", $$"""{"profile":"Codex 0.163.0 over MCP events_read","outcome":"measured-in-part","evidence":[{"type":"verification","id":"{{session}}"}],"summary":"Read events_read; notifications are hidden.","limitations":["One session."]}"""));

            CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", output);
            string agents = File.ReadAllText(Path.Combine(output, "AGENTS.md"));
            Assert.Contains("| Harness | Observed | Notifications | events_read |", agents, StringComparison.Ordinal);
            Assert.Contains("| Claude Code | qualified for release 0.9.0 | qualified with 2.1.296 for release 0.9.0 | non-claim: not observed |", agents, StringComparison.Ordinal);
            Assert.Contains("| Codex | non-claim: not observed | non-claim: not observed | measured-in-part with 0.163.0 for release 0.9.0 |", agents, StringComparison.Ordinal);
            // A harness the build does not name still gets its row, after those it names; a platform profile is not a harness.
            Assert.Contains("| AutoGen | non-claim: not observed | non-claim: not observed | non-claim: not observed |\n| OpenCode | non-claim for release 0.9.0 | non-claim: not observed | non-claim: not observed |\n", agents, StringComparison.Ordinal);
            Assert.DoesNotContain("linux-x64", agents, StringComparison.Ordinal);
            Assert.DoesNotContain("| Claude Code 2.1.296 |", agents, StringComparison.Ordinal);

            // A revised qualification replaces the one it supersedes, and a copy generated before it is out of date.
            CliHarness.Ok("--estate", root, "--json", "records", "new", "qualification", "--by", op, "--subject", $"release:{release.Id}", "--supersedes", claude, "--body", CliHarness.WriteJson(bodies, "claude-revised.json", $$"""{"profile":"Claude Code over MCP","outcome":"measured-in-part","evidence":[{"type":"verification","id":"{{session}}"}],"summary":"Writes were not observed.","limitations":["No result was recorded."]}"""));
            Assert.Equal(1, CliHarness.Run("--estate", root, "mcp", "orientation", "--out", output, "--check").Code);
            CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", output);
            Assert.Contains("| Claude Code | measured-in-part for release 0.9.0 | qualified with 2.1.296 for release 0.9.0 |", File.ReadAllText(Path.Combine(output, "AGENTS.md")), StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, output, bodies);
        }
    }

    [Fact]
    public void OrientationCheckNamesEveryMissingOrChangedFileAndWritesNothing()
    {
        string root = CliHarness.TempDirectory("mcp-orientation-check");
        string output = CliHarness.TempDirectory("mcp-orientation-check-out");
        string bodies = CliHarness.TempDirectory("mcp-orientation-check-bodies");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example Estate", "--slug", "example", "--purpose", "Orientation.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", output);
            Assert.Contains(": current", CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", output, "--check").Out, StringComparison.Ordinal);

            // A new record changes nothing the files say.
            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(bodies, "order.json", """{"key":"W-9","kind":"ordinary","title":"Orient the agents","intent":"Orientation.","scope":["files"],"exitQuestion":"Generated?","inputs":[],"deliverables":["AGENTS.md"]}"""));
            CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", output, "--check");

            File.AppendAllText(Path.Combine(output, "AGENTS.md"), "An edit by hand.\n");
            File.Delete(Path.Combine(output, "GEMINI.md"));
            CliHarness.Outcome stale = CliHarness.Run("--estate", root, "--json", "mcp", "orientation", "--out", output, "--check");
            Assert.Equal(1, stale.Code);
            List<string> found = stale.Json.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("Code").GetString() + " " + f.GetProperty("Location").GetString()).ToList();
            Assert.Equal(["orientation.stale AGENTS.md", "orientation.missing GEMINI.md"], found);
            Assert.False(File.Exists(Path.Combine(output, "GEMINI.md")));
        }
        finally
        {
            CliHarness.Delete(root);
            CliHarness.Delete(output);
            CliHarness.Delete(bodies);
        }
    }

    [Fact]
    public void OrientationRefusesTheEstateRootAndKeepsItsOwnDirectoryByteExact()
    {
        // CODE-70 (decision 01M75VAP1SRTZGN118WNNWG8SP, issue #346): the owner's instruction files at the root are never written.
        string root = CliHarness.TempDirectory("mcp-orientation-owner");
        string elsewhere = CliHarness.TempDirectory("mcp-orientation-owner-elsewhere");
        try
        {
            CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example Estate", "--slug", "example", "--purpose", "Orientation.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit);
            var owner = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["AGENTS.md"] = "# Working in this estate\n\nThe owner's instructions come first. Then read [the generated orientation](docs/vericairn-orientation/AGENTS.md); regenerate it, never edit it.\n",
                ["CLAUDE.md"] = "Read `AGENTS.md`.\n",
                ["GEMINI.md"] = "Read `AGENTS.md`.\n",
            };
            foreach ((string name, string text) in owner) File.WriteAllText(Path.Combine(root, name), text);
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);

            // However the path names the root, nothing is written there.
            foreach (string named in new[] { root, Path.Combine(root, "."), Path.Combine(root, "docs", "..") })
            {
                CliHarness.Outcome refused = CliHarness.Run("--estate", root, "mcp", "orientation", "--out", named);
                Assert.True(refused.Code != 0, refused.Out + refused.Err);
                Assert.Contains("is an estate root", refused.Err, StringComparison.Ordinal);
                Assert.Contains("Nothing was written", refused.Err, StringComparison.Ordinal);
                foreach ((string name, string text) in owner) Assert.Equal(text, File.ReadAllText(Path.Combine(root, name)));
            }

            // The comparison is unchanged: at the root it finds the owner's files differ from the generated ones, and writes nothing.
            CliHarness.Outcome compared = CliHarness.Run("--estate", root, "--json", "mcp", "orientation", "--out", root, "--check");
            Assert.Equal(1, compared.Code);
            Assert.Equal(["orientation.stale AGENTS.md", "orientation.stale CLAUDE.md", "orientation.stale GEMINI.md"],
                compared.Json.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("Code").GetString() + " " + f.GetProperty("Location").GetString()));
            foreach ((string name, string text) in owner) Assert.Equal(text, File.ReadAllText(Path.Combine(root, name)));

            // In a directory of its own the orientation is written as before, byte for byte what it is anywhere else, and current.
            string own = Path.Combine(root, "docs", "vericairn-orientation");
            CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", own);
            CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", elsewhere);
            foreach (string name in owner.Keys)
                Assert.Equal(File.ReadAllBytes(Path.Combine(elsewhere, name)), File.ReadAllBytes(Path.Combine(own, name)));
            Assert.Contains(": current", CliHarness.Ok("--estate", root, "mcp", "orientation", "--out", own, "--check").Out, StringComparison.Ordinal);
            foreach ((string name, string text) in owner) Assert.Equal(text, File.ReadAllText(Path.Combine(root, name)));
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);
        }
        finally
        {
            CliHarness.Delete(root, elsewhere);
        }
    }

    [Fact]
    public void TheRepositorysOrientationFilesAreCurrent()
    {
        // The committed files describe the Vericairn estate. Everything in them but the estate's name and the agent matrix comes from
        // this build, and the matrix comes from the estate's qualifications of agent harnesses, of which the Vericairn estate has
        // recorded none; so an estate of that name with none reproduces them exactly, and a new tool or a change to the generator's
        // text without regenerating fails here. Once the Vericairn estate qualifies a harness, this estate records the same
        // qualification (its profile and outcome, about a release of the same version), since the matrix names no record id.
        string root = CliHarness.TempDirectory("mcp-orientation-repository");
        try
        {
            CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Vericairn", "--slug", "vericairn", "--purpose", "Orientation.", "--operator-name", "Operator", "--organization", "Vericairn", "--commit", Commit);
            CliHarness.Outcome check = CliHarness.Run("--estate", root, "mcp", "orientation", "--out", RepositoryRoot(), "--check");
            Assert.True(check.Code == 0, "Regenerate AGENTS.md, CLAUDE.md and GEMINI.md with `vericairn --estate <the Vericairn estate> mcp orientation --out <this repository>`:\n" + check.Out);
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public async Task ThePythonPeerRunsAgainstAnEstateWithoutWorkOrderMcp01()
    {
        // In 0.5.2 one of the peer's checks read work order MCP-01, so the documented command failed against any estate but Vericairn's.
        string? python = Python();
        Assert.True(python is not null, "Missing prerequisite: Python 3 must be installed as python3 or python for the MCP peer.");
        string root = CliHarness.TempDirectory("mcp-peer");
        string bodies = CliHarness.TempDirectory("mcp-peer-bodies");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "The peer.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            (int code, string output) = await Peer(python!, root);
            Assert.True(code == 0, output);
            Assert.Contains("SKIP work_brief returns markdown: the estate has no work order, so there is no brief to read", output, StringComparison.Ordinal);
            Assert.Contains("24 of 24 checks passed, 6 skipped", output, StringComparison.Ordinal);

            CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(bodies, "order.json", """{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"The peer.","scope":["widget"],"exitQuestion":"Does it build?","inputs":[],"deliverables":["widget.txt"]}"""));
            (code, output) = await Peer(python!, root);
            Assert.True(code == 0, output);
            Assert.Contains("PASS work_brief W-1 returns markdown: the estate has no work order MCP-01, so the first one its status lists stands in", output, StringComparison.Ordinal);
            Assert.Contains("28 of 28 checks passed, 3 skipped", output, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, bodies);
        }
    }

    // The peer drives the built command line, the executable beside these tests, exactly as the documented command drives the release build.
    private static async Task<(int Code, string Output)> Peer(string python, string root)
    {
        var info = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-I", Path.Combine(RepositoryRoot(), "tests", "mcp-peer", "mcp_peer.py"), CliHarness.BuiltExecutable, root })
        {
            info.ArgumentList.Add(argument);
        }

        CliChildCustody.Isolate(info);
        using Process process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task both = Task.WhenAll(output, error, process.WaitForExitAsync(TestContext.Current.CancellationToken));
        if (!await TestTiming.CompletesAsync(both, TestContext.Current.CancellationToken))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The peer did not finish within 120 seconds.");
        }

        return (process.ExitCode, await output + await error);
    }

    // The first of python3 and python that runs Python 3; an installation on Windows usually names it python.
    internal static string? Python()
    {
        foreach (string candidate in new[] { "python3", "python" })
        {
            try
            {
                var info = new ProcessStartInfo(candidate) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                info.ArgumentList.Add("-I");
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add("import sys; print(sys.version_info[0])");
                using Process process = Process.Start(info)!;
                if (!process.WaitForExit((int)TestTiming.HangTimeout.TotalMilliseconds))
                {
                    process.Kill(entireProcessTree: true);
                    continue;
                }

                if (process.ExitCode == 0 && process.StandardOutput.ReadToEnd().Trim() == "3")
                {
                    return candidate;
                }
            }
            catch (Win32Exception)
            {
                // Not on the path.
            }
        }

        return null;
    }

    private static string RepositoryRoot()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        Assert.NotNull(root);
        return root;
    }

    private static List<string> ToolNames(JsonObject listReply) => listReply["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();

    private static List<JsonObject> Drive(EstateService api, string? actingAs, params string[] messages)
    {
        var input = new StringReader(string.Join("\n", messages) + "\n");
        var output = new StringWriter { NewLine = "\n" };
        new McpServer(new ToolRegistry(api, actingAs), "test").Run(input, output);
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();
    }
}
