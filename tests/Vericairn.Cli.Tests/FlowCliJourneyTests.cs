// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

/// <summary>
/// A run of a flow from the command line (the estate's design/flow.md §§ 6, 10 and 12): a flow installed in the estate, a run
/// proposed with its subject, its own configuration and the step it ends at, and moved one goal step per command through people,
/// each step's state shown by goal show from the records alone, until the run is complete and its acceptance remains.
/// </summary>
[Collection("cli")]
public partial class FlowCliJourneyTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void ARunIsProposedConfiguredAndMovedOneStepPerCommand()
    {
        string root = CliHarness.TempDirectory("flow-run");
        string scratch = CliHarness.TempDirectory("flow-run-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runs.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string reviewer = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "reviewer.json", """{"kind":"agent","name":"Reviewer","roles":["reviewer"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            Directory.CreateDirectory(Path.Combine(root, "docs", "templates"));
            File.WriteAllText(Path.Combine(root, "docs", "templates", "example-song-1.0.0.json"), FlowFixture.Song().ToJsonString());
            JsonElement listed = CliHarness.Ok("--estate", root, "--json", "templates", "list").Json;
            Assert.Contains(listed.GetProperty("templates").EnumerateArray(), t => t.GetProperty("pin").GetProperty("id").GetString() == "example/song");
            Assert.Contains("example/song 1.0.0 at sha256:", CliHarness.Ok("--estate", root, "templates", "list").Out, StringComparison.Ordinal);
            Assert.Contains(", a flow", CliHarness.Ok("--estate", root, "templates", "list").Out, StringComparison.Ordinal);
            Refused(root, "A flow is a role process a goal runs", ["docs", "new", "example/song", "docs/song.md", "--version", "1.0.0", "--by", op, "--title", "Song"]);
            CliHarness.Ok("--estate", root, "--json", "records", "new", "roster", "--by", op, "--body", CliHarness.WriteJson(scratch, "roster.json",
                $$$"""{"roles":[{"role":"writer","principals":["{{{op}}}"]},{"role":"reviewer","principals":["{{{reviewer}}}"]},{"role":"listener","principals":["{{{op}}}"]},{"role":"decider","principals":["{{{op}}}"]}]}"""));
            string order = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json",
                """{"key":"SONG-1","kind":"ordinary","title":"Produce the song","intent":"Produce a song and release it.","scope":["path:song/"],"exitQuestion":"Is the song released?","inputs":[],"deliverables":["the song"]}""")).Id;

            // Run options belong to a run; the flow's subject, the goal's own configuration and the step it ends at are checked.
            string[] propose = ["goal", "propose", "--by", op, "--title", "Master the song", "--objective", "Produce the master.", "--done", """{"type":"work-order","fields":{"key":"SONG-1"}}""",
                "--work-order", order, "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=2"];
            Refused(root, "go with --flow", [.. propose, "--until", "master"]);
            Refused(root, "--flow-path configures routed steps and goes with --flow or --standing", [.. propose, "--flow-path", "song/**"]);
            Refused(root, "--subject is name=value with a field of the flow's subject", [.. propose, "--flow", "example/song@1.0.0", "--subject", "carrier=x"]);
            Refused(root, "Step master is required", [.. propose, "--flow", "example/song@1.0.0", "--subject", "recording=" + order, "--subject", "tracks=intro", "--flow-option", "step.master=off"]);
            CliHarness.Outcome refusedPaths = CliHarness.Run(["--estate", root, "--json", .. propose, "--flow", "example/song@1.0.0", "--subject", "recording=" + order,
                "--subject", "tracks=intro", "--flow-path", "docs/**"]);
            Assert.NotEqual(0, refusedPaths.Code);
            Assert.Equal("flow.permitted-paths", refusedPaths.Json.GetProperty("problem").GetProperty("code").GetString());
            string goal = CliHarness.Ok(["--estate", root, "--json", .. propose, "--flow", "example/song@1.0.0", "--subject", "recording=" + order, "--subject", "tracks=intro,outro",
                "--flow-option", "step.shorts=off", "--flow-path", "song/lyrics/**", "--flow-path", "song/master/**", "--until", "master"]).Id;
            JsonElement plan = CliHarness.Ok("--estate", root, "records", "show", goal).Json.GetProperty("body").GetProperty("plan").GetProperty("flow");
            Assert.Equal(["song/lyrics/**", "song/master/**"], Paths(plan, "paths"));
            CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);
            string shown = CliHarness.Ok("--estate", root, "goal", "show", goal).Out;
            Assert.Contains("Flow: example/song 1.0.0", shown, StringComparison.Ordinal);
            Assert.Contains("0 of 3 steps done", shown, StringComparison.Ordinal);
            Assert.Contains("Ends at: master", shown, StringComparison.Ordinal);
            Assert.Contains("Configuration: step.shorts off, from the goal's plan", shown, StringComparison.Ordinal);
            Assert.Contains("shorts[intro]  off", shown, StringComparison.Ordinal);
            JsonElement flow = CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json.GetProperty("flow");
            Assert.Equal(["draft stopped", "review-lyrics blocked", "master blocked", "shorts off", "shorts off", "listen off", "accept off", "publish off"],
                flow.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("key").GetString() + " " + s.GetProperty("state").GetString()));
            Assert.Contains("draft", CliHarness.Ok("--estate", root, "goal", "next", goal).Out, StringComparison.Ordinal);

            // One step per command: draft is the operator's, as the writer; its assignment names the step.
            JsonElement preview = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op, "--check").Json.GetProperty("step");
            Assert.Equal("draft", preview.GetProperty("step").GetString());
            Assert.Equal(["path:song/lyrics/**", "path:song/master/**"], Paths(preview, "permittedChanges").Order(StringComparer.Ordinal));
            Assert.Equal("stopped", CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json.GetProperty("flow").GetProperty("steps")[0].GetProperty("state").GetString());
            string basis = CliHarness.WriteJson(scratch, "step-basis.json", preview.GetProperty("basis").GetRawText());
            JsonElement first = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op, "--basis", basis).Json.GetProperty("step");
            Assert.Equal(("ask", "draft", "person"), (first.GetProperty("outcome").GetString(), first.GetProperty("step").GetString(), first.GetProperty("route").GetString()));
            string drafting = first.GetProperty("assignment").GetProperty("id").GetString()!;
            JsonElement brief = CliHarness.Ok("--estate", root, "records", "show", drafting).Json.GetProperty("body").GetProperty("brief");
            Assert.Equal(Paths(preview, "permittedChanges"), Paths(brief, "permittedChanges"));
            JsonElement lyrics = Carry(root, scratch, op, drafting, "lyrics", "text/markdown", 'a');

            // The review is the reviewer's, an agent other than the writer, which no launcher here starts: goal step says so and records
            // nothing, and the reviewer records its review of the exact lyrics.
            Assert.Equal("next", CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json.GetProperty("flow").GetProperty("steps")[1].GetProperty("state").GetString());
            string held = CliHarness.Ok("--estate", root, "goal", "step", goal, "--by", op).Out;
            Assert.Contains("review-lyrics is next, unavailable: no principal of the reviewer role is available here", held, StringComparison.Ordinal);
            CliHarness.Ok("--estate", root, "--json", "records", "new", "review", "--by", reviewer, "--subject", $"result:{lyrics.GetProperty("id").GetString()}:{lyrics.GetProperty("hash").GetString()}",
                "--body", CliHarness.WriteJson(scratch, "review.json", """{"independence":"independent-agent","outcome":"pass","summary":"Read the lyrics.","findings":[]}"""));

            JsonElement third = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op).Json.GetProperty("step");
            Assert.Equal("master", third.GetProperty("step").GetString());
            Carry(root, scratch, op, third.GetProperty("assignment").GetProperty("id").GetString()!, "master", null, 'b');

            // The run is complete at its until step; nothing more is taken, and its evaluation and acceptance remain the goal's.
            Assert.Contains("the run is complete, and the goal's evaluation and acceptance remain", CliHarness.Ok("--estate", root, "goal", "show", goal).Out, StringComparison.Ordinal);
            Assert.Contains("every step of goal", CliHarness.Ok("--estate", root, "goal", "step", goal, "--by", op).Out, StringComparison.Ordinal);
            CliHarness.Outcome check = CliHarness.Run("--estate", root, "estate", "check");
            Assert.True(check.Code == 0, check.Out);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGoalProposedByAnAgentOrFromARunUsesOrdinalInstances(bool inRun)
    {
        using var estate = new TestEstate(3);
        string root = estate.Root;
        string person = estate.OperatorId;
        string author = inRun ? person : estate.BuilderId;
        string opDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", person, "--name", "Operator device", "--custody", "file").Id;
        CliHarness.Ok("--estate", root, "--json", "devices", "admit", opDevice, "--by", person, "--note", "The first authority.");
        if (!inRun)
        {
            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", author, "--name", "Agent device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", device, "--by", person, "--note", "The agent may propose goals.");
        }

        FlowFixture.Install(estate, FlowFixture.Song());
        string order;
        using (EstateService service = EstateService.Open(root))
        {
            using JsonDocument body = JsonDocument.Parse(
                """{"key":"SONG-1","kind":"ordinary","title":"Produce the song","intent":"Produce the song.","scope":["path:song/"],"exitQuestion":"Is the song ready?","inputs":[],"deliverables":["the song"]}""");
            var written = service.NewRecord(new("work-order", person, body.RootElement));
            Assert.True(written.Ok, written.Problem?.Message);
            order = written.Written!.Id;
        }
        string? previousRun = Environment.GetEnvironmentVariable("VERICAIRN_RUN");
        try
        {
            Environment.SetEnvironmentVariable("VERICAIRN_RUN", inRun ? Vericairn.Records.Identity.Ulid.NewUlid().Value : null);
            string goal = CliHarness.Ok("--estate", root, "--json", "goal", "propose", "--by", author, "--sponsor", person,
                "--title", "Master the song", "--objective", "Produce the master.", "--done", """{"type":"work-order","fields":{"key":"SONG-1"}}""",
                "--work-order", order, "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=2", "--flow", "example/song@1.0.0",
                "--subject", "recording=" + order, "--subject", "tracks=agent-chosen-name,outro", "--flow-path", "song/**").Id;

            JsonElement subject = estate.Load().ById[goal].Body.GetProperty("plan").GetProperty("flow").GetProperty("subject");
            Assert.Equal(["item-1", "item-2"], Paths(subject, "tracks"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("VERICAIRN_RUN", previousRun);
        }
    }

    private static string[] Paths(JsonElement element, string property) => [.. element.GetProperty(property).EnumerateArray().Select(path => path.GetString()!)];

    [Fact]
    public void McpCanProposeActivateAndPreviewAFlowRunForTheOperator()
    {
        string root = CliHarness.TempDirectory("mcp-flow-run");
        string scratch = CliHarness.TempDirectory("mcp-flow-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Run a flow.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "The first authority.");
            Directory.CreateDirectory(Path.Combine(root, "docs", "templates"));
            File.WriteAllText(Path.Combine(root, "docs", "templates", "example-song-1.0.0.json"), FlowFixture.Song().ToJsonString());
            CliHarness.Ok("--estate", root, "--json", "records", "new", "roster", "--by", op, "--body", CliHarness.WriteJson(scratch, "roster.json",
                $$$"""{"roles":[{"role":"writer","principals":["{{{op}}}"]},{"role":"reviewer","principals":["{{{op}}}"]},{"role":"listener","principals":["{{{op}}}"]},{"role":"decider","principals":["{{{op}}}"]}]}"""));
            string order = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json",
                """{"key":"SONG-1","kind":"ordinary","title":"Produce the song","intent":"Produce a song and release it.","scope":["path:song/","song"],"exitQuestion":"Is the song released?","inputs":[],"deliverables":["the song"]}""")).Id;
            JsonElement pin = Assert.Single(CliHarness.Ok("--estate", root, "--json", "templates", "list").Json.GetProperty("templates").EnumerateArray(),
                template => template.GetProperty("pin").GetProperty("id").GetString() == "example/song").GetProperty("pin");
            JsonObject goalBody = JsonNode.Parse($$$$"""
                {"title":"Draft the song","objective":"Finish its lyrics.","completion":[{"record":{"type":"work-order","fields":{"key":"SONG-1"}}}],
                 "constraints":[],"kind":"finite","sponsor":"{{{{op}}}}","budget":{"wallMinutes":60,"attemptsPerStep":2},"inputs":[],
                 "plan":{"policy":"given","approval":"sponsor-approves","workOrders":["{{{{order}}}}"],"flow":{"pin":{{{{pin.GetRawText()}}}},
                 "subject":{"recording":{"type":"work-order","id":"{{{{order}}}}"},"tracks":["intro"]},"paths":["song/lyrics/**"],"until":"draft"}}}
                """)!.AsObject();

            using EstateService api = EstateService.Open(root);
            var registry = new ToolRegistry(api, op);
            string goal = McpGoalResult(registry.Call("goal_propose", new JsonObject { ["body"] = goalBody })).GetProperty("written").GetProperty("id").GetString()!;
            JsonElement activated = McpGoalResult(registry.Call("goal_activate", new JsonObject { ["goal"] = goal }));
            Assert.True(activated.TryGetProperty("written", out _));

            JsonElement preview = McpGoalResult(registry.Call("goal_step", new JsonObject { ["goal"] = goal, ["check"] = true }));
            Assert.Equal("draft", preview.GetProperty("step").GetString());
            Assert.Equal(["path:song/lyrics/**"], Paths(preview, "permittedChanges"));
            Assert.Empty(api.Records("assignment"));
            JsonElement taken = McpGoalResult(registry.Call("goal_step", new JsonObject { ["goal"] = goal, ["basis"] = JsonNode.Parse(preview.GetProperty("basis").GetRawText()) }));
            Assert.Equal("ask", taken.GetProperty("outcome").GetString());
            Assert.Single(api.Records("assignment"));
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    private static JsonElement McpGoalResult(ToolCallResult result)
    {
        Assert.False(result.IsError, result.Text);
        using JsonDocument document = JsonDocument.Parse(result.Text);
        return document.RootElement.Clone();
    }

    [Fact]
    public void TheSoftwarePacksReleaseFlowRunsFromTheCommandLineWithoutInstallingIt()
    {
        string root = CliHarness.TempDirectory("release-flow-run");
        string scratch = CliHarness.TempDirectory("release-flow-run-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Releases.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string[] flows = CliHarness.Ok("--estate", root, "--json", "templates", "list").Json.GetProperty("templates").EnumerateArray()
                .Select(t => t.GetProperty("pin"))
                .Select(pin => (Id: pin.GetProperty("id").GetString()!, Version: pin.GetProperty("version").GetString()!))
                .Where(pin => pin.Id.StartsWith("vericairn.software/", StringComparison.Ordinal) && pin.Id != "vericairn.software/commit")
                .Select(pin => $"{pin.Id}@{pin.Version}").Order(StringComparer.Ordinal).ToArray();
            Assert.Equal([
                "vericairn.software/bug-hunter@1.0.0", "vericairn.software/release@1.0.0", "vericairn.software/release@1.0.1",
                "vericairn.software/researcher@1.0.0", "vericairn.software/upgrade@1.0.0",
            ], flows);
            string product = CliHarness.Ok("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", CliHarness.WriteJson(scratch, "product.json", ReleaseLineFixture.ProductBody().ToJsonString())).Id;
            string carrier = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "carrier.json",
                """{"key":"REL-1","kind":"ordinary","title":"Release 1.2.0","intent":"Release the product.","scope":["path:docs/","release"],"exitQuestion":"Is 1.2.0 released?","inputs":[],"deliverables":["the release"]}""")).Id;
            string[] propose = ["goal", "propose", "--by", op, "--title", "Release 1.2.0", "--objective", "Release the product.", "--done", $$"""{"type":"acceptance","subject":"{{carrier}}"}""",
                "--work-order", carrier, "--budget", "wallMinutes=600", "--budget", "attemptsPerStep=2", "--flow", "vericairn.software/release@1.0.0",
                "--subject", "carrier=" + carrier, "--subject", "product=" + product, "--subject", "version=1.2.0"];

            // The subject binds every field; configuration never turns off a required or reserved step.
            Refused(root, "'repository' is missing", propose);
            Refused(root, "Step publish is required", [.. propose, "--subject", "repository=Example/example", "--flow-option", "step.publish=off"]);
            string goal = CliHarness.Ok(["--estate", root, "--json", .. propose, "--subject", "repository=Example/example"]).Id;
            CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);

            string shown = CliHarness.Ok("--estate", root, "goal", "show", goal).Out;
            Assert.Contains("Flow: vericairn.software/release 1.0.0", shown, StringComparison.Ordinal);
            JsonElement steps = CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json.GetProperty("flow").GetProperty("steps");
            // No roster names the release manager yet: the first step is a stall its sponsor settles by naming one.
            Assert.Equal(("placed-work", "stopped", "attention"), (steps[0].GetProperty("key").GetString(), steps[0].GetProperty("state").GetString(), steps[0].GetProperty("stop").GetString()));
            Assert.Equal(["upgrade-estate", "withdraw", "delete-draft", "observe-withdrawal"], steps.EnumerateArray().Where(s => s.GetProperty("state").GetString() == "off").Select(s => s.GetProperty("key").GetString()!).ToArray());
            Assert.All(steps.EnumerateArray(), s => Assert.Equal(JsonValueKind.Null, s.GetProperty("command").ValueKind));
            JsonElement docs = Assert.Single(steps.EnumerateArray(), s => s.GetProperty("key").GetString() == "docs-before-freeze");
            Assert.Equal(["prior-version-tokens", "preparation-wording"], docs.GetProperty("traps").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray());
            CliHarness.Outcome check = CliHarness.Run("--estate", root, "estate", "check");
            Assert.True(check.Code == 0, check.Out);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void AnExtensionFlowBindsTheSubjectItInheritsThroughGoalPropose()
    {
        string root = CliHarness.TempDirectory("extension-flow-run");
        string scratch = CliHarness.TempDirectory("extension-flow-run-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Releases.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            Directory.CreateDirectory(Path.Combine(root, "docs", "templates"));
            File.Copy(ReleaseFlowFixture.FirstPartyPath, Path.Combine(root, "docs", "templates", "vericairn-first-party-release-1.0.0.json"));
            string product = CliHarness.Ok("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", CliHarness.WriteJson(scratch, "product.json", ReleaseLineFixture.ProductBody().ToJsonString())).Id;
            string carrier = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "carrier.json",
                """{"key":"REL-1","kind":"ordinary","title":"Release 1.2.0","intent":"Release the product.","scope":["path:docs/","release"],"exitQuestion":"Is 1.2.0 released?","inputs":[],"deliverables":["the release"]}""")).Id;
            string[] propose = ["goal", "propose", "--by", op, "--title", "Release 1.2.0", "--objective", "Release the product.", "--done", $$"""{"type":"acceptance","subject":"{{carrier}}"}""",
                "--work-order", carrier, "--budget", "wallMinutes=600", "--budget", "attemptsPerStep=2",
                "--subject", "carrier=" + carrier, "--subject", "product=" + product, "--subject", "version=1.2.0", "--subject", "repository=Example/example"];

            // The extension declares no subject of its own: it binds every field of the base's, and a field neither declares is refused.
            Refused(root, "--subject is name=value with a field of the flow's subject (carrier, product, version, repository): 'channel=beta'",
                [.. propose, "--flow", "vericairn.first-party/release@1.0.0", "--subject", "channel=beta"]);
            string extension = CliHarness.Ok(["--estate", root, "--json", .. propose, "--flow", "vericairn.first-party/release@1.0.0"]).Id;

            // The base binds as it did, to the same subject.
            string baseRun = CliHarness.Ok(["--estate", root, "--json", .. propose, "--flow", "vericairn.software/release@1.0.0"]).Id;
            JsonElement extensionRun = CliHarness.Ok("--estate", root, "records", "show", extension).Json.GetProperty("body").GetProperty("plan").GetProperty("flow");
            JsonElement baseFlow = CliHarness.Ok("--estate", root, "records", "show", baseRun).Json.GetProperty("body").GetProperty("plan").GetProperty("flow");
            Assert.Equal("vericairn.first-party/release", extensionRun.GetProperty("pin").GetProperty("id").GetString());
            Assert.Equal("vericairn.software/release", baseFlow.GetProperty("pin").GetProperty("id").GetString());
            JsonElement subject = extensionRun.GetProperty("subject");
            Assert.Equal(["carrier", "product", "repository", "version"], subject.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(("work-order", carrier), (subject.GetProperty("carrier").GetProperty("type").GetString(), subject.GetProperty("carrier").GetProperty("id").GetString()));
            Assert.Equal(("product", product), (subject.GetProperty("product").GetProperty("type").GetString(), subject.GetProperty("product").GetProperty("id").GetString()));
            Assert.Equal(("1.2.0", "Example/example"), (subject.GetProperty("version").GetString(), subject.GetProperty("repository").GetString()));
            Assert.Equal(baseFlow.GetProperty("subject").GetRawText(), subject.GetRawText());

            // Validation and the goal view read the same resolved subject: the run is valid and shows the extension's chain.
            CliHarness.Ok("--estate", root, "--json", "goal", "activate", extension, "--by", op);
            JsonElement shown = CliHarness.Ok("--estate", root, "--json", "goal", "show", extension).Json.GetProperty("flow");
            Assert.Equal(["vericairn.software/release", "vericairn.first-party/release"], shown.GetProperty("chain").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray());
            Assert.Contains(shown.GetProperty("steps").EnumerateArray(), s => s.GetProperty("key").GetString() == "nuget");
            CliHarness.Outcome check = CliHarness.Run("--estate", root, "estate", "check");
            Assert.True(check.Code == 0, check.Out);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    /// <summary>The person's attempt and completed result on a step's assignment, naming its output by hash; returns the result's receipt.</summary>
    private static JsonElement Carry(string root, string scratch, string by, string assignment, string output, string? media, char hash)
    {
        string attempt = CliHarness.Ok("--estate", root, "--json", "work", "attempt", assignment, "--by", by, "--workspace", "song repository, work branch", "--note", "Carry the step.").Id;
        var named = new JsonObject { ["name"] = output, ["hash"] = "sha256:" + new string(hash, 64) };
        if (media is not null) named["mediaType"] = media;
        var body = new JsonObject
        {
            ["outcome"] = "completed", ["summary"] = "Carried the step.", ["outputs"] = new JsonArray(named), ["evidence"] = new JsonArray(), ["checks"] = new JsonArray(),
            ["limitations"] = new JsonArray(), ["unresolvedEffects"] = new JsonArray(), ["nextStep"] = "Hand it on.",
        };
        return CliHarness.Ok("--estate", root, "--json", "work", "result", attempt, "--by", by, "--body", CliHarness.WriteJson(scratch, output + "-result.json", body.ToJsonString())).Json;
    }

    [Fact]
    public void ARunThatWillNotCompleteIsClosedWithItsReasonsBySponsorAndNeverByAnAgent()
    {
        string root = CliHarness.TempDirectory("flow-close");
        string scratch = CliHarness.TempDirectory("flow-close-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runs.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string agent = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "agent.json", """{"kind":"agent","name":"Writer","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            Directory.CreateDirectory(Path.Combine(root, "docs", "templates"));
            File.WriteAllText(Path.Combine(root, "docs", "templates", "example-song-1.0.0.json"), FlowFixture.Song().ToJsonString());
            CliHarness.Ok("--estate", root, "--json", "records", "new", "roster", "--by", op, "--body", CliHarness.WriteJson(scratch, "roster.json",
                $$$"""{"roles":[{"role":"writer","principals":["{{{op}}}"]},{"role":"reviewer","principals":["{{{op}}}"]},{"role":"listener","principals":["{{{op}}}"]},{"role":"decider","principals":["{{{op}}}"]}]}"""));
            string order = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json",
                """{"key":"SONG-1","kind":"ordinary","title":"Produce the song","intent":"Produce a song and release it.","scope":["path:song/"],"exitQuestion":"Is the song released?","inputs":[],"deliverables":["the song"]}""")).Id;
            string goal = CliHarness.Ok("--estate", root, "--json", "goal", "propose", "--by", op, "--title", "Release the song", "--objective", "Produce and release the song.",
                "--done", """{"type":"work-order","fields":{"key":"SONG-1"}}""", "--work-order", order, "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=2",
                "--flow", "example/song@1.0.0", "--subject", "recording=" + order, "--subject", "tracks=intro").Id;
            CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);

            // A close needs a reason, each step reason is <step>=<reason>, and an agent's close is refused before anything is written.
            Refused(root, "A run is closed with a reason", ["goal", "close", goal, "--by", op]);
            Refused(root, "--step-reason is <step>=<reason>", ["goal", "close", goal, "--by", op, "--step-reason", "publish"]);
            Refused(root, "an agent never closes a run", ["goal", "close", goal, "--by", agent, "--reason", "The writer would close it."]);

            // The sponsor closes it with one reason for the publication and one for the rest; nothing reads done by the closing.
            CliHarness.Ok("--estate", root, "--json", "goal", "close", goal, "--by", op, "--reason", "The song is shelved.", "--step-reason", "publish=No release this year.");
            string shown = CliHarness.Ok("--estate", root, "goal", "show", goal).Out;
            Assert.Contains("Status: closed", shown, StringComparison.Ordinal);
            Assert.Contains("unsettled steps, never done", shown, StringComparison.Ordinal);
            Assert.Contains("publish  unsettled", shown, StringComparison.Ordinal);
            Assert.Contains("before this step was done: No release this year.", shown, StringComparison.Ordinal);
            JsonElement flow = CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json.GetProperty("flow");
            Assert.All(flow.GetProperty("steps").EnumerateArray(), s => Assert.Equal("unsettled", s.GetProperty("state").GetString()));
            Assert.Contains("unsettled: draft (The song is shelved.)", CliHarness.Ok("--estate", root, "status").Out, StringComparison.Ordinal);

            // Closing is not stopping: the run is never resumed, and stopping it still abandons the goal.
            Refused(root, "run was closed", ["goal", "resume", goal, "--by", op]);
            CliHarness.Ok("--estate", root, "--json", "goal", "stop", goal, "--by", op);
            Assert.Contains("Status: abandoned", CliHarness.Ok("--estate", root, "goal", "show", goal).Out, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void APersonDecidesARunsDecisionStepWithGoalDecideAndGoalStepTakesThePath()
    {
        string root = CliHarness.TempDirectory("flow-decide");
        string scratch = CliHarness.TempDirectory("flow-decide-scratch");
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runs.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string agent = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "agent.json", """{"kind":"agent","name":"Writer","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
            Directory.CreateDirectory(Path.Combine(root, "docs", "templates"));
            JsonObject flow = FlowFixture.Gate();
            JsonObject release = flow["steps"]![2]!.AsObject();
            release["kind"] = "work";
            release.Remove("done");
            release["outputs"] = new JsonArray(FlowFixture.FileItem("notes"));
            File.WriteAllText(Path.Combine(root, "docs", "templates", "example-gate-1.0.0.json"), flow.ToJsonString());
            CliHarness.Ok("--estate", root, "--json", "records", "new", "roster", "--by", op, "--body", CliHarness.WriteJson(scratch, "roster.json",
                $$$"""{"roles":[{"role":"writer","principals":["{{{op}}}"]},{"role":"approver","principals":["{{{op}}}"]}]}"""));
            string order = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json",
                """{"key":"SONG-1","kind":"ordinary","title":"Produce the song","intent":"Produce a song and decide its release.","scope":["path:song/"],"exitQuestion":"Is the song decided?","inputs":[],"deliverables":["the song"]}""")).Id;
            string goal = CliHarness.Ok("--estate", root, "--json", "goal", "propose", "--by", op, "--title", "Decide the song", "--objective", "Draft the song and decide its release.",
                "--done", """{"type":"work-order","fields":{"key":"SONG-1"}}""", "--work-order", order, "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=2",
                "--flow", "example/gate@1.0.0", "--subject", "recording=" + order).Id;
            CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);
            string drafting = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op).Json.GetProperty("step").GetProperty("assignment").GetProperty("id").GetString()!;
            string lyrics = Carry(root, scratch, op, drafting, "lyrics", null, 'a').GetProperty("id").GetString()!;

            // Before goal step gives the decision to the approver, nothing holds it; a decision names a path and its reasons.
            Refused(root, "No assignment holds step gate", ["goal", "decide", goal, "--by", op, "--step", "gate", "--path", "ship", "--reason", "Ready."]);
            JsonElement asked = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op).Json.GetProperty("step");
            Assert.Equal(("ask", "gate", "person"), (asked.GetProperty("outcome").GetString(), asked.GetProperty("step").GetString(), asked.GetProperty("route").GetString()));
            Refused(root, "'elsewhere' is not a path of step gate", ["goal", "decide", goal, "--by", op, "--step", "gate", "--path", "elsewhere", "--reason", "Somewhere."]);
            Refused(root, "takes one path", ["goal", "decide", goal, "--by", op, "--step", "gate", "--path", "ship", "--path", "drop", "--reason", "Both."]);
            Refused(root, "does not hold it", ["goal", "decide", goal, "--by", agent, "--step", "gate", "--path", "ship", "--reason", "The agent's choice."]);

            // The approver decides: the decision is the result of the assignment, with its reasons and evidence by hash.
            string decided = CliHarness.Ok("--estate", root, "--json", "goal", "decide", goal, "--by", op, "--step", "gate", "--path", "ship", "--reason", "The lyrics are ready.", "--evidence", "result:" + lyrics).Id;
            JsonElement record = CliHarness.Ok("--estate", root, "--json", "records", "show", decided).Json;
            Assert.Equal("ship", record.GetProperty("body").GetProperty("decision").GetProperty("paths")[0].GetString());
            Assert.Equal(lyrics, record.GetProperty("body").GetProperty("decision").GetProperty("evidence")[0].GetProperty("id").GetString());
            string shown = CliHarness.Ok("--estate", root, "goal", "show", goal).Out;
            Assert.Contains("decision: taken, decided by role in this run; path ship by Operator, a person", shown, StringComparison.Ordinal);
            Assert.Contains("Decision: gate taken", CliHarness.Ok("--estate", root, "status").Out, StringComparison.Ordinal);
            Refused(root, "is not waiting on its decider", ["goal", "decide", goal, "--by", op, "--step", "gate", "--path", "drop", "--reason", "Changed my mind."]);

            // goal step takes the path chosen: release is next, and is assigned and asked as any step is.
            JsonElement next = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op).Json.GetProperty("step");
            Assert.Equal(("ask", "release"), (next.GetProperty("outcome").GetString(), next.GetProperty("step").GetString()));
            CliHarness.Outcome check = CliHarness.Run("--estate", root, "estate", "check");
            Assert.True(check.Code == 0, check.Out);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    [Fact]
    public void AnAgentDecidesThroughMcpAndGoalStepRecordsARulesDecision()
    {
        // Review finding 12: an agent limited to MCP decides with goal_decide; and finding 5: goal step records a rule's decision.
        string root = CliHarness.TempDirectory("flow-decide-mcp");
        string scratch = CliHarness.TempDirectory("flow-decide-mcp-scratch");
        try
        {
            (string op, string agent, string goal, string order) = GateRun(root, scratch, approverIsAgent: true, rule: false);
            string first = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", first, "--by", op, "--note", "The first authority.");
            string device = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", agent, "--name", "Writer device", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "The writer's device.");
            string orderHash = CliHarness.Ok("--estate", root, "--json", "records", "show", order).Json.GetProperty("hash").GetString()!;
            string assignment = CliHarness.Ok("--estate", root, "--json", "records", "new", "assignment", "--by", op, "--subject", $"work-order:{order}:{orderHash}", "--body", CliHarness.WriteJson(scratch, "gate.json",
                $$$"""{"contributor":"{{{agent}}}","step":{"key":"gate"},"brief":{"outcome":"Decide the gate.","sources":[],"permittedChanges":["path:song/"],"prohibitedEffects":["publication"],"workspace":["song repository"],"limits":[],"expectedOutputs":["the decision"],"reviewCriteria":["a path"],"recovery":"Decide again."}}""")).Id;
            using (Vericairn.Runtime.Service.EstateService api = Vericairn.Runtime.Service.EstateService.Open(root))
            {
                var registry = new Vericairn.Mcp.ToolRegistry(api, agent);
                Vericairn.Mcp.ToolCallResult refused = registry.Call("goal_decide", new JsonObject { ["goal"] = goal, ["step"] = "gate", ["paths"] = new JsonArray("elsewhere"), ["reasons"] = "Somewhere." });
                Assert.True(refused.IsError, refused.Text);
                Assert.Contains("is not a path of step gate", refused.Text, StringComparison.Ordinal);
                Vericairn.Mcp.ToolCallResult decided = registry.Call("goal_decide", new JsonObject { ["goal"] = goal, ["step"] = "gate", ["paths"] = new JsonArray("ship"), ["reasons"] = "The lyrics are ready." });
                Assert.False(decided.IsError, decided.Text);
            }

            JsonElement gate = CliHarness.Ok("--estate", root, "--json", "goal", "show", goal).Json.GetProperty("flow").GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "gate");
            Assert.Equal(("done", "agent", agent), (gate.GetProperty("state").GetString(), gate.GetProperty("decision").GetProperty("decidedBy").GetString(), gate.GetProperty("decision").GetProperty("by").GetString()));
            Assert.Equal(assignment, CliHarness.Ok("--estate", root, "--json", "records", "show", gate.GetProperty("decision").GetProperty("record").GetProperty("id").GetString()!).Json.GetProperty("subject").GetProperty("id").GetString() is string attempt
                ? CliHarness.Ok("--estate", root, "--json", "records", "show", attempt).Json.GetProperty("subject").GetProperty("id").GetString() : null);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }

        root = CliHarness.TempDirectory("flow-decide-rule");
        scratch = CliHarness.TempDirectory("flow-decide-rule-scratch");
        try
        {
            (string op, _, string goal, _) = GateRun(root, scratch, approverIsAgent: false, rule: true);
            JsonElement ruled = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op).Json.GetProperty("step");
            Assert.Equal(("decided", "gate", "rule"), (ruled.GetProperty("outcome").GetString(), ruled.GetProperty("step").GetString(), ruled.GetProperty("route").GetString()));
            string observation = ruled.GetProperty("decision").GetProperty("id").GetString()!;
            JsonElement recorded = CliHarness.Ok("--estate", root, "--json", "records", "show", observation).Json.GetProperty("body");
            Assert.Equal(("flow-decision", "drop", "default"), (recorded.GetProperty("kind").GetString(), recorded.GetProperty("facts").GetProperty("paths")[0].GetString(), recorded.GetProperty("facts").GetProperty("rule").GetString()));
            Assert.Contains("decision: taken, decided by rule in this run; path drop by its rule's default", CliHarness.Ok("--estate", root, "goal", "show", goal).Out, StringComparison.Ordinal);
            Assert.Contains("every step of goal", CliHarness.Ok("--estate", root, "goal", "step", goal, "--by", op).Out, StringComparison.Ordinal);
            CliHarness.Outcome check = CliHarness.Run("--estate", root, "estate", "check");
            Assert.True(check.Code == 0, check.Out);
        }
        finally
        {
            CliHarness.Delete(root, scratch);
        }
    }

    /// <summary>
    /// A run of the gate flow from the command line, its draft carried by the operator: the gate decided by the approver, the operator or
    /// the writer agent, or by its rule (approved ships, else drop); release a work step. Returns the operator, the agent, the goal and the work order.
    /// </summary>
    private static (string Op, string Agent, string Goal, string Order) GateRun(string root, string scratch, bool approverIsAgent, bool rule)
    {
        string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Runs.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
        string agent = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "agent.json", """{"kind":"agent","name":"Writer","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;
        Directory.CreateDirectory(Path.Combine(root, "docs", "templates"));
        JsonObject flow = FlowFixture.Gate();
        JsonObject release = flow["steps"]![2]!.AsObject();
        release["kind"] = "work";
        release.Remove("done");
        release["outputs"] = new JsonArray(FlowFixture.FileItem("notes"));
        if (rule)
        {
            JsonObject transition = flow["steps"]![1]!["transition"]!.AsObject();
            transition["decider"] = "rule";
            transition["rules"] = new JsonArray(new JsonObject { ["path"] = "ship", ["when"] = new JsonArray(FlowFixture.Marker("APPROVED")) });
            transition["default"] = "drop";
        }

        File.WriteAllText(Path.Combine(root, "docs", "templates", "example-gate-1.0.0.json"), flow.ToJsonString());
        CliHarness.Ok("--estate", root, "--json", "records", "new", "roster", "--by", op, "--body", CliHarness.WriteJson(scratch, "roster.json",
            $$$"""{"roles":[{"role":"writer","principals":["{{{op}}}"]},{"role":"approver","principals":["{{{(approverIsAgent ? agent : op)}}}"]}]}"""));
        string order = CliHarness.Ok("--estate", root, "--json", "records", "new", "work-order", "--by", op, "--body", CliHarness.WriteJson(scratch, "order.json",
            """{"key":"SONG-1","kind":"ordinary","title":"Produce the song","intent":"Produce a song and decide its release.","scope":["path:song/"],"exitQuestion":"Is the song decided?","inputs":[],"deliverables":["the song"]}""")).Id;
        string goal = CliHarness.Ok("--estate", root, "--json", "goal", "propose", "--by", op, "--title", "Decide the song", "--objective", "Draft the song and decide its release.",
            "--done", """{"type":"work-order","fields":{"key":"SONG-1"}}""", "--work-order", order, "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=2",
            "--flow", "example/gate@1.0.0", "--subject", "recording=" + order).Id;
        CliHarness.Ok("--estate", root, "--json", "goal", "activate", goal, "--by", op);
        string drafting = CliHarness.Ok("--estate", root, "--json", "goal", "step", goal, "--by", op).Json.GetProperty("step").GetProperty("assignment").GetProperty("id").GetString()!;
        Carry(root, scratch, op, drafting, "lyrics", null, 'a');
        return (op, agent, goal, order);
    }

    private static void Refused(string root, string because, string[] args)
    {
        CliHarness.Outcome outcome = CliHarness.Run(["--estate", root, .. args]);
        Assert.True(outcome.Code != 0, $"vericairn {string.Join(' ', args)} exited {outcome.Code}, not refused\n{outcome.Out}\n{outcome.Err}");
        Assert.Contains(because, outcome.Err + outcome.Out, StringComparison.Ordinal);
    }
}
