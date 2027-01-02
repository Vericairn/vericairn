// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.ChangesFlowTests;
using static Vericairn.Runtime.Tests.TargetAuditGapTests;

namespace Vericairn.Runtime.Tests;

/// <summary>An audit that is on record stays valid, whatever comes on record later and wherever a later version would start.</summary>
public sealed class TargetAuditVerdictTests
{
    // One line of commits from the fixture's own head on.
    private static readonly string[] Line = [Head, .. Enumerable.Range(2, 5).Select(number => number.ToString("x40", CultureInfo.InvariantCulture))];

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void AnAuditOfAMergeStartsOnlyWhereAnEarlierAuditEnded(int start, bool accepted)
    {
        using var host = new Host();
        Assert.Contains(Line[1], host.Question(host.Merge(host.Fixture.Service, "1", 2).AuditAsk), StringComparison.Ordinal);
        // The branch loses the merge, and the merge comes back with the next one on it. The start stays where it was.
        host.Branch.Tip = Line[0];
        Assert.True(host.Fixture.Service.ChangesAudit(new(host.Fixture.Product, host.By) { From = Line[0] }).Ok);
        RecordEnvelope settled = host.InterruptedAudit("2", 3);
        Assert.Equal(Line[2], settled.Body.GetProperty("target").GetProperty("baseline").GetString());

        // The first merge's audit ended at the merge. No audit ended at the push.
        WriteOutcome written = host.Write(settled, start, end: 3);

        string findings = string.Join(' ', written.Problem?.Findings.Select(finding => finding.Code + " " + finding.Message) ?? []);
        Assert.True(accepted == written.Ok, findings);
        if (!accepted)
        {
            Assert.Contains("operation.target-history", findings, StringComparison.Ordinal);
            return;
        }
        Assert.Equal(0, host.Fixture.Service.Validate().Errors);
        // The next merge's audit goes on from there and says nothing about the push that came back. An audit on demand names it again.
        ChangeResponse next = host.Merge(host.Fixture.Service, "3", 4);
        Assert.Equal(Line[3], host.Record(next.Audit).Body.GetProperty("target").GetProperty("baseline").GetString());
        Assert.Null(next.AuditAsk);
        Assert.Contains(Line[1], host.Question(host.Fixture.Service.ChangesAudit(new(host.Fixture.Product, host.By)).Ask), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAuditThatFoundSomethingCoversItsRangeOnlyWithItsAsk()
    {
        using var host = new Host();
        Assert.Null(host.Merge(host.Fixture.Service, "1", 1).AuditAsk);
        ChangeResponse second = host.Merge(host.Fixture.Service, "2", 3);
        Assert.Contains(Line[2], host.Question(second.AuditAsk), StringComparison.Ordinal);
        EstateModel model = host.Fixture.Service.Session.Load();
        RecordEnvelope[] records = [.. model.Records.Where(record => record.Type != "ask")];
        var unasked = new EstateModel(model.Root, records, records.ToDictionary(record => record.Id, StringComparer.Ordinal), model.SupersededBy, new FindingList()) { Manifest = model.Manifest };

        RecordEnvelope merge = model.ById[second.Operation!.Id];
        RecordEnvelope next = Changed(merge, target => target["mergeCommit"] = Line[4], id: "01M00000000000000000000000");
        var scope = new ChangeAuditScope(ChangeAuditProfile.Fact(merge, "repository")!, EstateModel.BodyString(merge, "provider")!, "Example/widget", "main");
        Assert.Equal(Line[3], ChangeAuditProfile.Shipped.Range(model, scope, next)!.Baseline);
        Assert.Empty(ChangeAuditProfile.Shipped.Unasked(model, scope));
        Assert.Equal(Line[1], ChangeAuditProfile.Shipped.Range(unasked, scope, next)!.Baseline);
        Assert.Equal(second.Audit!.Id, Assert.Single(ChangeAuditProfile.Shipped.Unasked(unasked, scope)).Id);
    }

    [Fact]
    public void AReceiptThatSkipsAPushWithAPlausibleStartHidesNothing()
    {
        using var host = new Host();
        Assert.Null(host.Merge(host.Fixture.Service, "1", 1).AuditAsk);
        ChangeResponse second = host.Merge(host.Fixture.Service, "2", 3);
        EstateModel model = host.Fixture.Service.Session.Load();

        // The second merge found the branch at the push, and its receipt starts there. So it says nothing about the push.
        RecordEnvelope merge = Changed(model.ById[second.Operation!.Id], target => target["targetHead"] = Line[2]);
        RecordEnvelope receipt = Changed(host.Record(second.Audit), target => Start(target, start: 2, end: 3));
        RecordEnvelope[] records = [.. model.Records.Where(record => record.Type != "ask").Select(record => record.Id == merge.Id ? merge : record.Id == receipt.Id ? receipt : record)];
        var forged = new EstateModel(model.Root, records, records.ToDictionary(record => record.Id, StringComparer.Ordinal), model.SupersededBy, new FindingList()) { Manifest = model.Manifest };
        Assert.DoesNotContain(EstateLoader.CheckStoredRecord(forged, receipt), finding => finding.Code == "operation.target-history");

        ChangeAuditProfile audits = ChangeAuditProfile.Shipped;
        var scope = new ChangeAuditScope(ChangeAuditProfile.Fact(merge, "repository")!, EstateModel.BodyString(merge, "provider")!, "Example/widget", "main");
        Assert.Empty(audits.Unasked(forged, scope));
        Assert.Equal(Line[1], audits.Range(forged, scope, merge)!.Baseline);
        RecordEnvelope next = Changed(merge, target => target["mergeCommit"] = Line[4], id: "01M00000000000000000000000");
        Assert.Equal(Line[1], audits.Range(forged, scope, next)!.Baseline);
    }

    private static RecordEnvelope Changed(RecordEnvelope record, Action<JsonObject> change, string? id = null)
    {
        JsonObject body = JsonNode.Parse(record.Body.GetRawText())!.AsObject();
        change(body["target"]!.AsObject());
        RemoveCommits(body);
        return new(record.Type, id ?? record.Id, record.At, record.By, record.Subject, record.Supersedes, JsonSerializer.SerializeToElement(body), record.DeclaredHash,
            record.ComputedHash, record.Signatures, record.Format);
    }

    [Fact]
    public void OlderRecordsOfAnotherCloneLeaveEveryReceiptValid()
    {
        using var host = new Host();
        string other = Path.Combine(Path.GetTempPath(), "vericairn-clone-" + host.Fixture.Estate.OperatorId);
        try
        {
            Copy(host.Fixture.Estate.Root, other);
            using (EstateService clone = EstateService.Open(other))
            {
                clone.Providers = host.Fixture.Service.Providers;
                // The other clone merges and audits first, and this one does not have its records yet.
                Assert.Null(host.Merge(clone, "1", 1).AuditAsk);
                Assert.Null(host.Merge(clone, "2", 2).AuditAsk);
                string question = host.Question(host.Merge(host.Fixture.Service, "3", 3).AuditAsk);
                Assert.Contains(Line[1], question, StringComparison.Ordinal);
                Assert.Contains(Line[2], question, StringComparison.Ordinal);
            }
            Copy(Path.Combine(other, "records"), Path.Combine(host.Fixture.Estate.Root, "records"));
            host.Fixture.Reopen();

            Assert.Equal(0, host.Fixture.Service.Validate().Errors);
            // The next audit goes on from the other clone's audits, and nothing is asked about again.
            ChangeResponse next = host.Merge(host.Fixture.Service, "4", 4);
            Assert.Null(next.AuditAsk);
            Assert.Equal(Line[2], host.Record(next.Audit).Body.GetProperty("target").GetProperty("baseline").GetString());
            Assert.Equal(0, host.Fixture.Service.Validate().Errors);
        }
        finally { Directory.Delete(other, recursive: true); }
    }

    // The facts of a whole audit without a finding.
    private static void Start(JsonObject target, int start, int end)
    {
        foreach (string row in target.Select(fact => fact.Key).Where(key => key.StartsWith("history-", StringComparison.Ordinal)).ToArray()) target.Remove(row);
        target["baseline"] = Line[start];
        string count = (end - start).ToString(CultureInfo.InvariantCulture);
        for (int index = start; index < end; index++) target[$"history-{index - start}"] = $"{Line[index + 1]} {Line[index]} checked same";
        target["commits"] = count;
        target["matched"] = count;
        target["unmatched"] = "0";
        target["attention"] = "false";
    }

    private static void RemoveCommits(JsonObject body)
    {
        JsonArray evidence = body["evidence"]!.AsArray();
        foreach (JsonNode? item in evidence.Where(item => item!["summary"]!.GetValue<string>().StartsWith("Target commit", StringComparison.Ordinal)).ToArray()) evidence.Remove(item);
    }

    private static void Copy(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target)) File.Copy(file, target);
        }
    }

    private sealed class Host : IDisposable
    {
        internal Host()
        {
            foreach ((string commit, int index) in Line.Select((commit, index) => (commit, index))) Branch.Add(commit, index == 0 ? [] : [Line[index - 1]]);
            Fixture = new(provider: new TargetAuditTests.AuditProvider { TargetHistory = (baseline, through) => Branch.Read(baseline, through) });
            Fixture.SeedPull();
        }

        internal TargetBranch Branch { get; } = new() { Tip = Line[0] };
        internal Fixture Fixture { get; }
        internal string By => Fixture.Estate.OperatorId;

        internal ChangeResponse Merge(EstateService service, string number, int landing)
        {
            string commit = Branch.Tip = Line[landing];
            Fixture.Provider.Memory.MergeCommit = commit;
            Fixture.Provider.Memory.SetTarget("Example/widget", new("main", commit, Checks(commit)));
            Fixture.Provider.Memory.Set("Example/widget", new(number, "work/change", "main", Head, "open", null, Checks(Head)));
            ChangeResponse merged = service.ChangesMerge(Fixture.Merge with { PullRequest = number });
            Assert.True(merged.Ok, merged.Message);
            return merged;
        }

        /// <summary>The receipt of a merge's audit that was interrupted before it came on record.</summary>
        internal RecordEnvelope InterruptedAudit(string number, int landing)
        {
            RecordEnvelope? settled = null;
            Fixture.Service.BeforeValidatingRecords = records =>
            {
                settled ??= records.Select(record => record.Envelope).FirstOrDefault(IsAuditReceipt);
                if (settled is not null) throw new IOException("Interrupted audit receipt.");
            };
            Merge(Fixture.Service, number, landing);
            Fixture.Service.BeforeValidatingRecords = null;
            return Assert.IsType<RecordEnvelope>(settled);
        }

        /// <summary>Writes a whole audit with another start, as if every commit after that start were a checked merge.</summary>
        internal WriteOutcome Write(RecordEnvelope settled, int start, int end)
        {
            EstateModel model = Fixture.Service.Session.Load();
            WriteOutcome? written = null;
            foreach (RecordEnvelope revision in model.Chain(model.ById[settled.Supersedes!]).Select(id => model.ById[id]).Append(settled))
            {
                JsonObject body = JsonNode.Parse(revision.Body.GetRawText())!.AsObject();
                body["identity"] = body["identity"]!.GetValue<string>() + ":another-clone";
                // No dispatch comes before its own intent, and this intent is written now.
                if (body["dispatchedAt"] is not null) body["dispatchedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
                if (revision == settled)
                {
                    Start(body["target"]!.AsObject(), start, end);
                    RemoveCommits(body);
                }
                else body["target"]!["baseline"] = Line[start];
                written = Fixture.Service.NewRecord(new("operation", By, JsonSerializer.SerializeToElement(body),
                    $"operation:{settled.Subject!.Id}:{settled.Subject.Hash}", written?.Written!.Id));
                if (!written.Ok) break;
            }
            return written!;
        }

        internal RecordEnvelope Record(RecordWritten? written) => Fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(written).Id];
        internal string Question(RecordWritten? ask) => EstateModel.BodyString(Record(ask), "question")!;
        public void Dispose() => Fixture.Dispose();
    }
}
