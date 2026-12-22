// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class HistoryRefusalRenderingTests
{
    private static readonly string[] JsonOption = ["--json"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualCheckpointShowsEveryRefusedJournalWarning(bool json)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate(3);
        var signer = estate.AdmitFileSigner();
        estate.NameFirstAuthority(Assert.Single(estate.Load().OfType("admission")).Id);
        using EstateService api = EstateService.Open(estate.Root);
        api.KeyStores = [signer.Store];

        string directory = Directory.CreateDirectory(BatchJournal.Directory(api.Session)).FullName;
        string[] ids = [Ulid.NewUlid().Value, Ulid.NewUlid().Value];
        foreach (string id in ids) File.WriteAllText(Path.Combine(directory, id + ".json"), "{");
        (HistoryCheckpointResponse? plan, Problem? planProblem) = api.HistoryCheckpoint(new(null, Adopt: true, Check: true));
        Assert.Null(planProblem);

        CliHarness.Outcome refused = CliHarness.RunWithApi(api, null,
            ["--estate", estate.Root, "estate", "checkpoint", "--adopt", "--expect-plan", plan!.PlanHash!, "--by", estate.OperatorId, .. json ? JsonOption : []]);

        Assert.Equal(CommandContext.Failed, refused.Code);
        Assert.Contains("unreadable batch journals", refused.Err, StringComparison.Ordinal);
        Assert.Empty(estate.Load().OfType("history-checkpoint"));
        const string message = "The journal contains malformed or truncated JSON.";
        if (json)
        {
            Problem problem = refused.Json.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options)!;
            Assert.Equal("reconcile-required", problem.Code);
            Assert.Equal(2, problem.Findings.Count);
            foreach (string id in ids)
                Assert.Contains(problem.Findings, finding => finding.Severity == "warning" && finding.Code == "batch.unreadable"
                    && finding.Location == "batch-journal:" + id && finding.Message.StartsWith(message, StringComparison.Ordinal));
        }
        else
        {
            foreach (string id in ids)
                Assert.Contains($"WARNING batch.unreadable batch-journal:{id}: {message}", refused.Out, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedWriteShowsTheReceiptAndEveryFinding(bool json)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var context = new CommandContext(stdout, stderr);
        var written = new RecordWritten("records/audit/example.json", Ulid.NewUlid().Value, "sha256:" + new string('a', 64));
        FindingDto[] findings =
        [
            new("warning", "observation.warning", written.Path, "Review the observation."),
            new("info", "observation.context", written.Path + "#body", "Read the original body."),
        ];
        var problem = new Problem("reconcile-required", "The batch stopped after storing its first record.", findings);
        Assert.Equal(CommandContext.Failed, context.ReportOutcome(new WriteOutcome(written, problem), json));
        Assert.Contains(problem.Message, stderr.ToString(), StringComparison.Ordinal);
        if (json)
        {
            using JsonDocument document = JsonDocument.Parse(stdout.ToString());
            JsonElement receipt = document.RootElement;
            Assert.Equal((written.Path, written.Id, written.Hash),
                (receipt.GetProperty("path").GetString(), receipt.GetProperty("id").GetString(), receipt.GetProperty("hash").GetString()));
            Problem reported = receipt.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options)!;
            Assert.Equal(problem.Code, reported.Code);
            Assert.Equal(findings, reported.Findings);
        }
        else
        {
            string text = stdout.ToString();
            Assert.Contains($"{written.Path}  {written.Id}  {written.Hash}", text, StringComparison.Ordinal);
            foreach (FindingDto finding in findings)
                Assert.Contains($"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}", text, StringComparison.Ordinal);
        }
    }
}
