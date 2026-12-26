// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>What the command line itself prints for a release that 0.9.6 held for review: one next step, and no request to reconcile it.</summary>
[Collection("cli")]
public sealed class ReleaseEarlierHoldCommandTests
{
    [Theory]
    [InlineData("open")]
    [InlineData("answered")]
    [InlineData("canceled")]
    [InlineData("at the last check")]
    public void EveryReleaseCommandGivesTheOneAnswerAndNoReconciliationCommand(string state)
    {
        CliHarness.EnsureHome();
        using var fixture = new GitHubProductReleaseProofTests.Fixture(recordFormat: 3);
        RecordEnvelope held = fixture.StoreHistoricalHold(state);
        fixture.Reopen();
        var before = fixture.RecordPins();
        string[] observe = ["release", "observe", "--version", "1.0.0", "--product", fixture.Submit.Product, "--by", fixture.Observe.By];
        string[] submit = ["release", "submit", "--version", "1.0.0", "--product", fixture.Submit.Product, "--by", fixture.Observe.By, "--commit", fixture.Submit.Commit!,
            "--expected", fixture.Submit.Expected!, "--ref", fixture.Submit.Ref!];

        foreach (string[] command in new string[][]
        {
            submit, [.. submit, "--reconciliation", "The notes are reviewed."], [.. submit, "--check"],
            observe, [.. observe, "--check"], [.. observe, "--resume", held.Id], [.. observe, "--cancel", "It never left."], [.. observe, "--reconcile"],
        })
        {
            CliHarness.Outcome outcome = CliHarness.RunWithApi(fixture.Service, null, ["--estate", fixture.Root, .. command]);

            string words = outcome.Out + outcome.Err;
            Assert.Equal(2, outcome.Code);
            Assert.Contains("Vericairn 0.9.6 held release 1.0.0 for review and sent nothing. Vericairn 0.9.7 and later cannot submit this version. Next: use the next version number.",
                string.Join(' ', words.Replace("runtime: ", "", StringComparison.Ordinal).Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
            Assert.DoesNotContain("reconcil", words, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("possible-dispatch", words, StringComparison.Ordinal);
            Assert.DoesNotContain("Dispatch evidence", words, StringComparison.Ordinal);
        }

        CliHarness.Outcome status = CliHarness.RunWithApi(fixture.Service, null, ["--estate", fixture.Root, "status"]);
        Assert.Equal(0, status.Code);
        Assert.DoesNotContain("reconcile", status.Out, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, fixture.RecordPins());
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Dispatches);
    }
}
