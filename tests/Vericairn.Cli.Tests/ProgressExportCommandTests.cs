// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;
using Vericairn.Records.Canonical;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ProgressExportCommandTests
{
    [Theory]
    [InlineData("work-orders", "workOrders")]
    [InlineData("releases", "releases")]
    [InlineData("eligible", "eligible")]
    [InlineData("operator", "operator")]
    [InlineData("attention", "attention")]
    public void ASectionKeepsItsCanonicalJsonShape(string section, string member)
    {
        using var estate = new TestEstate(3);
        AddOrder(estate, "W-1");
        AddAsk(estate);

        JsonElement complete = CliHarness.Ok("--estate", estate.Root, "progress", "--json").Json;
        JsonElement selected = CliHarness.Ok("--estate", estate.Root, "progress", "--section", section, "--format", "json").Json;

        Assert.Equal("vericairn.progress/1", selected.GetProperty("format").GetString());
        Assert.Equal(2, selected.EnumerateObject().Count());
        Assert.Equal(CanonicalJson.Serialize(complete.GetProperty(member)), CanonicalJson.Serialize(selected.GetProperty(member)));
    }

    [Fact]
    public void SelectsCurrentPlacementsAndPublishedContentsAndKeepsTheOperatorQueue()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope product = AddProduct(estate);
        RecordEnvelope legacy = AddOrder(estate, "W-LEGACY");
        var input = new JsonArray(new JsonObject { ["type"] = "work-order", ["id"] = legacy.Id });
        AddOrder(estate, "REL-095", "releasePlan", Plan(product, "0.9.5"), input);
        RecordEnvelope plan = AddOrder(estate, "REL-097", "releasePlan", Plan(product, "0.9.7"));
        RecordEnvelope other = AddOrder(estate, "REL-098", "releasePlan", Plan(product, "0.9.8"));
        RecordEnvelope placed = AddOrder(estate, "W-PLACED", "placement", Placement(plan, product, "0.9.7"));
        RecordEnvelope moved = AddOrder(estate, "W-MOVED", "placement", Placement(plan, product, "0.9.7"));
        var revised = JsonNode.Parse(moved.Body.GetRawText())!.AsObject();
        revised["placement"] = Placement(other, product, "0.9.8");
        estate.Add("work-order", estate.OperatorId, revised.ToJsonString(), supersedes: moved.Id);
        RecordEnvelope publishedPlan = AddOrder(estate, "REL-096", "releasePlan", Plan(product, "0.9.6"));
        RecordEnvelope published = AddOrder(estate, "W-PUBLISHED", "placement", Placement(publishedPlan, product, "0.9.6"));
        AddResult(estate, published);
        estate.Add("acceptance", estate.OperatorId, """{"statement":"Accepted.","basis":[],"self":true}""", publishedPlan.Reference);
        RecordEnvelope release = AddRelease(estate, product, "0.9.6", publish: true);
        AddRelease(estate, product, "0.9.8", publish: false);
        var publishedRevision = JsonNode.Parse(published.Body.GetRawText())!.AsObject();
        publishedRevision["title"] = "Revised after publication";
        publishedRevision["placement"] = Placement(other, product, "0.9.8");
        RecordEnvelope revisedPublished = estate.Add("work-order", estate.OperatorId, publishedRevision.ToJsonString(), supersedes: published.Id);
        RecordEnvelope ask = AddAsk(estate);

        JsonElement upcoming = CliHarness.Ok("--estate", estate.Root, "progress", "--release", "0.9.7",
            "--section", "work-orders", "--section", "eligible", "--section", "operator").Json;
        Assert.Equal(4, upcoming.EnumerateObject().Count());
        Assert.Equal(1, upcoming.GetProperty("workOrders").GetProperty("total").GetInt32());
        Assert.Equal(placed.Id, WorkIds(upcoming).Single());
        Assert.Equal(1, upcoming.GetProperty("eligible").GetProperty("planned").GetInt32());
        Assert.Equal(placed.Id, upcoming.GetProperty("eligible").GetProperty("eligible")[0].GetProperty("id").GetString());
        Assert.Equal(ask.Id, upcoming.GetProperty("operator").GetProperty("asks")[0].GetProperty("id").GetString());

        JsonElement oldPlan = CliHarness.Ok("--estate", estate.Root, "progress", "--release", "0.9.5", "--section", "work-orders").Json;
        Assert.Equal(legacy.Id, WorkIds(oldPlan).Single());

        JsonElement prior = CliHarness.Ok("--estate", estate.Root, "progress", "--release", "0.9.6").Json;
        Assert.Equal(revisedPublished.Id, WorkIds(prior).Single());
        Assert.Equal(1, prior.GetProperty("releases").GetProperty("recorded").GetInt32());
        Assert.Equal(release.Id, prior.GetProperty("releases").GetProperty("published")[0].GetProperty("id").GetString());
        Assert.Empty(prior.GetProperty("next").GetProperty("releases").EnumerateArray());

        JsonElement unknown = CliHarness.Ok("--estate", estate.Root, "progress", "--release", "1.2.3").Json;
        Assert.Empty(WorkIds(unknown));
        Assert.Equal(0, unknown.GetProperty("releases").GetProperty("recorded").GetInt32());
        Assert.Empty(unknown.GetProperty("eligible").GetProperty("eligible").EnumerateArray());
        Assert.Equal(ask.Id, unknown.GetProperty("operator").GetProperty("asks")[0].GetProperty("id").GetString());
    }

    [Fact]
    public void CsvPreservesNativeValuesAndEscapesCommasQuotesAndNewlines()
    {
        using var estate = new TestEstate(3);
        AddOrder(estate, "W-1");
        RecordEnvelope ask = AddAsk(estate);
        JsonElement json = CliHarness.Ok("--estate", estate.Root, "progress", "--section", "operator").Json;
        string csv = CliHarness.Ok("--estate", estate.Root, "progress", "--section", "operator", "--format", "csv").Out;
        string[][] table = CsvRows(csv);
        Assert.Equal(2, table.Length);
        Assert.Equal(["type", "id", "to", "toName", "state", "question", "recommendation", "consequence"], table[0][..8]);
        Assert.Equal("ask", table[1][0]);
        Assert.Equal(ask.Id, table[1][1]);
        Assert.Equal(json.GetProperty("operator").GetProperty("asks")[0].GetProperty("question").GetString(), table[1][5]);
        Assert.Contains("\"Choose \"\"green\"\", then blue?\nSend an answer.\"", csv, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("work-orders", "key,kind,title,id,status,basis")]
    [InlineData("releases", "version,id,product,commit,publishedAt,window,accepted,notAccepted")]
    [InlineData("eligible", "eligible,key,kind,title,id,status,basis,relations,assignments")]
    [InlineData("attention", "kind,text,record,recordType,hash,subject,state,asOf,command,target")]
    public void EachTableHasStableColumnsAndOneRowPerNativeItem(string section, string header)
    {
        using var estate = new TestEstate(3);
        RecordEnvelope product = AddProduct(estate);
        RecordEnvelope first = AddOrder(estate, "W-1");
        AddOrder(estate, "W-2", "after", new JsonArray(JsonValue.Create(first.Id)));
        AddRelease(estate, product, "0.9.6", publish: true);
        AddAsk(estate);

        string output = CliHarness.Ok("--estate", estate.Root, "progress", "--section", section, "--format", "csv").Out;
        Assert.StartsWith(header + "\r\n", output, StringComparison.Ordinal);
        string[][] rows = CsvRows(output);
        int nativeCount = section switch
        {
            "work-orders" or "eligible" => 2,
            "releases" => 1,
            "attention" => CliHarness.Ok("--estate", estate.Root, "progress", "--section", "attention").Json.GetProperty("attention").GetArrayLength(),
            _ => throw new InvalidOperationException(section),
        };
        Assert.True(nativeCount > 0);
        Assert.Equal(nativeCount + 1, rows.Length);
        Assert.All(rows, row => Assert.Equal(rows[0].Length, row.Length));
        if (section == "eligible")
        {
            Assert.Equal("true", rows[1][0]);
            Assert.Equal("false", rows[2][0]);
            using JsonDocument relations = JsonDocument.Parse(rows[2][7]);
            Assert.Equal(first.Id, relations.RootElement[0].GetProperty("id").GetString());
        }
    }

    [Fact]
    public void EmptyTableWritesItsHeader()
    {
        using var estate = new TestEstate(3);
        string output = CliHarness.Ok("--estate", estate.Root, "progress", "--section", "releases", "--format", "csv").Out;
        Assert.Equal("version,id,product,commit,publishedAt,window,accepted,notAccepted\r\n", output);
    }

    [Theory]
    [InlineData("--release", "release-097", "exact semantic version")]
    [InlineData("--section", "work", "Unknown progress section")]
    [InlineData("--format", "csv", "requires exactly one --section")]
    public void RejectsInvalidSelections(string option, string value, string detail)
    {
        var result = CliHarness.Run("progress", option, value);
        Assert.NotEqual(0, result.Code);
        Assert.Empty(result.Out);
        Assert.Contains(detail, result.Err, StringComparison.Ordinal);
    }

    private static IEnumerable<string?> WorkIds(JsonElement selected) => selected.GetProperty("workOrders").GetProperty("states").EnumerateArray()
        .SelectMany(group => group.GetProperty("workOrders").EnumerateArray()).Select(item => item.GetProperty("id").GetString());

    private static string[][] CsvRows(string text)
    {
        using var csv = new TextFieldParser(new StringReader(text)) { TrimWhiteSpace = false };
        csv.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!csv.EndOfData) rows.Add(csv.ReadFields()!);
        return [.. rows];
    }

    private static JsonObject Plan(RecordEnvelope product, string version) => new() { ["product"] = product.Id, ["version"] = version };

    private static JsonObject Placement(RecordEnvelope carrier, RecordEnvelope product, string version)
    {
        JsonObject placement = Plan(product, version);
        placement["kind"] = "release";
        placement["carrier"] = carrier.Id;
        return placement;
    }

    private static RecordEnvelope AddOrder(TestEstate estate, string key, string? field = null, JsonNode? value = null, JsonArray? inputs = null)
    {
        var body = new JsonObject
        {
            ["key"] = key, ["kind"] = "ordinary", ["title"] = "Order " + key, ["intent"] = "Work.",
            ["scope"] = new JsonArray(JsonValue.Create("work")), ["exitQuestion"] = "Done?",
            ["inputs"] = inputs ?? new JsonArray(), ["deliverables"] = new JsonArray(JsonValue.Create("work")),
        };
        if (field is not null) body[field] = value;
        return estate.Add("work-order", estate.OperatorId, body.ToJsonString());
    }

    private static RecordEnvelope AddAsk(TestEstate estate) =>
        estate.Add("ask", estate.BuilderId, $$"""
            {"to":"{{estate.OperatorId}}","question":"Choose \"green\", then blue?\nSend an answer.","recommendation":"Yes.","consequence":"Wait.","state":"open"}
            """);

    private static RecordEnvelope AddProduct(TestEstate estate) =>
        estate.Add("product", estate.OperatorId, """{"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""");

    private static void AddResult(TestEstate estate, RecordEnvelope order)
    {
        RecordEnvelope assignment = estate.Add("assignment", estate.OperatorId, $$"""
            {"contributor":"{{estate.BuilderId}}","brief":{"outcome":"The work.","sources":[],"permittedChanges":["the work"],
             "prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["work"],
             "reviewCriteria":["it is done"],"recovery":"Record a result."} }
            """, order.Reference);
        RecordEnvelope attempt = estate.Add("attempt", estate.BuilderId, $$"""
            {"startedAt":"{{RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1))}}","workspace":"example repository","note":"Do it."}
            """, assignment.Reference);
        estate.Add("result", estate.BuilderId, """{"outcome":"completed","summary":"Done.","outputs":[],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""", attempt.Reference);
    }

    private static RecordEnvelope AddRelease(TestEstate estate, RecordEnvelope product, string version, bool publish)
    {
        string body = $$"""
            {"version":"{{version}}","repository":"Example/widget","commit":"0123456789abcdef0123456789abcdef01234567","status":"candidate",
             "artifacts":[{"name":"widget-{{version}}-linux-x64.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],
             "recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}
            """;
        RecordEnvelope candidate = estate.Add("release", estate.OperatorId, body, product.Reference);
        if (!publish) return candidate;
        estate.Add("acceptance", estate.OperatorId, """{"statement":"Accepted.","basis":[],"self":true}""", candidate.Reference);
        string at = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1));
        string published = body.Replace("\"status\":\"candidate\"", $"\"status\":\"published\",\"publishedAt\":\"{at}\",\"url\":\"https://example.invalid/releases/{version}\"", StringComparison.Ordinal);
        return estate.Add("release", estate.OperatorId, published, product.Reference, candidate.Id);
    }
}
