// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public sealed class ProductChangeDeclarationsTests
{
    [Fact]
    public void TheSingleFormReadsAsOneDefaultEntry()
    {
        using var fixture = new Fixture();
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(fixture.Product.Body)!);
        Assert.True(entry.IsLegacy);
        Assert.Equal("default", entry.Key);
        Assert.Null(entry.Role);
        Assert.Equal(fixture.Repository.Id, entry.Repository);
        Assert.Equal("example", entry.Provider);
        Assert.Equal("main", entry.Target);
        Assert.Equal(["tests"], entry.RequiredChecks);
        JsonObject normalized = JsonNode.Parse(fixture.Product.Body.GetProperty("changes").GetRawText())!.AsObject();
        normalized["key"] = "default";
        Assert.Equal(Hash(normalized), entry.Hash);
        Assert.False(entry.Entry.TryGetProperty("settings", out _));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    public void TheListCanDeclareUpToSixteenRepositories(int count)
    {
        using var fixture = new Fixture();
        string[] roles = ["code", "estate", "profile", "site", "tools", "docs", "other"];
        JsonObject[] entries = Enumerable.Range(0, count).Select(i => Fixture.Entry(fixture.AddRepository("repo-" + i), "repo-" + i, roles[i % roles.Length])).ToArray();
        fixture.List(entries);
        EstateModel model = fixture.Estate.Load();
        if (count <= 16) Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        else Assert.Contains(model.Findings, finding => finding.Code == "body.length" && finding.Location.EndsWith("changes.repositories", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("key", "a-very-long-repository-key", "body.length")]
    [InlineData("key", "Upper-Case", "body.pattern")]
    [InlineData("key", null, "body.missing")]
    [InlineData("role", "authority", "body.enum")]
    [InlineData("role", null, "body.missing")]
    public void EntriesRequireAShortSlugAndAKnownRole(string field, string? invalid, string code)
    {
        using var fixture = new Fixture();
        JsonObject entry = Fixture.Entry(fixture.Repository, "code", "code");
        if (invalid is null) entry.Remove(field);
        else entry[field] = invalid;
        fixture.List(entry);
        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == code
            && finding.Location.EndsWith("changes.repositories[0]." + field, StringComparison.Ordinal));
    }

    [Fact]
    public void ListKeysAreUniqueAndTheFormsCannotBeMixed()
    {
        using var fixture = new Fixture();
        JsonObject code = Fixture.Entry(fixture.Repository, "code", "code");
        JsonObject docs = Fixture.Entry(fixture.AddRepository("docs"), "code", "docs");
        RecordEnvelope revision = fixture.List(code, docs);
        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "product.changes-key");
        JsonObject body = JsonNode.Parse(revision.Body.GetRawText())!.AsObject();
        body["changes"]!["target"] = "main";
        fixture.Estate.Add("product", fixture.Estate.OperatorId, body.ToJsonString(), supersedes: revision.Id);
        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "body.unknown-key" && finding.Location.EndsWith("changes.target", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ARepositoryCannotBeDeclaredTwiceAcrossProductsOrWithinAList(bool otherProduct, bool resourceRevision)
    {
        using var fixture = new Fixture();
        RecordEnvelope second = resourceRevision
            ? fixture.Estate.Add("resource", fixture.Estate.OperatorId, fixture.Repository.Body.GetRawText(), supersedes: fixture.Repository.Id)
            : fixture.Repository;
        JsonObject code = Fixture.Entry(fixture.Repository, "code", "code");
        JsonObject tools = Fixture.Entry(second, "tools", "tools");
        if (otherProduct)
        {
            JsonObject body = fixture.ListBody(tools);
            body["name"] = "Another product";
            body["slug"] = "another-product";
            fixture.Estate.Add("product", fixture.Estate.OperatorId, body.ToJsonString());
        }
        else fixture.List(code, tools);
        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "product.changes-repository");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProviderDestinationCannotBeDeclaredThroughTwoResources(bool otherProduct)
    {
        using var fixture = new Fixture();
        RecordEnvelope alias = fixture.Estate.Add("resource", fixture.Estate.OperatorId, """
            {"kind":"repository","name":"Widget alias","role":"Documentation","location":{"github":"example/Widget"},"visibility":"private"}
            """);
        JsonObject docs = Fixture.Entry(alias, "docs", "docs", "pages", "docs-check");
        if (otherProduct)
        {
            JsonObject body = fixture.ListBody(docs);
            body["name"] = "Another product";
            body["slug"] = "another-product";
            fixture.Estate.Add("product", fixture.Estate.OperatorId, body.ToJsonString());
        }
        else fixture.List(Fixture.Entry(fixture.Repository, "code", "code"), docs);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "product.changes-repository");
    }

    [Fact]
    public void AResourceMoveDoesNotChangeTheDestinationOfAHistoricalDeclaration()
    {
        using var fixture = new Fixture();
        RecordEnvelope docs = fixture.AddRepository("docs");
        RecordEnvelope list = fixture.List(Fixture.Entry(fixture.Repository, "code", "code"), Fixture.Entry(docs, "docs", "docs"));
        JsonObject revised = fixture.ListBody(Fixture.Entry(fixture.Repository, "code", "code"));
        fixture.Estate.Add("product", fixture.Estate.OperatorId, revised.ToJsonString(), supersedes: list.Id);
        fixture.Estate.Add("resource", fixture.Estate.OperatorId, fixture.Repository.Body.GetRawText(), supersedes: docs.Id);

        Assert.DoesNotContain(fixture.Estate.Load().Findings, finding => finding.Severity == Severity.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("none")]
    [InlineData("required")]
    public void QueueChecksRequireARequiredQueue(string? queue)
    {
        using var fixture = new Fixture();
        JsonObject entry = Fixture.Entry(fixture.Repository, "code", "code");
        if (queue is not null) entry["mergeQueue"] = queue;
        entry["queueChecks"] = new JsonArray("linux", "macOS", "windows");
        fixture.List(entry);
        EstateModel model = fixture.Estate.Load();
        if (queue == "required") Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        else Assert.Contains(model.Findings, finding => finding.Code == "product.changes-queue");
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing-decision")]
    [InlineData("unrecorded-decision")]
    [InlineData("missing-reason")]
    [InlineData("blank-reason")]
    [InlineData("target")]
    [InlineData("default-setting")]
    public void EveryLooserSettingNeedsItsOwnReasonAndDecision(string scenario)
    {
        using var fixture = new Fixture();
        JsonObject entry = Fixture.Entry(fixture.Repository, "code", "code");
        RecordEnvelope decision = fixture.Decision();
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "warn", ["trailer"] = "Signed-off-by: An Operator" },
            ["requiresReader"] = true,
            ["guard"] = new JsonObject { ["state"] = "on", ["exemptBranches"] = new JsonArray(scenario == "target" ? "**" : "scratch/**") },
            ["workflows"] = new JsonObject { ["allowList"] = ".github/workflows/actions.allow" },
            ["hostStatus"] = "required",
        };
        var reason = new JsonObject { ["setting"] = "messages.blockedTerms", ["reason"] = "Review documented exceptions for the transition.", ["decision"] = decision.Id };
        if (scenario == "missing-decision") reason.Remove("decision");
        if (scenario == "unrecorded-decision") reason["decision"] = new string('0', 26);
        if (scenario == "missing-reason") reason.Remove("reason");
        if (scenario == "blank-reason") reason["reason"] = "  ";
        if (scenario == "default-setting") reason["setting"] = "guard.state";
        entry["relaxations"] = new JsonArray(reason, new JsonObject { ["setting"] = "guard.exemptBranches", ["reason"] = "Allow disposable scratch branches.", ["decision"] = decision.Id });
        fixture.Estate.Add("product", fixture.Estate.OperatorId, fixture.ListBody(entry).ToJsonString(),
            supersedes: fixture.Product.Id, signer: fixture.Estate.AdmitFileSigner());
        EstateModel model = fixture.Estate.Load();
        if (scenario == "valid") Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        else Assert.Contains(model.Findings, finding => finding.Code == "product.changes-relaxation");
    }

    [Theory]
    [InlineData("match", null)]
    [InlineData("key", "operation.change-product")]
    [InlineData("hash", "operation.change-product")]
    [InlineData("without-hash", "operation.change-product")]
    [InlineData("without-pins", "operation.change-product")]
    [InlineData("without-pins-first-entry", "operation.change-product")]
    [InlineData("wrong-repository", "operation.change-product")]
    [InlineData("wrong-checks", "operation.change-checks")]
    public void AnOperationMatchesTheNamedEntryInItsPinnedProductRevision(string scenario, string? error)
    {
        using var fixture = new Fixture();
        RecordEnvelope docs = fixture.AddRepository("docs");
        JsonObject code = Fixture.Entry(fixture.Repository, "code", "code");
        JsonObject docsEntry = Fixture.Entry(docs, "docs", "docs", "pages", "docs-check");
        RecordEnvelope revision = fixture.List(code, docsEntry);
        JsonObject body = scenario == "without-pins-first-entry" ? Fixture.Operation(revision, fixture.Repository, "main", "tests")
            : Fixture.Operation(revision, scenario == "wrong-repository" ? fixture.Repository : docs, "pages", scenario == "wrong-checks" ? "tests" : "docs-check");
        JsonObject target = body["target"]!.AsObject();
        if (scenario is not ("without-pins" or "without-pins-first-entry")) target["declaration"] = scenario == "key" ? "code" : "docs";
        if (scenario is not ("without-pins" or "without-pins-first-entry" or "without-hash")) target["declarationHash"] = Hash(scenario is "hash" or "key" ? code : docsEntry);
        fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString());
        EstateModel model = fixture.Estate.Load();
        if (error is null) Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        else Assert.Contains(model.Findings, finding => finding.Code == error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHistoricalOperationStillMatchesTheSingleFormAfterConversion(bool correct)
    {
        using var fixture = new Fixture();
        JsonObject before = Fixture.Operation(fixture.Product, fixture.Repository, "main", correct ? "tests" : "other");
        RecordEnvelope intent = fixture.Estate.Add("operation", fixture.Estate.OperatorId, before.ToJsonString());
        fixture.List(Fixture.Entry(fixture.Repository, "code", "code"));
        before["status"] = "known-failure";
        before["observed"] = new JsonObject { ["summary"] = "The provider refused the pull request.", ["at"] = RecordParser.FormatTimestamp(fixture.Estate.Clock) };
        fixture.Estate.Add("operation", fixture.Estate.OperatorId, before.ToJsonString(), supersedes: intent.Id);
        EstateModel model = fixture.Estate.Load();
        if (correct) Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        else Assert.Contains(model.Findings, finding => finding.Code == "operation.change-checks");
    }

    private static string Hash(JsonObject body)
    {
        using JsonDocument json = JsonDocument.Parse(body.ToJsonString());
        return ContentHash.Sha256(CanonicalJson.SerializeUtf8(json.RootElement));
    }

    private sealed class Fixture : IDisposable
    {
        internal TestEstate Estate { get; } = new(recordFormat: 3);
        internal RecordEnvelope Product { get; }
        internal RecordEnvelope Repository { get; }

        internal Fixture()
        {
            Repository = AddRepository("widget");
            Product = Estate.Add("product", Estate.OperatorId, $$"""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
                 "changes":{"provider":"example","repository":"{{Repository.Id}}","target":"main","requiredChecks":["tests"]} }
                """);
        }

        internal RecordEnvelope AddRepository(string name) => Estate.Add("resource", Estate.OperatorId, $$"""
            {"kind":"repository","name":"{{name}}","role":"Source","location":{"github":"Example/{{name}}"},"visibility":"private"}
            """);

        internal RecordEnvelope Decision() => Estate.Add("decision", Estate.OperatorId, $$"""
            {"title":"Allow two repository exceptions","summary":"Allow a bounded transition.","statement":"Allow the two stated settings.","effects":["Allow the stated exceptions."],
             "affects":[],"decidedAt":"{{RecordParser.FormatTimestamp(Estate.Clock)}}","decidedBy":"{{Estate.OperatorId}}","stake":"low","notAuthorized":[]}
            """);

        internal static JsonObject Entry(RecordEnvelope repository, string key, string role, string target = "main", string check = "tests") => new()
        {
            ["key"] = key, ["role"] = role, ["repository"] = repository.Id, ["provider"] = "example", ["target"] = target, ["requiredChecks"] = new JsonArray(check),
        };

        internal JsonObject ListBody(params JsonObject[] entries)
        {
            JsonObject body = JsonNode.Parse(Product.Body.GetRawText())!.AsObject();
            body["changes"] = new JsonObject { ["repositories"] = new JsonArray(entries) };
            return body;
        }

        internal RecordEnvelope List(params JsonObject[] entries) => Estate.Add("product", Estate.OperatorId, ListBody(entries).ToJsonString(), supersedes: Product.Id);

        internal static JsonObject Operation(RecordEnvelope product, RecordEnvelope repository, string target, string check) => new()
        {
            ["provider"] = "example", ["action"] = "change-open", ["identity"] = "example-change", ["intent"] = "A checked pull request.", ["status"] = "not-started",
            ["target"] = new JsonObject { ["head"] = new string('a', 40), ["product"] = product.Id, ["productHash"] = product.ComputedHash,
                ["repository"] = repository.Id, ["repositoryHash"] = repository.ComputedHash, ["destination"] = repository.Body.GetProperty("location").GetProperty("github").GetString(), ["target"] = target },
            ["requiredChecks"] = new JsonArray(check), ["evidence"] = new JsonArray(),
        };

        public void Dispose() => Estate.Dispose();
    }
}
