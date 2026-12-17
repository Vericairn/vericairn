// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorBatchRefusalTests
{
    [Theory]
    [InlineData("answer", "decision")]
    [InlineData("close", "acceptance")]
    public void BatchAndListingRefusalsPrintAllFindings(string command, string recordType)
    {
        using var fixture = new OperatorCloseFixture(device: false);
        AdmitSigner(fixture);
        if (command == "answer")
        {
            OperatorAnswerTests.Ask(fixture, "First question?", "Take the first action.");
            OperatorAnswerTests.Ask(fixture, "Second question?", "Take the second action.");
        }
        else
        {
            fixture.Add("STEP-1");
            fixture.Add("STEP-2");
        }
        int count = fixture.Estate.Load().Records.Count;
        Assert.Equal(2, Run("--json").Json.GetProperty("items").GetArrayLength());

        // The journal check refuses the pending two-record write before it stores either record.
        string journals = Directory.CreateDirectory(BatchJournal.Directory(fixture.Api.Session)).FullName;
        for (int i = 0; i < 2; i++)
            File.WriteAllText(Path.Combine(journals, Ulid.NewUlid().Value + ".json"), "{");
        string[] write = ["--all", "--by", fixture.Estate.OperatorId];
        CliHarness.Outcome refusedWrite = Run([.. write, "--json"]);
        Assert.Empty(refusedWrite.Json.GetProperty("written").EnumerateArray());
        FindingDto[] batchFindings = Findings(refusedWrite);
        Assert.Equal(2, batchFindings.Length);
        Assert.All(batchFindings, finding => Assert.Equal("batch.unreadable", finding.Code));
        AssertText(batchFindings, Run(write));
        Assert.Equal(count, fixture.Estate.Load().Records.Count);
        Assert.Empty(fixture.Estate.Load().OfType(recordType));

        string records = Directory.CreateDirectory(Path.Combine(fixture.Estate.Root, "records", "operator-request", fixture.Estate.Operator.At[..7])).FullName;
        string[] malformed = [Ulid.NewUlid().Value + ".json", Ulid.NewUlid().Value + ".json"];
        foreach (string file in malformed)
            File.WriteAllText(Path.Combine(records, file), "{");
        FindingDto[] listingFindings = Findings(Run("--json"));
        foreach (string file in malformed)
            Assert.Contains(listingFindings, finding => finding.Location.EndsWith(file, StringComparison.Ordinal));
        AssertText(listingFindings, Run());
        Assert.Empty(fixture.Estate.Load().OfType(recordType));

        CliHarness.Outcome Run(params string[] args) => CliHarness.RunWithApi(fixture.Api, null,
            ["--estate", fixture.Estate.Root, "operator", command, .. args]);
    }

    [Fact]
    public void ACountingDismissalRefusesAnotherBeforeSigningAndPrintsTheFinding()
    {
        using var fixture = new OperatorCloseFixture(device: false);
        AdmitSigner(fixture);
        RecordEnvelope request = OperatorRequestTests.Request(fixture);
        CliHarness.Outcome written = Run("--json");
        Assert.Equal(CommandContext.Clean, written.Code);
        string path = written.Json.GetProperty("path").GetString()!;
        fixture.Api.KeyStores = [];

        CliHarness.Outcome refused = Run("--json");
        Assert.Equal(CommandContext.Failed, refused.Code);
        JsonElement problem = refused.Json.GetProperty("problem");
        Assert.Equal("conflict", problem.GetProperty("code").GetString());
        var finding = Assert.Single(problem.GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!);
        Assert.Equal(new FindingDto("error", "operator-request.closed", path,
            "The request already has an outcome; a second close is refused."), finding);
        CliHarness.Outcome text = Run();
        Assert.Equal(CommandContext.Failed, text.Code);
        Assert.Contains($"{finding.Code} {finding.Location}: {finding.Message}", text.Out, StringComparison.Ordinal);
        Assert.Single(fixture.Estate.Load().OfType("operator-request-close"));

        CliHarness.Outcome Run(params string[] args) => CliHarness.RunWithApi(fixture.Api, null,
            ["--estate", fixture.Estate.Root, "operator", "dismiss", request.Id, "--by", fixture.Estate.OperatorId,
             "--expected", request.ComputedHash, "--reason", "No longer needed.", .. args]);
    }

    private static void AdmitSigner(OperatorCloseFixture fixture)
    {
        StoreSigner signer = fixture.Estate.AdmitFileSigner();
        fixture.Estate.NameFirstAuthority(Assert.Single(fixture.Estate.Load().OfType("admission")).Id);
        fixture.Api.KeyStores = [signer.Store];
    }

    [Fact]
    public void ARefusedDocumentCreationReportsEveryJournalFinding()
    {
        using var fixture = new OperatorCloseFixture(device: false);
        AdmitSigner(fixture);
        string journals = Directory.CreateDirectory(BatchJournal.Directory(fixture.Api.Session)).FullName;
        string[] ids = [Ulid.NewUlid().Value, Ulid.NewUlid().Value];
        foreach (string id in ids)
            File.WriteAllText(Path.Combine(journals, id + ".json"), "{");

        CliHarness.Outcome json = Run("--json");
        Assert.Equal(CommandContext.Failed, json.Code);
        var findings = json.Json.GetProperty("problem").GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!;
        Assert.Equal(ids.Length, findings.Length);
        Assert.All(ids, id => Assert.Contains(findings, finding => finding.Code == "batch.unreadable"
            && (finding.Location == "batch-journal:" + id || finding.Location.EndsWith(id + ".json", StringComparison.Ordinal))));
        CliHarness.Outcome text = Run();
        Assert.Equal(json.Code, text.Code);
        Assert.All(findings, finding => Assert.Contains(
            $"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}", text.Out, StringComparison.Ordinal));
        Assert.Empty(fixture.Estate.Load().OfType("living-document"));
        Assert.False(File.Exists(Path.Combine(fixture.Estate.Root, "design", "example.md")));

        CliHarness.Outcome Run(params string[] args) => CliHarness.RunWithApi(fixture.Api, null,
            ["--estate", fixture.Estate.Root, "docs", "new", "vericairn.estate/design-document", "design/example.md",
             "--version", "1.0.0", "--by", fixture.Estate.OperatorId, "--title", "Example", .. args]);
    }

    private static FindingDto[] Findings(CliHarness.Outcome refused)
    {
        Assert.Equal(CommandContext.HasErrors, refused.Code);
        return refused.Json.GetProperty("problem").GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options)!;
    }

    private static void AssertText(IReadOnlyList<FindingDto> findings, CliHarness.Outcome refused)
    {
        Assert.Equal(CommandContext.HasErrors, refused.Code);
        foreach (FindingDto finding in findings)
            Assert.Contains($"{finding.Code} {finding.Location}: {finding.Message}", refused.Out, StringComparison.Ordinal);
    }
}
