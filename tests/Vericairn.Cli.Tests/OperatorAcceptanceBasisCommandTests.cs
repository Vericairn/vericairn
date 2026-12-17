// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorAcceptanceBasisCommandTests
{
    private const string Key = "STEP-1";
    private static readonly string[] ActOptions = ["--ready"];

    public OperatorAcceptanceBasisCommandTests() => _ = CliHarness.BuiltExecutable;

    [Theory]
    [InlineData("act", true)]
    [InlineData("close", true)]
    [InlineData("close", false)]
    public void OutsideDerivedResultIsAcceptedOnTheOperatorsRenderedReviews(string command, bool saved)
    {
        using var fixture = new OperatorCloseFixture();
        RecordEnvelope result = OutsideResult(fixture);
        RecordEnvelope reviewer = AddReviewerReview(fixture, result);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Api, "desktop", charterPresence: null);
        fixture.Api.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(desktop.Device, device);
            Assert.Contains(result.ComputedHash, rendering, StringComparison.Ordinal);
            return true;
        };

        RecordWritten first = RenderedReview(fixture, result, "Reviewed the exact result.");
        RecordWritten second = RenderedReview(fixture, result, "Reviewed the exact result again.");
        fixture.Api.RenderedCutReview = null;

        CliHarness.Outcome listing = Run(fixture, command, "--json");
        Assert.True(listing.Code == 0, listing.Out + listing.Err);
        JsonElement item = Assert.Single(listing.Json.GetProperty("items").EnumerateArray());
        string[] cuts = [.. new[] { first.Id, second.Id }.Order(StringComparer.Ordinal)];
        Assert.Equal(cuts, item.GetProperty(command == "act" ? "basis" : "reviews").EnumerateArray()
            .Select(review => review.GetProperty("id").GetString()).Order(StringComparer.Ordinal));
        string[] from = saved ? ["--from", Save(fixture, listing)] : [];

        // The reviewer changed their assessment after the listing was read. The passing cuts still pin the same basis.
        if (saved) AddReviewerReview(fixture, result, reviewer);

        CliHarness.Outcome outcome = Run(fixture, command, ["--select", Key, "--by", fixture.Estate.OperatorId, "--json", .. from]);

        Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
        RecordEnvelope acceptance = Assert.Single(fixture.Estate.Load().OfType("acceptance"));
        Assert.Equal(result.Reference, acceptance.Subject);
        Assert.Equal(cuts, acceptance.Body.GetProperty("basis").EnumerateArray().Select(id => id.GetString()));
    }

    [Theory]
    [InlineData("act", true)]
    [InlineData("close", true)]
    [InlineData("close", false)]
    public void OutsideDerivedResultWithPassingReviewsStillRequiresAnOperatorsRenderedReview(string command, bool saved)
    {
        using var fixture = new OperatorCloseFixture();
        RecordEnvelope result = OutsideResult(fixture);
        AddReviewerReview(fixture, result);
        int before = fixture.Estate.Load().Records.Count;
        fixture.Api.BeforeSigningRecord = () => Assert.Fail("A missing rendered review must refuse before signing.");

        CliHarness.Outcome listing = Run(fixture, command, "--json");
        Assert.True(listing.Code == 0, listing.Out + listing.Err);
        Assert.Empty(listing.Json.GetProperty("items").EnumerateArray());
        JsonElement held = Assert.Single(listing.Json.GetProperty("held").EnumerateArray());
        Assert.Equal(result.Id, held.GetProperty("subject").GetProperty("id").GetString());
        Assert.Contains("rendered review", held.GetProperty("reason").GetString(), StringComparison.OrdinalIgnoreCase);
        string[] from = saved ? ["--from", Save(fixture, listing)] : [];

        CliHarness.Outcome outcome = Run(fixture, command, ["--select", Key, "--by", fixture.Estate.OperatorId, "--json", .. from]);

        Assert.Equal(1, outcome.Code);
        Assert.False(outcome.Json.GetProperty("ok").GetBoolean());
        Assert.Empty(outcome.Json.GetProperty("written").EnumerateArray());
        Assert.Empty(fixture.Estate.Load().OfType("acceptance"));
        Assert.Equal(before, fixture.Estate.Load().Records.Count);
    }

    private static RecordEnvelope OutsideResult(OperatorCloseFixture fixture)
    {
        RecordEnvelope result = fixture.Add(Key).Result;
        fixture.Api.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(result), "observed");
        return result;
    }

    private static RecordEnvelope AddReviewerReview(OperatorCloseFixture fixture, RecordEnvelope result, RecordEnvelope? previous = null)
    {
        string by = previous?.By ?? fixture.Estate.Add("principal", fixture.Estate.OperatorId,
            """{"kind":"agent","name":"Test Reviewer","roles":["reviewer"],"agent":{"vendor":"Example","product":"Example Agent"}}""").Id;
        return fixture.Estate.Add("review", by,
            ReviewBody("independent-agent", previous is null ? "Inspected the result." : "Inspected the result again.").GetRawText(),
            result.Reference, previous?.Id);
    }

    private static RecordWritten RenderedReview(OperatorCloseFixture fixture, RecordEnvelope result, string summary)
    {
        WriteOutcome review = fixture.Api.NewRecord(new("review", fixture.Estate.OperatorId, ReviewBody("operator", summary),
            $"result:{result.Id}:{result.ComputedHash}"));
        Assert.True(review.Ok, review.Problem?.Message);
        return Assert.IsType<RecordWritten>(review.Written);
    }

    private static JsonElement ReviewBody(string independence, string summary) =>
        JsonSerializer.SerializeToElement(new { independence, outcome = "pass", summary, findings = Array.Empty<string>() });

    private static string Save(OperatorCloseFixture fixture, CliHarness.Outcome listing) =>
        CliHarness.WriteJson(fixture.Estate.Root, "listing.json", listing.Out);

    private static CliHarness.Outcome Run(OperatorCloseFixture fixture, string command, params string[] arguments) =>
        CliHarness.RunWithApi(fixture.Api, null,
            ["--estate", fixture.Estate.Root, "operator", command, .. (command == "act" ? ActOptions : []), .. arguments]);
}
