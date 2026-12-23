// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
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
        // A required check adds its ASCII value, quotes, comma, newline and six spaces to the copied array.
        // The final check varies the value by one byte without changing the envelope or signature shape.
        var required = Required.ToList();
        while (padding > 210)
        {
            string prefix = required.Count.ToString("D5", CultureInfo.InvariantCulture);
            int length = Math.Min(200, padding - 30);
            required.Add(prefix.PadRight(length, 'x'));
            padding -= length + 10;
        }
        required.Add(required.Count.ToString("D5", CultureInfo.InvariantCulture).PadRight(padding - 10, 'x'));

        using var boundary = DirectAuditFixture(required, commits);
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

    private static Fixture DirectAuditFixture(IReadOnlyList<string> required, string[] commits)
    {
        var provider = new TargetAuditTests.AuditProvider
        {
            TargetHistory = (baseline, _) => new(commits[^1], commits.Select((commit, index) =>
                new TargetHistoryCommit(commit, false, index == 0 ? baseline : commits[index - 1])).ToArray()),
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
