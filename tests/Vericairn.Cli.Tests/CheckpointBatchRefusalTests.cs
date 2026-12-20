// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class CheckpointBatchRefusalTests
{
    private static readonly string[] JsonOption = ["--json"];

    [Theory]
    [InlineData("interval", false)]
    [InlineData("interval", true)]
    [InlineData("upgrade", false)]
    [InlineData("upgrade", true)]
    public void ARefusedTriggeredCheckpointKeepsTheReceiptAndEveryFinding(string trigger, bool json)
    {
        CliHarness.EnsureHome();
        using var fixture = new EstateLineFixture();
        fixture.Follow(version: "0.9.3");
        fixture.Publish("0.9.4");
        var estate = fixture.Estate;
        var signer = estate.AdmitFileSigner();
        estate.NameFirstAuthority(Assert.Single(estate.Load().OfType("admission")).Id);
        using EstateService api = EstateService.Open(estate.Root);
        api.KeyStores = [signer.Store];
        (HistoryCheckpointResponse? plan, Problem? planProblem) = api.HistoryCheckpoint(new(null, Adopt: true, Check: true));
        Assert.Null(planProblem);
        (HistoryCheckpointResponse? adopted, Problem? adoptionProblem) =
            api.HistoryCheckpoint(new(estate.OperatorId, Adopt: true, ExpectPlan: plan!.PlanHash));
        Assert.True(adopted?.Adopted == true, adoptionProblem?.Message);

        bool upgrade = trigger == "upgrade";
        if (!upgrade)
        {
            estate.SetClock(DateTimeOffset.UtcNow.AddDays(-2));
            estate.Add("work-order", estate.OperatorId, HistoryFixture.Order("OLD-1"), signer: signer);
        }

        string? checkpointPath = null;
        string? checkpointHash = null;
        api.BeforeValidatingRecords = records =>
        {
            var checkpoint = records.SingleOrDefault(record => record.Envelope.Type == "history-checkpoint");
            if (checkpoint is null) return;
            checkpointPath = checkpoint.RelativePath;
            checkpointHash = checkpoint.Envelope.ComputedHash;
            // Present the validator with a checkpoint file edited after it was signed, with CRLF in its formatting.
            ReadOnlySpan<byte> hashPrefix = "\n  \"hash\": \"sha256:"u8;
            int hash = checkpoint.Bytes.AsSpan().IndexOf(hashPrefix);
            Assert.True(hash >= 0);
            int digest = hash + hashPrefix.Length;
            checkpoint.Bytes[digest] = checkpoint.Bytes[digest] == '0' ? (byte)'1' : (byte)'0';
            int newline = Array.IndexOf(checkpoint.Bytes, (byte)'\n');
            Assert.Equal((byte)' ', checkpoint.Bytes[newline + 1]);
            checkpoint.Bytes[newline] = (byte)'\r';
            checkpoint.Bytes[newline + 1] = (byte)'\n';
        };
        string[] command = upgrade ? ["estate", "upgrade", "--to", "0.9.4"] :
            ["records", "new", "work-order", "--body", CliHarness.WriteJson(estate.Root, "proposed-order.json", HistoryFixture.Order("NEW-1"))];

        CliHarness.Outcome result = CliHarness.RunWithApi(api, null,
            ["--estate", estate.Root, .. command, "--by", estate.OperatorId, .. json ? JsonOption : []]);

        Assert.True(result.Code == CommandContext.Clean, result.Err);
        Assert.NotNull(checkpointPath);
        var written = Assert.Single(estate.Load().OfType(upgrade ? "migration" : "work-order"),
            record => upgrade || record.Body.GetProperty("key").GetString() == "NEW-1");
        Assert.Single(estate.Load().OfType("history-checkpoint"));

        string mismatch = $"The declared hash does not match the content ({checkpointHash}). The record was edited after it was hashed.";
        const string lineEndings = "Use LF line endings so files are byte-identical on every platform.";
        if (json)
        {
            JsonElement receipt = upgrade ? result.Json.GetProperty("migration") : result.Json;
            Assert.Equal((written.ExpectedPath, written.Id, written.ComputedHash),
                (receipt.GetProperty("path").GetString(), receipt.GetProperty("id").GetString(), receipt.GetProperty("hash").GetString()));
            JsonElement checkpoint = result.Json.GetProperty("checkpoint");
            Assert.Equal(trigger, checkpoint.GetProperty("trigger").GetString());
            Assert.Equal(JsonValueKind.Null, checkpoint.GetProperty("written").ValueKind);
            Assert.Contains("The history checkpoint was refused", checkpoint.GetProperty("skipped").GetString(), StringComparison.Ordinal);
            Problem problem = checkpoint.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options)!;
            Assert.Equal("rejected", problem.Code);
            Assert.Contains(new FindingDto("error", "record.hash-mismatch", checkpointPath, mismatch), problem.Findings);
            Assert.Contains(new FindingDto("warning", "layout.line-endings", checkpointPath, lineEndings), problem.Findings);
        }
        else
        {
            Assert.Contains($"{written.ExpectedPath}  {written.Id}  {written.ComputedHash}", result.Out, StringComparison.Ordinal);
            Assert.Contains("The history checkpoint was refused", result.Err, StringComparison.Ordinal);
            Assert.Contains($"ERROR record.hash-mismatch {checkpointPath}: {mismatch}", result.Out, StringComparison.Ordinal);
            Assert.Contains($"WARNING layout.line-endings {checkpointPath}: {lineEndings}", result.Out, StringComparison.Ordinal);
        }
    }
}
