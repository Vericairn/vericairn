// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpDerivedViewsTests
{
    private const string Outside = "Outside fixture text stays withheld.";

    [Theory]
    [InlineData("goal")]
    [InlineData("due")]
    [InlineData("release check")]
    [InlineData("release basis")]
    [InlineData("copied release basis")]
    [InlineData("asks")]
    [InlineData("decisions")]
    [InlineData("overlap")]
    [InlineData("overlap preview")]
    public void AViewOmitsWithheldRecordsAndKeepsItsVisibleRows(string view)
    {
        using var fixture = new FlowFixture();
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        RecordEnvelope cleanAsk = Ask(fixture, "The operator's question.", builder: false);
        RecordEnvelope outsideAsk = Ask(fixture, Outside, builder: true);
        JsonObject decision = fixture.Policies.DecisionBody();
        decision["title"] = Outside;
        RecordEnvelope outsideDecision = fixture.Add("decision", decision, builder: true);
        JsonObject brief = FlowFixture.AssignmentBody("draft", fixture.Estate.BuilderId, repository: fixture.Estate.Estate.Id);
        RecordEnvelope cleanAssignment = fixture.Add("assignment", brief, subject: fixture.Work.Reference);
        brief["step"]!["key"] = "master";
        brief["brief"]!["outcome"] = Outside;
        RecordEnvelope outsideAssignment = fixture.Add("assignment", brief, subject: fixture.Work.Reference);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(outsideAssignment), "fixture");
        RecordEnvelope product = fixture.Add("product", new JsonObject
        {
            ["name"] = "Fixture", ["slug"] = "fixture", ["summary"] = "The fixture product.",
            ["editions"] = new JsonArray(Part("Fixture edition")), ["surfaces"] = new JsonArray(Part("Fixture surface")),
        });
        ReleaseSubmitRequest release = new(product.Id, "1.0.0", null, fixture.Estate.OperatorId, Expected: product.ComputedHash);
        string? basis = view switch
        {
            "release basis" => StoreBasis(service, copied: false),
            "copied release basis" => StoreBasis(service, copied: true),
            _ => null,
        };

        Assert.Contains(outsideAsk.Id, service.Asks().Json.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(outsideDecision.Id, service.Decisions().Json.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(outsideAssignment.Id, service.WorkOverlap().Json.GetRawText(), StringComparison.Ordinal);

        using IDisposable mcp = service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => service.Record(fixture.Policies.BuilderDevice.Id));
        switch (view)
        {
            case "goal":
                GoalResponse goal = Assert.IsType<GoalResponse>(service.Goal(fixture.Goal.Id));
                Assert.Contains("Release the song", goal.Text, StringComparison.Ordinal);
                Assert.Contains(cleanAssignment.Id, goal.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(outsideAssignment.Id, goal.Json.GetRawText(), StringComparison.Ordinal);
                break;
            case "due":
                GoalDueResponse due = Assert.IsType<GoalDueResponse>(service.GoalDue(fixture.Goal.Id));
                Assert.Contains(fixture.Goal.Id, due.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(Outside, due.Text, StringComparison.Ordinal);
                break;
            case "release check":
                ReleaseResponse check = service.ReleaseCheck(release);
                Assert.NotNull(check.Check);
                Assert.Contains("Some estate records were withheld.", check.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(Outside, JsonSerializer.Serialize(check, ProtocolJson.Options), StringComparison.Ordinal);
                break;
            case "release basis":
            case "copied release basis":
                ReleaseBasisResponse response = Assert.IsType<ReleaseBasisResponse>(service.ReleaseBasis(basis!));
                ReleaseBasisEvidence evidence = Assert.IsType<ReleaseBasisEvidence>(response.Evidence);
                Assert.Null(response.Problem);
                Assert.True(response.Withheld);
                Assert.Contains(evidence.Records, row => row.GetProperty("id").GetString() == cleanAsk.Id);
                Assert.DoesNotContain(Outside, JsonSerializer.Serialize(response, ProtocolJson.Options), StringComparison.Ordinal);
                break;
            case "asks":
                AsksResponse asks = service.Asks(fixture.Estate.OperatorId);
                Assert.Contains(cleanAsk.Id, asks.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(outsideAsk.Id, asks.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(Outside, asks.Text, StringComparison.Ordinal);
                break;
            case "decisions":
                DecisionsResponse decisions = service.Decisions();
                Assert.Contains(fixture.Policies.Decision.Id, decisions.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(outsideDecision.Id, decisions.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(Outside, decisions.Text, StringComparison.Ordinal);
                Assert.Throws<McpExposureRefusal>(() => service.Decision(outsideDecision.Id));
                break;
            case "overlap":
            case "overlap preview":
                OverlapResponse overlap = view == "overlap" ? service.WorkOverlap()
                    : service.WorkOverlapPreview(new(PolicyFixture.Element(brief["brief"]!)));
                Assert.Contains(cleanAssignment.Id, overlap.Json.GetRawText(), StringComparison.Ordinal);
                Assert.DoesNotContain(outsideAssignment.Id, overlap.Json.GetRawText(), StringComparison.Ordinal);
                break;
        }
    }

    [Fact]
    public void ExactGoalViewsStillRefuseTheWithheldGoal()
    {
        using var fixture = new FlowFixture();
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(fixture.Goal), "fixture");
        using IDisposable mcp = service.ForMcpRequest();
        Assert.Throws<McpExposureRefusal>(() => service.Goal(fixture.Goal.Id));
        Assert.Throws<McpExposureRefusal>(() => service.GoalDue(fixture.Goal.Id));
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void AnInvalidDueTimeReturnsAProblemBeforeReadingTheGoal()
    {
        using var fixture = new FlowFixture();
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        service.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(fixture.Goal), "fixture");
        using IDisposable mcp = service.ForMcpRequest();

        GoalDueResponse due = Assert.IsType<GoalDueResponse>(service.GoalDue(fixture.Goal.Id, "yesterday"));

        Assert.Equal("vericairn.due/1", due.Json.GetProperty("format").GetString());
        Assert.Contains("not a UTC timestamp", due.Json.GetProperty("problem").GetString(), StringComparison.Ordinal);
        JsonElement goal = due.Json.GetProperty("goal");
        Assert.Equal(fixture.Goal.Id, goal.GetProperty("id").GetString());
        Assert.False(goal.TryGetProperty("title", out _));
    }

    private static RecordEnvelope Ask(FlowFixture fixture, string question, bool builder) =>
        fixture.Add("ask", new JsonObject
        {
            ["to"] = fixture.Estate.OperatorId, ["question"] = question, ["recommendation"] = "Wait.",
            ["consequence"] = "The work waits.", ["state"] = "open",
        }, builder: builder);

    private static JsonObject Part(string summary) =>
        new() { ["name"] = "Fixture", ["slug"] = "fixture", ["summary"] = summary };

    private static string StoreBasis(EstateService service, bool copied)
    {
        PolicyResponse policies = service.Policies() with { Text = Outside };
        IReadOnlyList<RecordEnvelope> records = PolicyBasis.Recorded(service.Session.Load()).Records;
        var evidence = new ReleaseBasisEvidence(copied ? "vericairn.release-basis/1" : "vericairn.release-basis/2",
            policies.Basis, records.Select(record => copied ? JsonSerializer.SerializeToElement(record, ProtocolJson.Options)
                : JsonSerializer.SerializeToElement(new { record.Type, record.Id, Hash = record.ComputedHash }, ProtocolJson.Options)).ToArray(),
            [], [], policies, [Outside], []);
        return service.Session.Objects.Put(JsonSerializer.SerializeToUtf8Bytes(evidence, ProtocolJson.Options));
    }
}
