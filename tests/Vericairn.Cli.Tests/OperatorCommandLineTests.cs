// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Cli;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>
/// FIX-202 (0.9.6): operator act accepts a work-order key for its close item, operator act --ready and operator close list held items
/// apart with what holds each, and every refusal prints the exact command that would work. Each printed command is run here and works.
/// </summary>
[Collection("cli")]
public sealed class OperatorCommandLineTests
{
    public OperatorCommandLineTests() => _ = CliHarness.BuiltExecutable;

    [Theory]
    [InlineData("no-ready")]
    [InlineData("all-and-select")]
    [InlineData("twice")]
    [InlineData("no-operator")]
    [InlineData("held")]
    [InlineData("written-differently")]
    [InlineData("dismiss-not-request")]
    [InlineData("select-and-skip")]
    [InlineData("from-without-choice")]
    public void EachActRefusalPrintsTheExactCommandThatWouldWorkAndItDoes(string form)
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        var held = f.Add("HELD", reviewOutcome: "findings");
        RecordEnvelope request = OperatorActTests.Request(f, "action");
        string listing = Save(f);
        string op = f.Estate.OperatorId;
        string act = $"{Prefix(f)} operator act --ready --by {op} --from {OperatorCommandLines.Quote(listing)}";
        (string[] Arguments, int Code, string Message, string Run, string? Alternative, int Accepted) Case() => form switch
        {
            "no-ready" => (["--select", "STEP-1", "--by", op, "--from", listing], 2, "operator act needs --ready", act + " --select close:STEP-1", null, 1),
            "all-and-select" => (["--ready", "--all", "--select", "close:STEP-1", "--by", op, "--from", listing], 2, "Use either --select or --all.", act + " --all", act + " --select close:STEP-1", 1),
            "twice" => (["--ready", "--select", "STEP-1", "--select", "close:STEP-1", "--by", op, "--from", listing], 2, "Name each item once", act + " --select close:STEP-1", null, 1),
            "no-operator" => (["--ready", "--select", "close:STEP-1", "--from", listing], 2, "An act requires --by <operator>", act + " --select close:STEP-1", null, 1),
            "held" => (["--ready", "--select", "close:HELD", "--select", "step-1", "--by", op, "--from", listing], 1,
                $"close:HELD is held, not offered. Every current review of this exact result must pass, and review {held.Review.Id} by {held.Review.By} has outcome findings.",
                act + " --select close:STEP-1", null, 1),
            "written-differently" => (["--ready", "--select", "Close:Step-1", "--by", op, "--from", listing], 1, "Close:Step-1 is not an item id here; close:STEP-1 is.", act + " --select close:STEP-1", null, 1),
            "dismiss-not-request" => (["--ready", "--all", "--dismiss", "close:STEP-1=Not this.", "--by", op, "--from", listing], 1, "Item close:STEP-1 is not a request", act + " --all --skip close:STEP-1", null, 0),
            "select-and-skip" => (["--ready", "--select", "close:STEP-1", "--skip", "request:" + request.Id, "--by", op, "--from", listing], 2, "--skip leaves items waiting from --all",
                act + " --select close:STEP-1", act + " --all --skip request:" + request.Id, 1),
            _ => (["--ready", "--by", op, "--from", listing], 2, "Use --from with a choice.", $"{Prefix(f)} operator act --ready --by {op}", act + " --select <item>", 0),
        };
        var (arguments, code, message, run, alternative, accepted) = Case();
        int before = f.Estate.Load().Records.Count;

        CliHarness.Outcome refused = Act(f, arguments);

        Assert.Equal(code, refused.Code);
        Assert.Contains(message, refused.Err, StringComparison.Ordinal);
        Assert.Equal(run, FirstRun(refused.Err));
        if (alternative is not null) Assert.Contains("\n or: " + alternative, refused.Err, StringComparison.Ordinal);
        if (form == "held") Assert.Contains($"Ready items: close:STEP-1, request:{request.Id}. Nothing was written.", refused.Err, StringComparison.Ordinal);
        Assert.Equal(before, f.Estate.Load().Records.Count);
        CliHarness.Outcome ran = Execute(f, run);
        Assert.True(ran.Code == 0, ran.Out + ran.Err);
        Assert.Equal(accepted, f.Estate.Load().OfType("acceptance").Count(a => a.Subject?.Id == step.Result.Id));
        Assert.DoesNotContain(f.Estate.Load().OfType("acceptance"), a => a.Subject?.Id == held.Result.Id);
    }

    [Fact]
    public void TheMistakenFormFromTheOperatorsActIsAnsweredWithTheFormThatWorks()
    {
        // December 10, 2026: operator act without --ready, naming the work-order key. The refusal names --ready and the close item.
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");

        CliHarness.Outcome refused = Act(f, "--select", "STEP-1", "--by", f.Estate.OperatorId);

        Assert.Equal(2, refused.Code);
        Assert.Contains("error: operator act needs --ready", refused.Err, StringComparison.Ordinal);
        Assert.Contains($"{Prefix(f)} operator act --ready --by {f.Estate.OperatorId}", refused.Err, StringComparison.Ordinal);
        Assert.Contains(" --select close:STEP-1", refused.Err, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        // With --ready the key alone names the close item.
        Assert.Equal(0, Act(f, "--ready", "--select", "step-1", "--by", f.Estate.OperatorId, "--from", Save(f)).Code);
        Assert.Single(f.Estate.Load().OfType("acceptance"));
    }

    [Fact]
    public void AListingForAPrincipalWhoIsNoOperatorNamesTheRootOperatorsCommand()
    {
        using var f = new OperatorCloseFixture(device: false);
        f.Add("STEP-1");

        CliHarness.Outcome denied = Act(f, "--ready", "--by", f.Estate.BuilderId);

        Assert.Equal(1, denied.Code);
        Assert.Contains("Only an operator performs an operator's act.", CliHarness.Unfold(denied.Err), StringComparison.Ordinal);
        Assert.Equal($"{Prefix(f)} operator act --ready --by {f.Estate.OperatorId}", FirstRun(denied.Err));
        CliHarness.Outcome listed = Execute(f, FirstRun(denied.Err));
        Assert.Equal(0, listed.Code);
        Assert.Contains("close:STEP-1  [close] STEP-1 result", listed.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void TheActListingShowsHeldItemsApartAndTheCommandsThatActOnIt()
    {
        using var f = new OperatorCloseFixture(device: false);
        f.Add("STEP-1");
        var held = f.Add("HELD", reviewOutcome: "findings");
        string op = f.Estate.OperatorId;

        CliHarness.Outcome human = Act(f, "--ready");

        Assert.Equal(0, human.Code);
        Assert.Contains($"Ready for {op}: 1 item\nclose:STEP-1  [close] STEP-1 result", human.Out, StringComparison.Ordinal);
        Assert.Contains($"Held for {op}: 1 item not offered until what holds it clears\nclose:HELD  [close] HELD result  held: review\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"  Subject: result {held.Result.Id} at {held.Result.ComputedHash}\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"  Held by review {held.Review.Id} at {held.Review.ComputedHash} by {held.Review.By}: findings, operator, of {held.Result.ComputedHash}\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"  Why: Every current review of this exact result must pass, and review {held.Review.Id} by {held.Review.By} has outcome findings.\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"  Clears: A passing revision of that review that supersedes it, with any remaining remarks as info findings, clears it: vericairn records new review --by {held.Review.By} --subject result:{held.Result.Id}:{held.Result.ComputedHash} --supersedes {held.Review.Id} --expected {held.Result.ComputedHash} --body <review.json>\n"
            + "          A corrected result that supersedes this one clears it too, once every current review of it passes.\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"Sign from this listing: {Prefix(f)} operator act --ready --by {op} --json > listing.json\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"  then: {Prefix(f)} operator act --ready --by {op} --from listing.json --select close:STEP-1\n", human.Out, StringComparison.Ordinal);
        Assert.Contains($"  or, confirming in a terminal: {Prefix(f)} operator act --ready --by {op} --select close:STEP-1\n", human.Out, StringComparison.Ordinal);
        CliHarness.Outcome json = Act(f, "--ready", "--json");
        Assert.Equal(["close:STEP-1"], json.Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()));
        var listed = Assert.Single(json.Json.GetProperty("held").EnumerateArray());
        Assert.Equal(("close:HELD", "HELD", "review", held.Result.Id), (listed.GetProperty("id").GetString(), listed.GetProperty("key").GetString(), listed.GetProperty("hold").GetString(),
            listed.GetProperty("subject").GetProperty("id").GetString()));
        Assert.Equal(held.Review.Id, Assert.Single(listed.GetProperty("reviews").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    public void AnActOnAListingThatChangedPrintsHowToReadItAgainAndActFromIt()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        string listing = Save(f);
        string op = f.Estate.OperatorId;
        f.Review(step.Result, supersedes: step.Review.Id);

        CliHarness.Outcome refused = Act(f, "--ready", "--select", "STEP-1", "--by", op, "--from", listing);

        Assert.Equal(1, refused.Code);
        string save = $"{Prefix(f)} operator act --ready --by {op} --json";
        string then = $"{Prefix(f)} operator act --ready --by {op} --from {OperatorCommandLines.Quote(listing)} --select close:STEP-1";
        Assert.Contains($"\nRun: {save} > {OperatorCommandLines.Quote(listing)}\nthen: {then}", refused.Err, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
        // Both commands, in order, carry out the act on the listing read again.
        CliHarness.Outcome read = Execute(f, save);
        Assert.Equal(0, read.Code);
        File.WriteAllText(listing, read.Out);
        Assert.Equal(0, Execute(f, then).Code);
        Assert.Equal(step.Result.Id, Assert.Single(f.Estate.Load().OfType("acceptance")).Subject!.Id);
    }

    [Fact]
    public void CloseListsHeldStepsApartAcceptsTheActsItemIdAndEachRefusalPrintsTheCommandThatWorks()
    {
        using var f = new OperatorCloseFixture();
        var step = f.Add("STEP-1");
        var held = f.Add("HELD", reviewOutcome: "findings");
        string op = f.Estate.OperatorId;
        string run = $"{Prefix(f)} operator close --select STEP-1 --by {op}";

        CliHarness.Outcome listed = Close(f);
        Assert.Equal(0, listed.Code);
        Assert.Contains("Held: 1 item not offered until what holds it clears\nclose:HELD  [close] HELD result  held: review\n", listed.Out, StringComparison.Ordinal);
        Assert.Contains($"  Why: Every current review of this exact result must pass, and review {held.Review.Id} by {held.Review.By} has outcome findings.\n", listed.Out, StringComparison.Ordinal);
        Assert.Contains($"Close: {Prefix(f)} operator close --select STEP-1 --by <operator-id>\n", listed.Out, StringComparison.Ordinal);
        Assert.Equal("HELD", Assert.Single(Close(f, "--json").Json.GetProperty("held").EnumerateArray()).GetProperty("key").GetString());

        CliHarness.Outcome refused = Close(f, "--select", "HELD", "--select", "close:step-1", "--by", op);
        Assert.Equal(1, refused.Code);
        Assert.Contains($"HELD is held, not offered. Every current review of this exact result must pass, and review {held.Review.Id}", refused.Err, StringComparison.Ordinal);
        Assert.Contains("Ready to close: STEP-1. Nothing was written.", refused.Err, StringComparison.Ordinal);
        Assert.Equal(run, FirstRun(refused.Err));
        CliHarness.Outcome anonymous = Close(f, "--select", "STEP-1");
        Assert.Equal(2, anonymous.Code);
        Assert.Contains("A selection requires --by <operator>", anonymous.Err, StringComparison.Ordinal);
        Assert.Equal(run, FirstRun(anonymous.Err));
        CliHarness.Outcome both = Close(f, "--all", "--select", "STEP-1", "--by", op);
        Assert.Equal(2, both.Code);
        Assert.Equal($"{Prefix(f)} operator close --all --by {op}", FirstRun(both.Err));
        Assert.Contains("\n or: " + run, both.Err, StringComparison.Ordinal);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));

        Assert.Equal(0, Execute(f, run).Code);
        Assert.Equal(step.Result.Id, Assert.Single(f.Estate.Load().OfType("acceptance")).Subject!.Id);
    }

    private static string Prefix(OperatorCloseFixture f) => "vericairn --estate " + OperatorCommandLines.Quote(f.Estate.Root);

    // The command after the first "Run: ".
    private static string FirstRun(string error)
    {
        string line = Assert.Single(error.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), l => l.StartsWith("Run: ", StringComparison.Ordinal));
        return line["Run: ".Length..];
    }

    // Runs a printed command line, its double-quoted words unquoted as a shell would.
    private static CliHarness.Outcome Execute(OperatorCloseFixture f, string command)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, started = false;
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (quoted && c == '\\' && i + 1 < command.Length && command[i + 1] == '"') { word.Append('"'); i++; started = true; }
            else if (c == '"') { quoted = !quoted; started = true; }
            else if (c == ' ' && !quoted) { if (started) words.Add(word.ToString()); word.Clear(); started = false; }
            else { word.Append(c); started = true; }
        }

        if (started) words.Add(word.ToString());
        Assert.Equal("vericairn", words[0]);
        return CliHarness.RunWithApi(f.Api, null, [.. words.Skip(1)]);
    }

    // The listing the operator read, saved as operator act --ready --json writes it.
    private static string Save(OperatorCloseFixture f)
    {
        string path = Path.Combine(f.Estate.Root, "listing-" + Records.Identity.Ulid.NewUlid().Value + ".json");
        CliHarness.Outcome listed = Act(f, "--ready", "--by", f.Estate.OperatorId, "--json");
        Assert.Equal(0, listed.Code);
        File.WriteAllText(path, listed.Out);
        return path;
    }

    private static CliHarness.Outcome Act(OperatorCloseFixture fixture, params string[] arguments) =>
        CliHarness.RunWithApi(fixture.Api, null, ["--estate", fixture.Estate.Root, "operator", "act", .. arguments]);

    private static CliHarness.Outcome Close(OperatorCloseFixture fixture, params string[] arguments) =>
        CliHarness.RunWithApi(fixture.Api, null, ["--estate", fixture.Estate.Root, "operator", "close", .. arguments]);
}
