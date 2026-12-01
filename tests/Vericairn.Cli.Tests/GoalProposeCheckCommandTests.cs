// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class GoalProposeCheckCommandTests
{
    [Fact]
    public void CheckPrintsExposureWithoutWritingTheProposal()
    {
        // Give the command the CLI fixture's isolated key and runtime home before opening an estate.
        _ = CliHarness.Run("--help");
        using var estate = new TestEstate(recordFormat: 3);
        int records = estate.Load().ById.Count;
        string[] options = ["--estate", estate.Root, "goal", "propose", "--by", estate.OperatorId,
            "--title", "Inspect the widget", "--objective", "Describe the widget.",
            "--done", """{"evidence":"A guide.","check":"Read it."}""",
            "--budget", "wallMinutes=60", "--budget", "attemptsPerStep=3", "--check"];

        CliHarness.Outcome text = CliHarness.Run(options);
        CliHarness.Outcome json = CliHarness.Run([.. options, "--json"]);

        Assert.Equal(0, text.Code);
        Assert.Contains("Exposure ", text.Out, StringComparison.Ordinal);
        Assert.Equal(0, json.Code);
        Assert.Equal("pass", json.Json.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Empty(json.Json.GetProperty("steps").EnumerateArray());
        Assert.Equal(records, estate.Load().ById.Count);
    }
}
