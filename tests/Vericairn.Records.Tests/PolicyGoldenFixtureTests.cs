// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public class PolicyGoldenFixtureTests
{
    [Fact]
    public void TheGoldenAndPackageEstatesValidateAndEveryNewRecordAndFieldRoundTripsWithoutLosingBytes()
    {
        string root = FixtureRoot();
        EstateModel model = EstateLoader.Load(root);
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.Equal(3, model.Manifest!.RecordFormat);
        // Keep the signed policy golden bytes intact; later package fields have their own recorded-response fixture.
        using TestEstate packages = PackageRecordsTests.RecordedFixture();
        EstateModel packageModel = packages.Load();
        using PolicyFixture prompts = PromptRecordsTests.RecordedFixture();
        EstateModel promptModel = prompts.Estate.Load();
        Assert.False(promptModel.Findings.HasErrors, string.Join('\n', promptModel.Findings));
        using TestEstate templates = TemplateFixture.RecordedFixture();
        EstateModel templateModel = templates.Load();
        using PolicyFixture reviews = ReleaseReviewRecordTests.RecordedFixture();
        EstateModel reviewModel = reviews.Estate.Load();
        Assert.False(reviewModel.Findings.HasErrors, string.Join('\n', reviewModel.Findings));
        using PolicyFixture requests = OperatorRequestTests.RecordedFixture();
        // From 0.9.4 (OPS-16) a decision of the operator's act answers an ask with its recommendation.
        DecisionActTests.AddAct(requests);
        // A stopped outward effect records its exposure and the request pins the exact intent.
        ExposureStopFixture.Record(requests);
        AddRepositoryPublication(requests);
        EstateModel requestModel = requests.Estate.Load();
        Assert.False(requestModel.Findings.HasErrors, string.Join('\n', requestModel.Findings));
        using var turnover = new HistoryFixture();
        EstateModel turnoverModel = ReaddressedRequestFixture(turnover);
        using PolicyFixture cuts = CutRenderingRecordTests.RecordedFixture();
        EstateModel cutModel = cuts.Estate.Load();
        Assert.False(cutModel.Findings.HasErrors, string.Join('\n', cutModel.Findings));
        using TestEstate firstParty = FirstPartyTemplateTests.RecordedFixture();
        EstateModel firstPartyModel = firstParty.Load();
        using TestEstate revisionHistory = RevisionConversionHistoryTests.RecordedFixture();
        EstateModel revisionModel = revisionHistory.Load();
        Assert.False(revisionModel.Findings.HasErrors, string.Join('\n', revisionModel.Findings));
        using PolicyFixture lines = ProductCadenceTests.RecordedFixture();
        // A work order held from disclosure carries the format-3 disclosure field.
        lines.Add("work-order", new JsonObject
        {
            ["key"] = "FIX-90", ["kind"] = "ordinary", ["title"] = "Held fixture", ["intent"] = "Round trip the disclosure hold.", ["scope"] = new JsonArray("The hold."),
            ["exitQuestion"] = "Does the hold round trip?", ["inputs"] = new JsonArray(), ["deliverables"] = new JsonArray("fixture"), ["disclosure"] = DisclosureHolds.Held,
        });
        // A product reads its repositories' security reports before every release, and the operator triages one revision.
        RecordEnvelope advisories = lines.Add("resource", new JsonObject
        {
            ["kind"] = "repository", ["name"] = "Advisories fixture", ["role"] = "Where reports are filed.",
            ["location"] = new JsonObject { ["github"] = "Example/advisories" }, ["visibility"] = "public",
        });
        lines.Add("verification", new JsonObject
        {
            ["method"] = "command", ["commit"] = new string('a', 40), ["command"] = "dotnet test",
            ["commandArguments"] = new JsonArray("dotnet", "test"), ["environment"] = new JsonObject(),
            ["role"] = "automation", ["outcome"] = "passed", ["summary"] = "Recorded the fixture command.",
            ["evidenceClass"] = "observation", ["observer"] = "automation", ["exitCode"] = 0,
            ["evidence"] = new JsonArray(), ["limitations"] = new JsonArray(),
        }, subject: advisories.Reference);
        // From 0.9.5 (CODE-88) the operator reviews a repository's exact Git configuration by its hashes.
        lines.Add("review", new JsonObject
        {
            ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "Read the exact configuration.", ["findings"] = new JsonArray(),
            ["repositoryConfiguration"] = new JsonObject { ["config"] = "sha256:" + new string('e', 64), ["worktreeConfig"] = "sha256:" + new string('f', 64) },
        }, subject: advisories.Reference);
        lines.Add("product", new JsonObject
        {
            ["name"] = "Reported", ["slug"] = "reported", ["summary"] = "Fixture product with security reports.",
            ["editions"] = new JsonArray(new JsonObject { ["name"] = "Community", ["slug"] = "community", ["summary"] = "Fixture edition." }),
            ["surfaces"] = new JsonArray(new JsonObject { ["name"] = "CLI", ["slug"] = "cli", ["summary"] = "Fixture surface." }),
            ["securityReports"] = new JsonObject { ["provider"] = "github-security-advisories", ["repositories"] = new JsonArray(advisories.Id) },
        });
        lines.Add("observation", new JsonObject
        {
            ["kind"] = "security-triage", ["asOf"] = "2026-11-02T03:00:00Z", ["summary"] = "The operator triaged a fixture advisory.",
            ["facts"] = new JsonObject { ["advisory"] = "GHSA-2c4m-9q7r-hx3v", ["repository"] = "Example/advisories", ["contentHash"] = "sha256:" + new string('d', 64), ["disposition"] = "no-action", ["reason"] = "Fixture reason." },
            ["limitations"] = new JsonArray(),
        }, subject: advisories.Reference);
        lines.Add("credential-reference", new JsonObject
        {
            ["name"] = "read-fixture", ["purpose"] = "Read the fixture registry.", ["kind"] = "api-token",
            ["holder"] = lines.Estate.OperatorId, ["store"] = "Fixture registry", ["scopes"] = new JsonArray("read"), ["status"] = "active", ["access"] = "read",
        });
        lines.Add("review", new JsonObject
        {
            ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "Reviewed the fixture commit range.",
            ["findings"] = new JsonArray(), ["range"] = new JsonObject { ["base"] = new string('a', 40), ["head"] = new string('b', 40) },
            ["renderedHash"] = "sha256:" + new string('c', 64),
        }, subject: advisories.Reference);
        lines.Add("review", new JsonObject
        {
            ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "Reviewed the fixture instructions.",
            ["findings"] = new JsonArray(),
            ["files"] = new JsonArray(new JsonObject { ["path"] = "AGENTS.md", ["hash"] = ContentHash.Sha256("fixture instructions"u8), ["commit"] = new string('b', 40) }),
        }, subject: advisories.Reference);
        EstateModel lineModel = lines.Estate.Load();
        Assert.False(lineModel.Findings.HasErrors, string.Join('\n', lineModel.Findings));
        // A run's assignment names its flow step and pins its inputs.
        using FlowFixture flows = FlowFixture.RecordedFixture();
        EstateModel beforePause = flows.Estate.Load();
        RecordEnvelope activeGoal = beforePause.Current("goal").First(goal => GoalRules.Status(beforePause, goal) == "active");
        RecordEnvelope active = GoalRules.Statuses(beforePause, activeGoal)[^1];
        flows.Estate.Add("goal-status", flows.Estate.OperatorId,
            $$"""{"status":"paused","note":"Paused from the phone.","activeStatusHash":"{{active.ComputedHash}}"}""", activeGoal.Reference);
        EstateModel flowModel = flows.Estate.Load();
        Assert.False(flowModel.Findings.HasErrors, string.Join('\n', flowModel.Findings));
        // A settled agent run keeps the searches its agent made through the run's MCP server.
        using PolicyFixture searches = SearchSelectionRecordTests.RecordedFixture();
        EstateModel searchModel = searches.Estate.Load();
        Assert.False(searchModel.Findings.HasErrors, string.Join('\n', searchModel.Findings));
        // From 0.9.4 (RUN-04) a settled retrieval run keeps the sources its web tools retrieved.
        using PolicyFixture retrievals = RetrievalRecordTests.RecordedFixture();
        EstateModel retrievalModel = retrievals.Estate.Load();
        Assert.False(retrievalModel.Findings.HasErrors, string.Join('\n', retrievalModel.Findings));
        using var progress = new ProgressFixture();
        foreach (string scope in new[] { "estate", "roster", "goal", "brief" }) progress.Set(scope, ProgressRequestTests.FullRequest);
        RecordEnvelope completion = progress.Estate.Add("work-progress", progress.Estate.BuilderId,
            """{"phase":"review","note":"Read the widget.","completedAt":"2026-10-13T12:01:00Z","progress":{"type":"accurate","done":7,"total":20,"unit":"files","estimatePercent":60},"statusText":"Read seven of twenty files."}""", progress.Attempt.Reference);
        JsonObject context = JsonNode.Parse(completion.Body.GetRawText())!.AsObject();
        context.Remove("completedAt");
        context["at"] = completion.At;
        context["completed"] = true;
        context["record"] = completion.Id;
        JsonObject progressResult = PolicyFixture.ResultBody();
        progressResult["progressClaim"] = context;
        RecordEnvelope progressed = progress.Estate.Add("result", progress.Estate.BuilderId, progressResult.ToJsonString(), progress.Attempt.Reference);
        // From 0.9.4 (CODE-73) a corrected result names the change it made, so that its assignment is released once the change is integrated.
        JsonObject changed = PolicyFixture.ResultBody();
        changed["change"] = new JsonObject { ["repository"] = progress.Estate.Load().FirstEstate!.Id, ["base"] = new string('a', 40), ["head"] = new string('b', 40), ["target"] = "main" };
        progress.Estate.Add("result", progress.Estate.BuilderId, changed.ToJsonString(), progress.Attempt.Reference, supersedes: progressed.Id);
        // A qualification may carry the ambient reach observation and the digest of its confinement probe.
        JsonObject qualification = JsonNode.Parse(HarnessQualificationTests.Body())!.AsObject();
        qualification["reach"] = new JsonObject { ["file"] = "readable", ["host"] = "reachable" };
        qualification["launcher"] = "claude-code";
        qualification["version"] = "2.1.322";
        qualification["login"] = new JsonObject { ["form"] = "setup-token", ["accountType"] = "pro", ["accountTypeSource"] = "operator-statement" };
        qualification["confinement"] = HarnessConfinementTests.ConfinementFor(qualification, "linux-x64", "linuxSecretService");
        progress.Estate.Add("harness-qualification", progress.Estate.OperatorId, qualification.ToJsonString());
        // From 0.9.4 (GOAL-11) a person's hand-over cites the lapse ask about the agent's assignment it takes the step over from.
        RecordEnvelope lapseAsk = progress.Estate.Add("ask", progress.Assignment.By, $$"""{"to":"{{progress.Estate.OperatorId}}","question":"Session 0123456789abcdef0123456789abcdef of Test Builder, which holds assignment {{progress.Assignment.Id}} of W-1, lapsed at 2026-10-13T12:05:00Z: its transport renewed its lease no more. Hand the step to another principal of its role?","recommendation":"Hand it over, citing this ask.","consequence":"The step waits with the lapsed session.","state":"open"}""", progress.Assignment.Reference);
        JsonObject handover = JsonNode.Parse(progress.Assignment.Body.GetRawText())!.AsObject();
        handover["contributor"] = progress.Estate.OperatorId;
        handover["basis"] = lapseAsk.Id;
        progress.Estate.Add("assignment", progress.Estate.OperatorId, handover.ToJsonString(), progress.Order.Reference);
        EstateModel progressModel = progress.Estate.Load();
        Assert.False(progressModel.Findings.HasErrors, string.Join('\n', progressModel.Findings));
        // History checkpoints have their own golden estate.
        string historyRoot = HistoryGoldenFixtureTests.FixtureRoot();
        EstateModel historyModel = EstateLoader.Load(historyRoot);
        Assert.False(historyModel.Findings.HasErrors, string.Join('\n', historyModel.Findings));
        Assert.Contains(model.OfType("estate-policy"), r => r.Body.GetProperty("rules").EnumerateArray().Any(rule => rule.GetProperty("kind").GetString() == "example.policy/age"));
        foreach (IRecordType type in RecordTypeRegistry.All)
        {
            foreach (FieldDescription field in type.Fields.Where(f => f.SinceFormat == 3))
                Assert.Contains(model.OfType(type.Name).Concat(packageModel.OfType(type.Name)).Concat(promptModel.OfType(type.Name)).Concat(templateModel.OfType(type.Name)).Concat(reviewModel.OfType(type.Name)).Concat(requestModel.OfType(type.Name)).Concat(turnoverModel.OfType(type.Name)).Concat(cutModel.OfType(type.Name)).Concat(firstPartyModel.OfType(type.Name)).Concat(lineModel.OfType(type.Name)).Concat(progressModel.OfType(type.Name)).Concat(revisionModel.OfType(type.Name)).Concat(flowModel.OfType(type.Name)).Concat(historyModel.OfType(type.Name)).Concat(searchModel.OfType(type.Name)).Concat(retrievalModel.OfType(type.Name)), r => r.Body.TryGetProperty(field.Name, out _));
        }
        foreach ((RecordEnvelope record, string directory) in model.Records.Select(r => (r, root)).Concat(packageModel.Records.Select(r => (r, packages.Root))).Concat(promptModel.Records.Select(r => (r, prompts.Estate.Root))).Concat(templateModel.Records.Select(r => (r, templates.Root))).Concat(reviewModel.Records.Select(r => (r, reviews.Estate.Root))).Concat(requestModel.Records.Select(r => (r, requests.Estate.Root))).Concat(turnoverModel.Records.Select(r => (r, turnover.Root))).Concat(cutModel.Records.Select(r => (r, cuts.Estate.Root))).Concat(firstPartyModel.Records.Select(r => (r, firstParty.Root))).Concat(lineModel.Records.Select(r => (r, lines.Estate.Root))).Concat(progressModel.Records.Select(r => (r, progress.Estate.Root))).Concat(revisionModel.Records.Select(r => (r, revisionHistory.Root))).Concat(flowModel.Records.Select(r => (r, flows.Estate.Root))).Concat(historyModel.Records.Select(r => (r, historyRoot))).Concat(searchModel.Records.Select(r => (r, searches.Estate.Root))).Concat(retrievalModel.Records.Select(r => (r, retrievals.Estate.Root))))
        {
            byte[] original = File.ReadAllBytes(Path.Combine(directory, record.ExpectedPath));
            Assert.Equal(original, RecordAuthor.Format(original));
            var findings = new FindingList();
            RecordEnvelope parsed = Assert.IsType<RecordEnvelope>(RecordParser.Parse(original, record.ExpectedPath, findings));
            Assert.False(findings.HasErrors);
            AuthoredRecord rebuilt = RecordAuthor.Create(new RecordDraft(parsed.Type, parsed.By, parsed.Body, parsed.Subject, parsed.Supersedes, parsed.AtTime, parsed.Id, parsed.Format));
            Assert.Equal(record.ComputedHash, rebuilt.Envelope.ComputedHash);
            Assert.Equal(CanonicalJson.Serialize(record.Body), CanonicalJson.Serialize(rebuilt.Envelope.Body));
            Assert.Equal(record.Signatures, parsed.Signatures);
        }
        foreach (RecordEnvelope record in model.Records.Where(r => r.Type is "estate-policy" or "policy-exception" or "writing-exception" or "product" or "operation" or "living-document"))
            Assert.True(SignatureChecks.IsAuthentic(model, record));
    }

    private static EstateModel ReaddressedRequestFixture(HistoryFixture fixture)
    {
        TestEstate estate = fixture.Estate;
        string operatorId = estate.OperatorId;
        fixture.Adopt();
        RecordEnvelope formerOperator = estate.Add("principal", operatorId,
            """{"kind":"human","name":"Delegated Operator","roles":["operator"]}""", signer: fixture.OperatorSigner);
        JsonObject request = ExposureStopFixture.Request(estate);
        JsonObject intent = ExposureStopFixture.Operation();
        intent["target"]![OperatorRequestType.EffectRequestDestination] = request["destination"]!.GetValue<string>();
        RecordEnvelope operation = estate.Add("operation", operatorId, intent.ToJsonString(), signer: fixture.OperatorSigner);
        request["to"] = formerOperator.Id;
        RecordEnvelope former = estate.Add("operator-request", operatorId, request.ToJsonString(), operation.Reference, signer: fixture.OperatorSigner);
        estate.Add("principal", operatorId, """{"kind":"human","name":"Delegated Operator","roles":["contributor"]}""",
            supersedes: formerOperator.Id, signer: fixture.OperatorSigner);
        request["to"] = operatorId;
        request["readdresses"] = former.Id;
        request["readdressesHash"] = former.ComputedHash;
        RecordEnvelope readdressed = estate.Add("operator-request", operatorId, request.ToJsonString(), operation.Reference, signer: fixture.OperatorSigner);
        EstateModel model = fixture.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.True(SignatureChecks.IsAuthentic(model, readdressed));
        Assert.Equal(former.Reference, OperatorRequestType.ReaddressedStopRequest(model, operation, readdressed)?.Reference);
        return model;
    }

    private static void AddRepositoryPublication(PolicyFixture fixture)
    {
        const string destination = "Example/publication";
        var repositoryBody = new JsonObject
        {
            ["kind"] = "repository", ["name"] = "Publication fixture", ["role"] = "Source repository.",
            ["location"] = new JsonObject { ["github"] = destination }, ["visibility"] = "private",
        };
        RecordEnvelope repository = fixture.Add("resource", repositoryBody);
        JsonObject requestBody = OperatorRequestTests.Body(fixture.Estate, 4);
        requestBody["kind"] = "publication";
        requestBody["destination"] = destination;
        RecordEnvelope request = fixture.Add("operator-request", requestBody, builder: true, subject: repository.Reference);
        repositoryBody["visibility"] = "public";
        RecordEnvelope published = fixture.Add("resource", repositoryBody, supersedes: repository.Id);
        fixture.Add("operator-request-close", new JsonObject
        {
            ["outcome"] = "done",
            ["repositoryVisibility"] = new JsonObject { ["repository"] = published.Id, ["repositoryHash"] = published.ComputedHash },
        }, subject: request.Reference);
    }

    [Theory]
    [InlineData("estate-policy")]
    [InlineData("policy-exception")]
    [InlineData("writing-exception")]
    public void NewRecordTypesRejectUnknownFieldsAndRetainUnknownRuleImplementations(string type)
    {
        EstateModel model = EstateLoader.Load(FixtureRoot());
        RecordEnvelope record = model.OfType(type).First();
        JsonObject body = PolicyFixture.Body(record);
        body["unknownField"] = "must not disappear";
        AuthoredRecord changed = RecordAuthor.Create(new RecordDraft(type, record.By, PolicyFixture.Element(body), record.Subject, record.Supersedes, record.AtTime, record.Id, record.Format));
        var findings = new FindingList();
        RecordTypeRegistry.Find(type)!.Validate(new ValidationContext(model, changed.Envelope, findings));
        Assert.Contains(findings, f => f.Code == "body.unknown-key");
        Assert.NotEqual(record.ComputedHash, changed.Envelope.ComputedHash);
    }

    [Fact]
    public void TheGoldenInventoryPinsEveryFixtureByte()
    {
        string root = FixtureRoot();
        string[] inventory = File.ReadAllLines(Path.Combine(root, "inventory.sha256"));
        Dictionary<string, string> expected = inventory.Where(l => l.Length > 0).Select(l => l.Split("  ", 2, StringSplitOptions.None)).ToDictionary(p => p[1], p => p[0], StringComparer.Ordinal);
        string[] actual = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).Where(p => p != "inventory.sha256" && !p.StartsWith(".vericairn/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual);
        Assert.All(expected, item => Assert.Equal(item.Value, ContentHash.Sha256File(Path.Combine(root, item.Key))));
    }

    private static string FixtureRoot()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return Path.Combine(root, "tests", "fixtures", "format-3-policy-estate");
    }
}
