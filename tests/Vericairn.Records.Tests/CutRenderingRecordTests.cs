// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed class CutRenderingRecordTests
{
    [Theory]
    [InlineData("review")]
    [InlineData("acceptance")]
    [InlineData("decision")]
    [InlineData("possibility")]
    [InlineData("operator-request-close")]
    public void AFormatThreeCutCanCarryTheRenderingHash(string type)
    {
        using var fixture = new PolicyFixture();
        string hash = ContentHash.Sha256("Presented text."u8);
        RecordEnvelope cut = Add(fixture, type, hash);

        EstateModel model = fixture.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        RecordEnvelope saved = model.ById[cut.Id];
        Assert.Equal(hash, EstateModel.BodyString(saved, "renderedHash"));
        string text = RecordCompanionTests.Text(RecordCompanionTests.Render([DocumentSourceSnapshot.Record(saved)]));
        Assert.Contains(hash, WebUtility.HtmlDecode(text), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("acceptance")]
    [InlineData("decision")]
    [InlineData("possibility")]
    [InlineData("operator-request-close")]
    public void ARenderingHashMustBeSha256(string type)
    {
        using var fixture = new PolicyFixture();
        Add(fixture, type, "The text that was presented.");

        Assert.Contains(fixture.Estate.Load().Findings, f => f.Code == "body.hash"
            && f.Location.EndsWith("#body.renderedHash", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnAdoptingPossibilityRevisionCanCarryTheRenderingHash(bool adopted)
    {
        using var fixture = new PolicyFixture();
        JsonObject body = Possibility();
        body["renderedHash"] = ContentHash.Sha256("Presented text."u8);
        if (adopted)
        {
            body["disposition"] = "adopted";
            body["reason"] = "Proceed with the plan.";
            body["adoptedAs"] = PolicyFixture.Ref(fixture.Decision);
        }

        fixture.Add("possibility", body);
        Assert.Contains(fixture.Estate.Load().Findings, f => f.Code == "possibility.rendered-hash");
    }

    internal static PolicyFixture RecordedFixture()
    {
        var fixture = new PolicyFixture();
        RecordEnvelope work = OperatorRequestTests.Work(fixture.Estate);
        string hash = ContentHash.Sha256("Presented text."u8);
        foreach (string type in new[] { "review", "acceptance", "decision", "possibility", "operator-request-close" })
            Add(fixture, type, hash, work);
        return fixture;
    }

    private static RecordEnvelope Add(PolicyFixture fixture, string type, string hash, RecordEnvelope? work = null)
    {
        RecordReference? subject = null;
        string? supersedes = null;
        JsonObject body;
        switch (type)
        {
            case "review":
                subject = (work ?? OperatorRequestTests.Work(fixture.Estate)).Reference;
                body = new() { ["independence"] = "self", ["outcome"] = "pass", ["summary"] = "Review the order.", ["findings"] = new JsonArray() };
                break;
            case "acceptance":
                subject = (work ?? OperatorRequestTests.Work(fixture.Estate)).Reference;
                body = new() { ["statement"] = "Accept the order.", ["basis"] = new JsonArray(), ["self"] = true };
                break;
            case "decision":
                body = fixture.DecisionBody();
                break;
            case "possibility":
                body = Possibility();
                supersedes = fixture.Add("possibility", body, builder: true).Id;
                body["disposition"] = "adopted";
                body["reason"] = "Proceed with the plan.";
                body["adoptedAs"] = PolicyFixture.Ref(fixture.Decision);
                break;
            case "operator-request-close":
                RecordEnvelope request = fixture.Add("operator-request", OperatorRequestTests.Body(fixture.Estate),
                    builder: true, subject: (work ?? OperatorRequestTests.Work(fixture.Estate)).Reference);
                subject = request.Reference;
                body = new() { ["outcome"] = "done" };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }

        body["renderedHash"] = hash;
        return fixture.Add(type, body, subject: subject, supersedes: supersedes);
    }

    private static JsonObject Possibility() => new()
    {
        ["title"] = "Possible work", ["idea"] = "Review the plan.", ["origin"] = "The project meeting.", ["disposition"] = "open",
    };
}
