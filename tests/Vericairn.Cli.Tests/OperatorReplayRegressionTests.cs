// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorReplayRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFalseDismissalOfferInTheSavedListingCannotBecomeASigningReplay(bool all)
    {
        using var fixture = new OperatorCloseFixture();
        fixture.Add("STEP-1");
        fixture.Add("STEP-2");
        string by = fixture.Estate.OperatorId;
        string path = Path.Combine(fixture.Estate.Root, "dismissal offer.json");
        JsonObject listing = JsonNode.Parse(Run(fixture, "act", "--ready", "--by", by, "--json").Out)!.AsObject();
        listing["items"]!.AsArray().OfType<JsonObject>()
            .Single(item => item["id"]!.GetValue<string>() == "close:STEP-1")["dismissable"] = true;
        File.WriteAllText(path, listing.ToJsonString());
        int before = fixture.Estate.Load().Records.Count;

        CliHarness.Outcome refused = Run(fixture, "act", ["--ready", "--by", by, "--from", path,
            "--dismiss", "close:STEP-1=Operator chose this reason.", all ? "--all" : "--all=false"]);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains("Item close:STEP-1 is not a request", refused.Err, StringComparison.Ordinal);
        Assert.Contains("Choose again from the fresh listing.", refused.Err, StringComparison.Ordinal);
        AssertOnlySave(refused);
        Assert.Equal(before, fixture.Estate.Load().Records.Count);
    }

    [Fact]
    public void APreviouslyReadyCloseSelectionNamesTheLiveReviewAndItsClearance()
    {
        using var fixture = new OperatorCloseFixture();
        var step = fixture.Add("STEP-1");
        string path = Path.Combine(fixture.Estate.Root, "prior closing.json");
        string original = Run(fixture, "close", "--json").Out;
        File.WriteAllText(path, original);
        RecordEnvelope review = fixture.Review(step.Result, outcome: "findings", supersedes: step.Review.Id);
        int before = fixture.Estate.Load().Records.Count;

        CliHarness.Outcome refused = Run(fixture, "close", "--from", path, "--select", "close:step-1", "--by", fixture.Estate.OperatorId);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains("close:step-1 is held", refused.Err, StringComparison.Ordinal);
        Assert.Contains("review " + review.Id, refused.Err, StringComparison.Ordinal);
        Assert.Contains("A passing revision of that review", refused.Err, StringComparison.Ordinal);
        Assert.Contains("Choose again from the fresh listing.", refused.Err, StringComparison.Ordinal);
        AssertOnlySave(refused);
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(before, fixture.Estate.Load().Records.Count);
    }

    [Theory]
    [InlineData("act")]
    [InlineData("close")]
    public void AnExplicitOutputDoesNotReplaceAnExistingListingOfTheSameKind(string verb)
    {
        using var fixture = new OperatorCloseFixture();
        fixture.Add("STEP-1");
        string[] ready = verb == "act" ? ["--ready"] : [];
        string path = Path.Combine(fixture.Estate.Root, "existing listing.json");
        string original = Run(fixture, verb, [.. ready, "--json"]).Out;
        File.WriteAllText(path, original);
        fixture.Add("STEP-2");

        CliHarness.Outcome refused = Run(fixture, verb, [.. ready, "--out", path]);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains("Choose a new writable filename for --out.", refused.Err, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("act", "missing")]
    [InlineData("act", "invalid")]
    [InlineData("act", "stdin")]
    [InlineData("close", "missing")]
    [InlineData("close", "invalid")]
    [InlineData("close", "stdin")]
    public async Task AnUnavailableRuntimeStillAsksForTheOriginalListing(string verb, string input)
    {
        using var fixture = new OperatorCloseFixture();
        // IsEstate still recognizes the manifest path, but the runtime cannot read the manifest.
        File.WriteAllText(Path.Combine(fixture.Estate.Root, "estate", "manifest.json"), "{");
        string path = input == "stdin" ? "-" : Path.Combine(fixture.Estate.Root, "unreadable.json");
        if (input == "invalid") File.WriteAllText(path, "[");
        string[] ready = verb == "act" ? ["--ready"] : [];
        string[] args = ["--embedded", "--estate", fixture.Estate.Root, "operator", verb, .. ready,
            "--from", path, "--select", "STEP-1", "--by", fixture.Estate.OperatorId];

        CliHarness.Outcome refused = input == "stdin"
            ? await OperatorNativeCommandLineTests.RunCli(fixture.Estate.Root, args, "[")
            : CliHarness.Run(args);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains("Could not read the operator listing", refused.Err, StringComparison.Ordinal);
        Assert.Contains(input == "stdin" ? "Supply the exact original listing on standard input"
            : "Supply a readable UTF-8 JSON listing with --from", refused.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Run: ", refused.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("\nthen:", refused.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("act", false)]
    [InlineData("act", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    public void AnOccupiedOutputStillNeedsANewNameWhenTheRuntimeCannotOpen(string verb, bool selected)
    {
        using var fixture = new OperatorCloseFixture();
        string path = Path.Combine(fixture.Estate.Root, "occupied.json");
        File.WriteAllText(path, "Keep these bytes.");
        File.WriteAllText(Path.Combine(fixture.Estate.Root, "estate", "manifest.json"), "{");
        string[] ready = verb == "act" ? ["--ready"] : [];
        string[] choice = selected ? ["--select", "STEP-1", "--by", fixture.Estate.OperatorId] : [];

        CliHarness.Outcome refused = CliHarness.Run(["--embedded", "--estate", fixture.Estate.Root, "operator", verb,
            .. ready, .. choice, "--out", path]);

        Assert.NotEqual(0, refused.Code);
        Assert.Contains("Choose a new writable filename for --out.", refused.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Run: ", refused.Err, StringComparison.Ordinal);
        Assert.Equal("Keep these bytes.", File.ReadAllText(path));
    }

    private static void AssertOnlySave(CliHarness.Outcome refused)
    {
        string run = Assert.Single(refused.Err.ReplaceLineEndings("\n").Split('\n'),
            line => line.StartsWith("Run: ", StringComparison.Ordinal));
        Assert.Contains("--out=", run, StringComparison.Ordinal);
        Assert.DoesNotMatch(@" --(?:all|select|skip|dismiss|from)(?:[ =]|$)", run);
        Assert.DoesNotContain("\nthen:", refused.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("\n or:", refused.Err, StringComparison.Ordinal);
    }

    private static CliHarness.Outcome Run(OperatorCloseFixture fixture, string verb, params string[] args) =>
        CliHarness.RunWithApi(fixture.Api, null, ["--estate", fixture.Estate.Root, "operator", verb, .. args]);
}
