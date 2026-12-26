// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class TargetAuditRetentionTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void TheSignedReceiptRetainsHistoryToTheByteLimit(int difference)
    {
        string[] commits = Enumerable.Range(1, 4001).Select(Commit).ToArray();
        using var reference = DirectAuditFixture(Required, commits);
        ChangeResponse first = Audit(reference);
        Assert.True(first.Ok, first.Message);
        long referenceSize = ReceiptSize(reference, first);
        int padding = checked((int)(EstateLayout.MaxFileBytes - referenceSize + difference));
        using var boundary = DirectAuditFixture(RequiredWithPadding(padding), commits);
        ChangeResponse result = Audit(boundary);
        RecordEnvelope receipt = Receipt(boundary, result);

        Assert.Single(receipt.Signatures);
        Assert.Equal(difference <= 0, result.Ok);
        Assert.Equal(difference <= 0 ? "true" : "false", Fact(receipt, "complete"));
        Assert.Equal(difference <= 0 ? "4001" : "4000", Fact(receipt, "commits"));
        Assert.Equal(difference <= 0 ? null : "1", Fact(receipt, "omittedHistory"));
        Assert.StartsWith(difference <= 0 ? commits[0] : commits[1], Fact(receipt, "history-0"), StringComparison.Ordinal);
        if (difference <= 0) Assert.Equal(EstateLayout.MaxFileBytes + difference, ReceiptSize(boundary, result));
        else Assert.True(ReceiptSize(boundary, result) <= EstateLayout.MaxFileBytes);
        Assert.Equal(receipt.Reference, boundary.Service.Session.Load().ById[Assert.IsType<RecordWritten>(result.Ask).Id].Subject);
        Assert.Equal(0, boundary.Service.Validate().Errors);
    }

    [Fact]
    public void KeepingAParentCanMakeRoomForAnotherSideCommit()
    {
        const int retained = 4000;
        string checkedParent = Commit(1);
        using var reference = CheckedSideFixture(Required, retained);
        ChangeResponse full = Audit(reference);
        Assert.True(full.Ok, full.Message);
        string path = Path.Combine(reference.Estate.Root, Assert.IsType<RecordWritten>(full.Observation).Path);
        JsonObject candidate = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        JsonNode body = candidate["body"]!;
        JsonNode target = body["target"]!;
        const string gap = "Evidence omitted: 1 side commits.";
        body["status"] = "uncertain";
        body["observed"]!["summary"] = body["observed"]!["summary"]!.GetValue<string>() + " Coverage is incomplete.";
        body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = gap });
        target["complete"] = "false";
        target["historyComplete"] = "false";
        target["retentionGap"] = gap;
        target["omittedHistory"] = "0";
        target["omittedAdditions"] = "1";
        int padding = checked((int)(EstateLayout.MaxFileBytes
            - CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(candidate)).LongLength));

        using var boundary = CheckedSideFixture(RequiredWithPadding(padding), retained + 1);
        ChangeResponse result = Audit(boundary);
        RecordEnvelope receipt = Receipt(boundary, result);

        Assert.False(result.Ok);
        Assert.Equal(EstateLayout.MaxFileBytes, ReceiptSize(boundary, result));
        Assert.Equal("1", Fact(receipt, "omittedAdditions"));
        Assert.Equal("3", Fact(receipt, "matched"));
        Assert.Null(Fact(receipt, "notEstablished"));
        Assert.Contains(checkedParent, Fact(receipt, "addition-0"), StringComparison.Ordinal);
        Assert.Equal(0, boundary.Service.Validate().Errors);

        Fixture CheckedSideFixture(string[] required, int count)
        {
            var provider = new TargetAuditTests.AuditProvider();
            var fixture = new Fixture(required: required, provider: provider);
            fixture.Estate.AdmitFileSigner();
            fixture.SeedPull();
            provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, ChecksFor(Head)));
            provider.Memory.SetTarget("Example/widget", new("main", Merged, ChecksFor(Merged)));
            Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
            provider.TargetHistory = (_, _) => new TargetHistoryObservation(Merged, [new(Merged, false, Basis)])
            {
                CommitHistoryRead = true,
                AdditionalCommits =
                [
                    new(Head, Merged, [checkedParent]),
                    new(checkedParent, Merged, []),
                    .. Enumerable.Range(2, count - 2).Select(index => new TargetHistoryAddition(Commit(index), Merged, [])),
                ],
            };
            return fixture;

            ChangeCheck[] ChecksFor(string head) => required.Select(name => new ChangeCheck(name, head, "completed", "success")).ToArray();
        }
    }

    [Fact]
    public void AnOmittedParentMakesCreditUnestablishedWithoutMisstatingUncheckedLandings()
    {
        string checkedSide = Commit(1);
        string unknownSide = Commit(2);
        string uncheckedLanding = Commit(3);
        string[] longParents = [checkedSide, .. Enumerable.Range(10, 27000).Select(Commit), unknownSide];
        using var fixture = new Fixture(provider: new TargetAuditTests.AuditProvider());
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        ((TargetAuditTests.AuditProvider)fixture.Provider).TargetHistory = (_, _) =>
            new TargetHistoryObservation(uncheckedLanding, [new(Merged, false, Basis), new(uncheckedLanding, false, Merged)])
            {
                CommitHistoryRead = true,
                AdditionalCommits = [new(Head, Merged, longParents), new(checkedSide, Merged, [Basis]), new(unknownSide, Merged, [Basis])],
            };

        ChangeResponse result = Audit(fixture);
        RecordEnvelope receipt = Receipt(fixture, result);

        Assert.False(result.Ok);
        Assert.Equal("false", Fact(receipt, "complete"));
        Assert.Equal("3", Fact(receipt, "matched"));
        Assert.Equal("1", Fact(receipt, "unmatched"));
        Assert.Equal("1", Fact(receipt, "notEstablished"));
        Assert.True(ReceiptSize(fixture, result) <= EstateLayout.MaxFileBytes);
        string?[] findings = receipt.Body.GetProperty("evidence").EnumerateArray().Select(item => Text(item, "summary")).ToArray();
        Assert.Contains(findings, text => text!.Contains(uncheckedLanding, StringComparison.Ordinal) && text.Contains("no recorded checked merge", StringComparison.Ordinal));
        Assert.Contains(findings, text => text!.Contains("not established", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, text => text!.Contains(unknownSide, StringComparison.Ordinal) && text.Contains("no recorded checked merge", StringComparison.Ordinal));
        RecordEnvelope ask = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(result.Ask).Id];
        Assert.Equal(receipt.Reference, ask.Subject);
        string question = Text(ask.Body, "question")!;
        Assert.InRange(question.Length, 1, 4000);
        Assert.Contains(uncheckedLanding, question, StringComparison.Ordinal);
        Assert.Contains("not established", question, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheQuestionNamesARewriteAndTheHostBeforeWhatTheReceiptLeavesOut(bool earlierWording)
    {
        string checkedSide = Commit(1);
        string unknownSide = Commit(2);
        string[] landings = [.. Enumerable.Range(100, 300).Select(Commit)];
        using var fixture = new Fixture(provider: new TargetAuditTests.AuditProvider());
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        var provider = (TargetAuditTests.AuditProvider)fixture.Provider;
        provider.TargetAuditVisibility = "public";
        provider.TargetHistory = (_, _) => new TargetHistoryObservation(landings[^1],
            [new(Merged, false, Basis), .. landings.Select((commit, index) => new TargetHistoryCommit(commit, false, index == 0 ? Merged : landings[index - 1]))],
            Complete: false, BaselineMissing: true)
        {
            CommitHistoryRead = true,
            AdditionalCommits =
            [
                new(Head, Merged, [checkedSide, .. Enumerable.Range(1000, 27000).Select(Commit), unknownSide]),
                new(checkedSide, Merged, [Basis]), new(unknownSide, Merged, [Basis]),
            ],
        };
        if (earlierWording)
            fixture.Service.BeforeValidatingRecords = records =>
            {
                if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted ask write.");
            };

        ChangeResponse result = Audit(fixture);
        fixture.Service.BeforeValidatingRecords = null;

        RecordEnvelope receipt = Receipt(fixture, result);
        if (earlierWording)
        {
            Assert.Null(result.Ask);
            TargetAuditOrderTests.AssertEarlierAskIsRecognized(fixture, receipt);
        }
        else
        {
            string question = Text(fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(result.Ask).Id].Body, "question")!;
            Assert.InRange(question.Length, 1, 4000);
            string[] order = ["The target may have been rewritten.", "The host reports public visibility.", Fact(receipt, "retentionGap")!,
                "Checked merge credit was not established for ", "Target commit `", " The question leaves out "];
            int[] places = [.. order.Select(part => question.IndexOf(part, StringComparison.Ordinal))];
            Assert.DoesNotContain(-1, places);
            Assert.Equal(places.Order(), places);
            int named = question.Split("has no recorded checked merge.").Length - 1;
            Assert.EndsWith($" The question leaves out {int.Parse(Fact(receipt, "unmatched")!, CultureInfo.InvariantCulture) - named} unmatched commits. "
                + "The pinned observation names the retained commits.", question, StringComparison.Ordinal);
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingFirstParentLinksCannotRestoreCheckedSideCredit(bool incompleteRead)
    {
        string landing = Commit(1);
        string directPush = Commit(2);
        string originalFirstParent = Commit(3);
        SoftwareTargetHistory.Addition[] additions =
        [
            new(directPush, landing, [Basis]),
            new(Head, landing, [directPush]),
            new(Merged, landing, [originalFirstParent, Head]),
            new(originalFirstParent, landing, [directPush]),
        ];
        ILookup<string, string?> covered = new[] { Merged }.ToLookup(commit => commit, _ => (string?)Head, StringComparer.Ordinal);
        using var fixture = new Fixture();
        ChangeAuditRead read = SoftwareTargetHistory.Receipt(new(Basis), landing, [(landing, Basis, false, false)],
            incompleteRead ? additions[..3] : additions, covered, "private", fixture.Service.Session.Load().Current("resource").Single(), [], false,
            incompleteRead ? "The target commit history could not be read completely." : null,
            historyComplete: !incompleteRead, availableBytes: 1, historyAttention: incompleteRead,
            measureReceipt: candidate => candidate.Facts.GetValueOrDefault("addition-3")?.EndsWith(directPush, StringComparison.Ordinal) == true ? 2 : 1);

        Assert.Equal("false", read.Facts["complete"]);
        Assert.Equal("1", read.Facts["matched"]);
        Assert.Equal(incompleteRead ? "2" : "1", read.Facts["notEstablished"]);
        Assert.Equal($"{directPush} {landing} {(incompleteRead ? "unknown" : "unmatched")} {Basis}", read.Facts["addition-0"]);
        Assert.Equal($"{Head} {landing} unknown {directPush}", read.Facts["addition-1"]);
        Assert.Equal($"{Merged} {landing} checked {originalFirstParent} {Head}", read.Facts["addition-2"]);
        if (!incompleteRead)
            Assert.Equal("Evidence omitted: 1 parent links of retained side commits.", read.Facts["retentionGap"]);
    }

    private static string[] RequiredWithPadding(int padding)
    {
        // Each added ASCII value has quotes, a comma, a newline, and six spaces in the copied array.
        var required = Required.ToList();
        while (padding > 210)
        {
            string prefix = required.Count.ToString("D5", CultureInfo.InvariantCulture);
            int length = Math.Min(200, padding - 30);
            required.Add(prefix.PadRight(length, 'x'));
            padding -= length + 10;
        }
        required.Add(required.Count.ToString("D5", CultureInfo.InvariantCulture).PadRight(padding - 10, 'x'));
        return required.ToArray();
    }

    private static Fixture DirectAuditFixture(IReadOnlyList<string> required, string[] commits)
    {
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => new(commits[^1], commits.Select((commit, index) =>
                new TargetHistoryCommit(commit, false, index == 0 ? baseline : commits[index - 1])).ToArray()) { CommitHistoryRead = true },
        };
        var fixture = new Fixture(required: required, provider: provider);
        fixture.Estate.AdmitFileSigner();
        return fixture;
    }

    private static string Commit(int number) => number.ToString("x40", CultureInfo.InvariantCulture);

    private static ChangeResponse Audit(Fixture fixture) =>
        fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

    private static RecordEnvelope Receipt(Fixture fixture, ChangeResponse result) =>
        fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(result.Observation).Id];

    private static long ReceiptSize(Fixture fixture, ChangeResponse result) =>
        new FileInfo(Path.Combine(fixture.Estate.Root, Assert.IsType<RecordWritten>(result.Observation).Path)).Length;

    private static string? Fact(RecordEnvelope receipt, string key) => Text(receipt.Body.GetProperty("target"), key);

    private static string? Text(JsonElement element, string key) => element.TryGetProperty(key, out JsonElement value) ? value.GetString() : null;
}
