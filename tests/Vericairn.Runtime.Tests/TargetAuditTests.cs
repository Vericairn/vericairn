// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class TargetAuditTests
{
    private static readonly string DirectPush = new('d', 40);
    private static readonly string OutsideMerge = new('e', 40);
    private static readonly string LaterMerge = new('f', 40);

    [Fact]
    public void OnDemandAuditNamesUncheckedCommitsAndWorkflowAndVisibilityFindingsInOneAsk()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        Provider(fixture).TargetAuditVisibility = "public";
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Basis, baseline);
            Assert.Null(through);
            return new(OutsideMerge, [new(Merged, false, Basis), new(DirectPush, false, Merged), new(OutsideMerge, true, DirectPush)]) { CommitHistoryRead = true };
        };

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        Assert.Null(result.Operation);
        JsonElement target = AuditTarget(fixture, result.Observation!);
        Assert.Equal(Basis, Value(target, "baseline"));
        Assert.Equal(OutsideMerge, Value(target, "observedHead"));
        Assert.Equal("3", Value(target, "commits"));
        Assert.Equal("1", Value(target, "matched"));
        Assert.Equal("2", Value(target, "unmatched"));
        Assert.Equal("1", Value(target, "queueWorkflowChanges"));
        Assert.Equal("public", Value(target, "hostVisibility"));
        Assert.Equal("private", Value(target, "recordedVisibility"));
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(ask.Id, result.Ask?.Id);
        Assert.Equal(result.Observation?.Id, ask.Subject?.Id);
        Assert.Equal(result.Observation?.Hash, ask.Subject?.Hash);
        Assert.Equal(fixture.Estate.OperatorId, EstateModel.BodyString(ask, "to"));
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(DirectPush, question, StringComparison.Ordinal);
        Assert.Contains(OutsideMerge, question, StringComparison.Ordinal);
        Assert.Contains("queue workflow", question, StringComparison.Ordinal);
        Assert.Contains("public visibility", question, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void OnDemandAuditPinsTheRepositoryRevisionUsedForVisibility()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        RecordEnvelope repository = Assert.Single(fixture.Service.Session.Load().Current("resource"));
        JsonObject revision = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        revision["visibility"] = "n/a";
        WriteOutcome revised = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(revision), Supersedes: repository.Id));
        Assert.True(revised.Ok, revised.Problem?.Message);
        RecordWritten effective = Assert.IsType<RecordWritten>(revised.Written);
        Provider(fixture).TargetAuditVisibility = "public";

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal(repository.Id, Value(target, "repository"));
        Assert.Equal(repository.ComputedHash, Value(target, "repositoryHash"));
        Assert.Equal(effective.Id, Value(target, "visibilityRepository"));
        Assert.Equal(effective.Hash, Value(target, "visibilityRepositoryHash"));
        Assert.Equal("n/a", Value(target, "recordedVisibility"));
        Assert.Equal("public", Value(target, "hostVisibility"));
        RecordEnvelope ask = AssertPinnedAsk(fixture, result, receipt);
        Assert.Contains("The repository resource records n/a.", EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAuditRejectsAnIncompleteOrIncorrectVisibilityPin(bool incorrectHash)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        RecordEnvelope repository = Assert.Single(fixture.Service.Session.Load().Current("resource"));
        RecordEnvelope expected = CaptureAuditSettlement(fixture);
        JsonObject changed = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonObject facts = changed["target"]!.AsObject();
        facts["visibilityRepositoryHash"] = incorrectHash ? expected.ComputedHash : repository.ComputedHash;
        if (incorrectHash) facts["visibilityRepository"] = repository.Id;
        else facts.Remove("visibilityRepository");

        WriteOutcome refused = WriteAuditSettlement(fixture, expected, JsonSerializer.SerializeToElement(changed));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operation.target-history");
        Assert.True(WriteAuditSettlement(fixture, expected, expected.Body).Ok);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("private", "internal")]
    [InlineData("public", "private")]
    public void AuditKeepsOtherVisibilityDifferencesAsEvidenceWithoutAsking(string recorded, string host)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        if (recorded == "public")
        {
            fixture.Estate.AdmitFileSigner();
            string refs = ContentHash.Sha256("fixture advertised refs"u8);
            fixture.Adapter.HistorySnapshot = new(refs, new("fixture-scanner", "1.2.3", refs, "passed", 0), []);
            fixture.Adapter.ObservedHistory = refs;
            ChangeResponse scan = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));
            Assert.True(scan.Ok, scan.Message);
            RecordEnvelope repository = Assert.Single(fixture.Service.Session.Load().Current("resource"));
            JsonObject revision = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
            revision["visibility"] = recorded;
            WriteOutcome revised = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
                JsonSerializer.SerializeToElement(revision), Supersedes: repository.Id));
            Assert.True(revised.Ok, revised.Problem?.Message);
        }
        Provider(fixture).TargetAuditVisibility = host;

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal(recorded, Value(target, "recordedVisibility"));
        Assert.Equal(host, Value(target, "hostVisibility"));
        Assert.Equal("false", Value(target, "attention"));
        Assert.Null(result.Ask);
        Assert.Empty(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ReadingAnEarlierVisibilityReceiptPreservesItsExactFindingAndAsk()
    {
        using var fixture = new Fixture(provider: new AuditProvider { TargetAuditVisibility = "internal" });
        RecordEnvelope expected = CaptureAuditSettlement(fixture);
        JsonObject body = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonObject target = body["target"]!.AsObject();
        target.Remove("visibilityRepository");
        target.Remove("visibilityRepositoryHash");
        target["attention"] = "true";
        const string historicalFinding = "The host reports internal visibility. The repository resource records private.";
        body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = historicalFinding });
        WriteOutcome saved = WriteAuditSettlement(fixture, expected, JsonSerializer.SerializeToElement(body));
        Assert.True(saved.Ok, saved.Problem?.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(saved.Written);

        ChangeResponse observed = fixture.Service.ChangesObserve(new(receipt.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(receipt, observed.Observation);
        RecordEnvelope ask = AssertPinnedAsk(fixture, observed, receipt);
        Assert.Contains(historicalFinding, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAuditAccountsForTheCommitsIntroducedThroughAMergesSecondParent(bool checkedMerge)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        if (checkedMerge)
        {
            fixture.SeedPull();
            ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge);
            Assert.True(merged.Ok, merged.Message);
            Assert.NotNull(merged.Audit);
            Assert.Null(merged.AuditAsk);
        }
        var host = GitHubTargetHistoryTests.FourCommitHistoryHost(DirectPush, Basis, Head, Merged);
        Provider(fixture).TargetHistory = (baseline, through) => host.ObserveTargetHistory("Example/widget", "main", baseline, through);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal("true", Value(target, "complete"));
        Assert.Equal(Basis, Value(target, "baseline"));
        Assert.Equal(Merged, Value(target, "observedHead"));
        Assert.StartsWith($"{Merged} {Basis} ", Value(target, "history-0"), StringComparison.Ordinal);
        Assert.Equal("2", Value(target, "commits"));
        Assert.Equal(checkedMerge ? "2" : "0", Value(target, "matched"));
        Assert.Equal(checkedMerge ? "0" : "2", Value(target, "unmatched"));
        if (checkedMerge)
        {
            Assert.Null(result.Ask);
            Assert.Empty(fixture.Service.Session.Load().Current("ask"));
        }
        else
        {
            EstateModel model = fixture.Service.Session.Load();
            RecordEnvelope ask = Assert.Single(model.Current("ask"));
            Assert.Equal(result.Ask?.Id, ask.Id);
            Assert.Equal(model.ById[receipt.Id].Reference, ask.Subject);
            string question = EstateModel.BodyString(ask, "question")!;
            JsonElement pinnedEvidence = model.ById[receipt.Id].Body.GetProperty("evidence");
            JsonElement askEvidence = fixture.Service.Asks(fixture.Estate.OperatorId).Json.GetProperty("principals")[0]
                .GetProperty("delivered")[0].GetProperty("subjectEvidence");
            foreach (string commit in new[] { Merged, Head })
            {
                Assert.Contains(commit, question, StringComparison.Ordinal);
                Assert.Contains(pinnedEvidence.EnumerateArray(), item => Value(item, "summary").Contains(commit, StringComparison.Ordinal));
                Assert.Contains(askEvidence.EnumerateArray(), item => item.GetString()!.Contains(commit, StringComparison.Ordinal));
            }
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(0, 1157)]
    [InlineData(0, 1200)]
    [InlineData(0, 2000)]
    [InlineData(0, 3500)]
    [InlineData(0, 4500)] // The short parent form fit in revision 3.
    [InlineData(2320, 0)]
    [InlineData(3000, 0)]
    [InlineData(3500, 0)]
    [InlineData(4001, 0)]
    [InlineData(1061, 1345)] // The triggering merge is the 1,062nd landing.
    public void RetainsTheWholeRangeAndReusesCoverageWhenTheReceiptFits(int directCount, int sideCount)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        ChangeResponse first = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(first.Ok, first.Message);
        Assert.Equal("true", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(first.Audit)), "complete"));

        bool checkedSide = directCount == 0;
        string sideHead = new('1', 40);
        string[] direct = CommitIds(directCount);
        string[] sides = CommitIds(sideCount, directCount + 1);
        if (checkedSide) sides[^1] = sideHead;
        string[] landings = [.. direct, OutsideMerge];
        TargetHistoryAddition[] additions = [.. sides.Select((commit, index) =>
        {
            int landing = index % landings.Length;
            string firstParent = landing == 0 ? Merged : landings[landing - 1];
            string parent = index >= landings.Length ? sides[index - landings.Length] : firstParent;
            return new TargetHistoryAddition(commit, landings[landing], [parent]);
        })];

        int reads = 0;
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            reads++;
            Assert.Equal(Merged, baseline);
            Assert.Equal(OutsideMerge, through);
            return History(baseline, landings) with { AdditionalCommits = additions };
        };
        string incomingHead = checkedSide ? sideHead : Head;
        if (checkedSide)
        {
            fixture.Provider.Memory.Checks = Checks(incomingHead);
            ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = incomingHead });
            Assert.True(pushed.Ok, pushed.Message);
        }
        SetNextMerge(fixture, "2", incomingHead, OutsideMerge);

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { PullRequest = "2", Head = incomingHead });

        Assert.True(merged.Ok, merged.Message);
        Assert.Equal(1, reads);
        RecordWritten receipt = Assert.IsType<RecordWritten>(merged.Audit);
        RecordEnvelope envelope = fixture.Service.Session.Load().ById[receipt.Id];
        JsonElement target = envelope.Body.GetProperty("target");
        Assert.Equal("observed-success", EstateModel.BodyString(envelope, "status"));
        Assert.Equal("true", Value(target, "complete"));
        Assert.Equal("true", Value(target, "historyComplete"));
        Assert.Equal(OutsideMerge, Value(target, "observedHead"));
        Assert.Equal((landings.Length + sideCount).ToString(CultureInfo.InvariantCulture), Value(target, "commits"));
        int matched = checkedSide ? 1 + sideCount : 1;
        Assert.Equal(matched.ToString(CultureInfo.InvariantCulture), Value(target, "matched"));
        string[] unmatched = checkedSide ? [] : [.. direct, .. sides];
        Assert.Equal(unmatched.Length.ToString(CultureInfo.InvariantCulture), Value(target, "unmatched"));
        JsonElement findings = envelope.Body.GetProperty("evidence");
        Assert.Equal(unmatched.Select(commit => $"Target commit `{commit}` has no recorded checked merge."),
            findings.EnumerateArray().Where(item => !item.TryGetProperty("location", out _)).Select(item => Value(item, "summary")));
        Assert.InRange(new FileInfo(Path.Combine(fixture.Service.Session.Root, receipt.Path)).Length, 1, 1048576);
        if (checkedSide)
        {
            Assert.Null(merged.AuditAsk);
            Assert.Empty(fixture.Service.Session.Load().Current("ask"));
        }
        else
        {
            RecordWritten written = Assert.IsType<RecordWritten>(merged.AuditAsk);
            RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
            Assert.Equal(written.Id, ask.Id);
            Assert.Equal(envelope.Reference, ask.Subject);
            string question = EstateModel.BodyString(ask, "question")!;
            Assert.InRange(question.Length, 1, 4000);
            Assert.Contains("The pinned observation names them all.", question, StringComparison.Ordinal);
        }

        ChangeResponse observed = fixture.Service.ChangesObserve(new(merged.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(receipt, observed.Audit);
        Assert.Equal(merged.AuditAsk, observed.AuditAsk);
        Assert.Equal(1, reads);

        SetNextMerge(fixture, "3", incomingHead, LaterMerge);
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            reads++;
            Assert.Equal(OutsideMerge, baseline);
            Assert.Equal(LaterMerge, through);
            return History(baseline, [LaterMerge]);
        };
        ChangeResponse next = fixture.Service.ChangesMerge(fixture.Merge with { PullRequest = "3", Head = incomingHead });

        Assert.True(next.Ok, next.Message);
        Assert.Equal(2, reads);
        JsonElement nextTarget = AuditTarget(fixture, Assert.IsType<RecordWritten>(next.Audit));
        Assert.Equal(OutsideMerge, Value(nextTarget, "baseline"));
        Assert.Equal("true", Value(nextTarget, "complete"));
        Assert.Null(next.AuditAsk);
        Assert.Equal(checkedSide ? 0 : 1, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    private static void SetNextMerge(Fixture fixture, string number, string head, string landing)
    {
        fixture.Provider.Memory.MergeCommit = landing;
        fixture.Provider.Memory.SetTarget("Example/widget", new("main", landing, Checks(landing)));
        fixture.Provider.Memory.Set("Example/widget", new(number, "work/change", "main", head, "open", null, Checks(head)));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(97)]
    [InlineData(11264)]
    [InlineData(11265)]
    [InlineData(82241)]
    public void AnAuditSettlesWithItsExactAskForLargeParentLists(int count)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string[] parents = CommitIds(count);
        SetSideMerge(fixture, parents);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        bool retained = count < 82241;
        Assert.Equal(retained, result.Ok);
        Assert.Equal(retained ? "observed-success" : "uncertain", result.Status);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal(retained ? "true" : "false", Value(target, "complete"));
        Assert.Equal("2", Value(target, "unmatched"));
        Assert.All(target.EnumerateObject(), property => Assert.InRange(property.Value.GetString()!.Length, 1, 500));
        string[][] pieces = [.. target.EnumerateObject().Where(fact => fact.Name.StartsWith("parents-", StringComparison.Ordinal))
            .OrderBy(fact => int.Parse(fact.Name["parents-0-".Length..], CultureInfo.InvariantCulture))
            .Select(fact => fact.Value.GetString()!.Split(' '))];
        Assert.All(pieces, piece => Assert.Equal(DirectPush, piece[0]));
        string[] retainedParents = count <= 9 && pieces.Length == 0
            ? Value(target, "addition-0").Split(' ')[3..]
            : [.. pieces.SelectMany(piece => piece.Skip(1))];
        if (retained) Assert.Equal(parents, retainedParents);
        RecordEnvelope ask = AssertPinnedAsk(fixture, result, receipt);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(OutsideMerge, question, StringComparison.Ordinal);
        Assert.Contains(DirectPush, question, StringComparison.Ordinal);
        if (!retained)
        {
            Assert.InRange(retainedParents.Length, 1, parents.Length - 1);
            Assert.Equal(parents.Take(retainedParents.Length), retainedParents);
            string omitted = (parents.Length - retainedParents.Length).ToString(CultureInfo.InvariantCulture);
            Assert.Contains($"{omitted} parent links of retained side commits", result.Message, StringComparison.Ordinal);
            Assert.Contains(Value(target, "retentionGap"), question, StringComparison.Ordinal);
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("repeated")]
    [InlineData("out of order")]
    [InlineData("foreign")]
    [InlineData("extra")]
    [InlineData("substituted")]
    public void AnAuditRefusesInconsistentSideParentPieces(string corruption)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        SetSideMerge(fixture, CommitIds(22));
        RecordEnvelope expected = CaptureAuditSettlement(fixture);
        JsonObject changed = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonObject target = changed["target"]!.AsObject();
        const string first = "parents-0-0";
        const string second = "parents-0-1";
        switch (corruption)
        {
            case "missing":
                target.Remove(second);
                break;
            case "repeated":
                target[second] = target[first]!.DeepClone();
                break;
            case "out of order":
                JsonNode original = target[first]!.DeepClone();
                target[first] = target[second]!.DeepClone();
                target[second] = original;
                break;
            case "foreign":
                target[second] = target[second]!.GetValue<string>().Replace(DirectPush, LaterMerge, StringComparison.Ordinal);
                break;
            case "extra":
                target["parents-1-0"] = target[first]!.DeepClone();
                break;
            case "substituted":
                target[second] = target[second]!.GetValue<string>().Replace(CommitIds(1, 12)[0], LaterMerge, StringComparison.Ordinal);
                break;
        }

        WriteOutcome refused = WriteAuditSettlement(fixture, expected, JsonSerializer.SerializeToElement(changed));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operation.target-history");
        Assert.Empty(fixture.Service.Session.Load().Current("ask"));
        Assert.True(WriteAuditSettlement(fixture, expected, expected.Body).Ok);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public void AnEarlierAuditStillRecoversItsExactAsk(string historyVersion)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string[] parents = CommitIds(historyVersion == "2" ? 9 : 22);
        SetSideMerge(fixture, parents);
        RecordEnvelope expected = CaptureAuditSettlement(fixture);
        JsonObject legacy = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonObject target = legacy["target"]!.AsObject();
        foreach (string key in target.Select(pair => pair.Key).Where(key => key.StartsWith("parents-", StringComparison.Ordinal)).ToArray())
            target.Remove(key);
        target.Remove("notEstablished");
        target["historyVersion"] = historyVersion;
        if (historyVersion == "2")
            target["addition-0"] = $"{DirectPush} {OutsideMerge} unmatched {string.Join(' ', parents)}";
        else
        {
            string digest = ContentHash.Sha256(Encoding.ASCII.GetBytes(string.Join(' ', parents)));
            target["addition-0"] = FormattableString.Invariant($"{DirectPush} {OutsideMerge} unmatched {parents.Length} {digest}");
            int index = 0;
            foreach (string[] piece in parents.Chunk(11))
                target[FormattableString.Invariant($"parents-0-{index++}")] = $"{DirectPush} {string.Join(' ', piece)}";
        }
        WriteOutcome saved = WriteAuditSettlement(fixture, expected, JsonSerializer.SerializeToElement(legacy));
        Assert.True(saved.Ok, saved.Problem?.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(saved.Written);

        ChangeResponse result = fixture.Service.ChangesObserve(new(receipt.Id, fixture.Estate.OperatorId));

        Assert.True(result.Ok, result.Message);
        RecordEnvelope ask = AssertPinnedAsk(fixture, result, receipt);
        Assert.Equal("How should the target audit findings be resolved? "
            + $"Target commit `{OutsideMerge}` has no recorded checked merge. Target commit `{DirectPush}` has no recorded checked merge.",
            EstateModel.BodyString(ask, "question"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnOversizedHistoryStillRecordsItsEndpointAndExactAsk()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string[] history = [.. CommitIds(5000), OutsideMerge];
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, history);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.Equal("uncertain", result.Status);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal(OutsideMerge, Value(target, "observedHead"));
        Assert.Equal("false", Value(target, "complete"));
        Assert.NotEqual("0", Value(target, "omittedHistory"));
        RecordEnvelope ask = AssertPinnedAsk(fixture, result, receipt);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(Value(target, "retentionGap"), question, StringComparison.Ordinal);
        Assert.InRange(question.Length, 1, 4000);
        JsonElement findings = fixture.Service.Session.Load().ById[receipt.Id].Body.GetProperty("evidence");
        Assert.Contains(findings.EnumerateArray(), item => Value(item, "summary").Contains(OutsideMerge, StringComparison.Ordinal));
        Assert.InRange(new FileInfo(Path.Combine(fixture.Service.Session.Root, receipt.Path)).Length, 1, 1048576);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    private static string[] CommitIds(int count, int start = 1) =>
        [.. Enumerable.Range(start, count).Select(number => number.ToString("x40", CultureInfo.InvariantCulture))];

    private static void SetSideMerge(Fixture fixture, string[] parents) =>
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, [OutsideMerge]) with
        {
            AdditionalCommits = [new(DirectPush, OutsideMerge, parents)],
        };

    private static RecordEnvelope CaptureAuditSettlement(Fixture fixture)
    {
        RecordEnvelope? expected = null;
        fixture.Service.BeforeValidatingRecords = records =>
        {
            expected = records.Select(record => record.Envelope).FirstOrDefault(record =>
                EstateModel.BodyString(record, "status") == "observed-success");
            if (expected is not null) throw new IOException("Interrupt the final audit write.");
        };
        fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });
        fixture.Service.BeforeValidatingRecords = null;
        return Assert.IsType<RecordEnvelope>(expected);
    }

    private static WriteOutcome WriteAuditSettlement(Fixture fixture, RecordEnvelope expected, JsonElement body) =>
        fixture.Service.NewRecord(new("operation", fixture.Estate.OperatorId, body,
            $"product:{expected.Subject!.Id}:{expected.Subject.Hash}", expected.Supersedes));

    private static RecordEnvelope AssertPinnedAsk(Fixture fixture, ChangeResponse result, RecordWritten receipt)
    {
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope ask = Assert.Single(model.Current("ask"));
        Assert.Equal(result.Ask?.Id, ask.Id);
        Assert.Equal(model.ById[receipt.Id].Reference, ask.Subject);
        return ask;
    }

    [Fact]
    public void AnAuditCreditsTheCheckedHeadAndItsAncestorsThroughAnUnmatchedSideMerge()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(merged.Ok, merged.Message);
        Assert.NotNull(merged.Audit);
        Assert.Null(merged.AuditAsk);
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Basis, baseline);
            Assert.Null(through);
            return History(baseline, [Merged]) with
            {
                AdditionalCommits =
                [
                    new(DirectPush, Merged, [LaterMerge]),
                    new(Head, Merged, [DirectPush]),
                    new(OutsideMerge, Merged, [Head, Basis]),
                ],
            };
        };

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal("true", Value(target, "complete"));
        Assert.Equal("4", Value(target, "commits"));
        Assert.Equal("3", Value(target, "matched"));
        Assert.Equal("1", Value(target, "unmatched"));
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(result.Ask?.Id, ask.Id);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(OutsideMerge, question, StringComparison.Ordinal);
        Assert.DoesNotContain(Head, question, StringComparison.Ordinal);
        Assert.DoesNotContain(DirectPush, question, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnUncheckedMergeKeepsCreditForACheckedMergeAndItsSideCommits()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(merged.Ok, merged.Message);
        Assert.NotNull(merged.Audit);
        Assert.Null(merged.AuditAsk);
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Basis, baseline);
            Assert.Null(through);
            return History(baseline, [OutsideMerge]) with
            {
                AdditionalCommits =
                [
                    new(DirectPush, OutsideMerge, [LaterMerge]),
                    new(Head, OutsideMerge, [DirectPush]),
                    new(Merged, OutsideMerge, [Basis, Head]),
                ],
            };
        };

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        JsonElement target = AuditTarget(fixture, Assert.IsType<RecordWritten>(result.Observation));
        Assert.Equal("true", Value(target, "complete"));
        Assert.Equal("4", Value(target, "commits"));
        Assert.Equal("3", Value(target, "matched"));
        Assert.Equal("1", Value(target, "unmatched"));
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(result.Observation!.Hash, ask.Subject?.Hash);
        Assert.Equal(result.Ask?.Id, ask.Id);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(OutsideMerge, question, StringComparison.Ordinal);
        Assert.DoesNotContain(Merged, question, StringComparison.Ordinal);
        Assert.DoesNotContain(Head, question, StringComparison.Ordinal);
        Assert.DoesNotContain(DirectPush, question, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACheckedMergeBroughtInAsASideCommitDoesNotCoverItsFirstParentsDirectPush(bool broughtInTwice)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        ChangeResponse start = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(start.Ok, start.Message);
        Assert.Equal("true", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(start.Audit)), "complete"));

        string[] ids = CommitIds(4);
        string checkedHead = ids[0];
        string earlierLanding = ids[1];
        string earlierHead = ids[2];
        string laterHead = ids[3];
        string firstLanding = broughtInTwice ? earlierLanding : LaterMerge;
        string laterFirstParent = broughtInTwice ? earlierLanding : Merged;
        var history = new CheckedSideMergeHistory(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [Basis] = [],
            [Head] = [Basis],
            [Merged] = [Head],
            [DirectPush] = [Merged],
            [checkedHead] = [DirectPush],
            [OutsideMerge] = [DirectPush, checkedHead],
            [earlierHead] = [Merged],
            [earlierLanding] = [Merged, earlierHead, OutsideMerge],
            [laterHead] = [laterFirstParent],
            [LaterMerge] = [laterFirstParent, laterHead, OutsideMerge],
        });
        fixture.Service.Providers.Register(history);
        RecordEnvelope repository = Assert.Single(fixture.Service.Session.Load().Current("resource"));
        using var reviewer = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Service.RenderedCutReview = (device, _) => device == reviewer.Device;

        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Merged, baseline);
            return new(null, [], Complete: false, Reason: "The target commit history could not be read completely.")
            {
                CommitHistoryRead = false,
            };
        };
        ChangeResponse original = Merge("2", checkedHead, DirectPush, OutsideMerge);
        Assert.Equal("false", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(original.Audit)), "complete"));
        RecordEnvelope gapAsk = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(original.AuditAsk).Id];
        Assert.DoesNotContain(DirectPush, EstateModel.BodyString(gapAsk, "question"), StringComparison.Ordinal);

        // The old copy makes the earlier checked merge a side commit. In the second case
        // another merge reaches the same side again, and the first audit of it also failed.
        if (broughtInTwice)
        {
            ChangeResponse earlier = Merge("3", earlierHead, Merged, earlierLanding);
            Assert.Equal("false", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(earlier.Audit)), "complete"));
        }

        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Merged, baseline);
            Assert.Equal(LaterMerge, through);
            TargetHistoryAddition[] additions =
            [
                new(DirectPush, firstLanding, [Merged]),
                new(checkedHead, firstLanding, [DirectPush]),
                new(OutsideMerge, firstLanding, [DirectPush, checkedHead]),
                new(laterHead, LaterMerge, [laterFirstParent]),
            ];
            if (broughtInTwice) additions = [.. additions, new(earlierHead, earlierLanding, [Merged])];
            return History(baseline, broughtInTwice ? [earlierLanding, LaterMerge] : [LaterMerge]) with { AdditionalCommits = additions };
        };
        ChangeResponse result = Merge("4", laterHead, laterFirstParent, LaterMerge);

        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Audit);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal("true", Value(target, "complete"));
        Assert.Equal("1", Value(target, "unmatched"));
        Assert.Equal(broughtInTwice ? "6" : "4", Value(target, "matched"));
        Assert.Equal($"{DirectPush} {firstLanding} unmatched {Merged}", Value(target, "addition-0"));
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope ask = model.ById[Assert.IsType<RecordWritten>(result.AuditAsk).Id];
        Assert.Equal(model.ById[receipt.Id].Reference, ask.Subject);
        Assert.Equal("How should the target audit findings be resolved? "
            + $"Target commit `{DirectPush}` has no recorded checked merge.", EstateModel.BodyString(ask, "question"));
        Assert.Equal(0, fixture.Service.Validate().Errors);

        ChangeResponse Merge(string number, string head, string parent, string landing)
        {
            var range = new RepositoryReviewRange(parent, head, null, null);
            string hash = Assert.IsType<string>(RepositoryCommitCoverage.RenderedHash(repository, range, history.CheckCommitHistory(fixture.Estate.Root, head)));
            JsonElement review = JsonSerializer.SerializeToElement(new
            {
                independence = "self",
                outcome = "pass",
                summary = "Reviewed the exact incoming commit patch.",
                findings = Array.Empty<object>(),
                range = new { @base = parent, head },
                renderedHash = hash,
            });
            RunEstate.Ok(fixture.Service.NewRecord(new("review", fixture.Estate.OperatorId, review,
                $"resource:{repository.Id}:{repository.ComputedHash}")));

            fixture.Adapter.TargetHead = parent;
            fixture.Adapter.ChooseBase = _ => parent;
            fixture.Provider.Memory.TargetHead = parent;
            fixture.Provider.Memory.Checks = Checks(head);
            ChangeResponse push = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = head });
            Assert.True(push.Ok, push.Message);
            SetNextMerge(fixture, number, head, landing);
            ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Head = head, PullRequest = number });
            Assert.True(merged.Ok, merged.Message);
            return merged;
        }
    }

    private sealed class CheckedSideMergeHistory(IReadOnlyDictionary<string, IReadOnlyList<string>> parents) : IWorkspaceProvider
    {
        public ProviderDescriptor Descriptor { get; } = new("checked-side-history", IWorkspaceProvider.Contract, "implemented", [], []);

        public WorkspaceHistory CheckCommitHistory(string clone, string head)
        {
            var ancestors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(head);
            while (pending.TryPop(out string? commit))
            {
                if (!ancestors.TryAdd(commit, parents[commit])) continue;
                foreach (string parent in parents[commit]) pending.Push(parent);
            }

            return new(head, [.. ancestors.Keys], [Basis], null)
            {
                Parents = ancestors,
                Remote = "https://github.com/Example/widget",
                RenderRange = (start, end) => end == head && start != end && ancestors.ContainsKey(start)
                    ? $"commit {end}\nThe exact incoming commit patch from {start}.\n" : null,
            };
        }

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void ALegacyAuditKeepsItsSignedSideCreditAndRecoversItsOriginalAsk()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, [OutsideMerge]) with
        {
            AdditionalCommits =
            [
                new(DirectPush, OutsideMerge, [Basis]),
                new(Head, OutsideMerge, [DirectPush]),
                new(Merged, OutsideMerge, [DirectPush, Head]),
            ],
        };
        RecordEnvelope expected = CaptureAuditSettlement(fixture);
        JsonObject earlier = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonObject target = earlier["target"]!.AsObject();
        Assert.Equal("2", target["matched"]!.GetValue<string>());
        Assert.Equal($"{DirectPush} {OutsideMerge} unmatched {Basis}", target["addition-0"]!.GetValue<string>());
        target["matched"] = "3";
        target["unmatched"] = "1";
        target["addition-0"] = $"{DirectPush} {OutsideMerge} checked {Basis}";
        earlier["observed"]!["summary"] = "Target audit recorded 4 commits, 1 without a recorded checked merge, and 0 queue workflow changes.";
        JsonArray evidence = earlier["evidence"]!.AsArray();
        evidence.Remove(evidence.Single(item => item?["summary"]?.GetValue<string>() ==
            $"Target commit `{DirectPush}` has no recorded checked merge."));

        WriteOutcome refused = WriteAuditSettlement(fixture, expected, JsonSerializer.SerializeToElement(earlier));
        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operation.target-history");

        target["historyVersion"] = "4";
        WriteOutcome saved = WriteAuditSettlement(fixture, expected, JsonSerializer.SerializeToElement(earlier));
        Assert.True(saved.Ok, saved.Problem?.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(saved.Written);
        ChangeResponse read = fixture.Service.ChangesObserve(new(receipt.Id, fixture.Estate.OperatorId));
        Assert.True(read.Ok, read.Message);
        RecordEnvelope ask = AssertPinnedAsk(fixture, read, receipt);
        Assert.Equal("How should the target audit findings be resolved? "
            + $"Target commit `{OutsideMerge}` has no recorded checked merge.", EstateModel.BodyString(ask, "question"));
        Assert.Equal("3", Value(AuditTarget(fixture, receipt), "matched"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AProviderWithTargetHistoryAuditsSingleFormDeclarationsAtMerge()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Merged, through);
            return new(Merged, [new(DirectPush, false, baseline), new(Merged, false, DirectPush)]) { CommitHistoryRead = true };
        };
        fixture.SeedPull();

        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);

        Assert.True(merge.Ok, merge.Message);
        Assert.NotNull(merge.Audit);
        Assert.NotNull(merge.AuditAsk);
        Assert.Equal("1", Value(AuditTarget(fixture, merge.Audit), "unmatched"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnAuditAskUsesTheAvailableSpaceToNameItsFindings()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string[] commits = [.. Enumerable.Range(1, 35).Select(number => number.ToString("x40", System.Globalization.CultureInfo.InvariantCulture))];
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, commits);

        ChangeResponse audited = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(audited.Ok, audited.Message);
        RecordWritten askReceipt = Assert.IsType<RecordWritten>(audited.Ask);
        RecordEnvelope ask = fixture.Service.Session.Load().ById[askReceipt.Id];
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.All(commits, commit => Assert.Contains(commit, question, StringComparison.Ordinal));
        Assert.InRange(question.Length, 1, 4000);
        Assert.Equal(Assert.IsType<RecordWritten>(audited.Observation).Hash, ask.Subject!.Hash);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ObservingAMergeRepairsItsMissingAuditAskDespiteAnotherQuestionAboutTheAudit(bool exactSubject, bool operatorRecipient)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        Provider(fixture).TargetHistory = (baseline, _) => new(Merged, [new(DirectPush, false, baseline), new(Merged, false, DirectPush)]) { CommitHistoryRead = true };
        fixture.SeedPull();
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask"))
                throw new IOException("The audit ask write was interrupted.");
        };
        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);
        fixture.Service.BeforeValidatingRecords = null;
        Assert.True(merge.Ok, merge.Message);
        EstateModel interrupted = fixture.Service.Session.Load();
        Assert.Empty(interrupted.Current("ask"));
        RecordEnvelope audit = Assert.Single(interrupted.Current("operation"), operation =>
            operation.Body.GetProperty("target").TryGetProperty("observation", out JsonElement kind) && kind.ValueEquals("target-history"));
        Assert.Equal("observed-success", EstateModel.BodyString(audit, "status"));
        fixture.Estate.SetClock(audit.AtTime);
        string addressee = operatorRecipient ? fixture.Estate.OperatorId : fixture.Estate.BuilderId;
        RecordReference subject = exactSubject ? audit.Reference : new("operation", audit.Id, null);
        RecordEnvelope unrelated = fixture.Estate.Add("ask", fixture.Estate.OperatorId, $$"""
            {"to":"{{addressee}}","state":"open","question":"When should we review this observation?",
             "recommendation":"Discuss it at the next meeting.","consequence":"The meeting item stays open."}
            """, subject);

        ChangeResponse observed = fixture.Service.ChangesObserve(new(merge.Operation!.Id, fixture.Estate.OperatorId));

        Assert.Equal(audit.Id, observed.Audit?.Id);
        RecordWritten written = Assert.IsType<RecordWritten>(observed.AuditAsk);
        Assert.NotEqual(unrelated.Id, written.Id);
        RecordEnvelope ask = fixture.Service.Session.Load().ById[written.Id];
        Assert.Equal(audit.Reference, ask.Subject);
        Assert.Equal(fixture.Estate.OperatorId, EstateModel.BodyString(ask, "to"));
        Assert.Contains(DirectPush, EstateModel.BodyString(ask, "question")!, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnObservedOperationWithoutACheckedMergeDispatchCannotCoverAnOutsideLanding()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        ChangeResponse confirmed = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(confirmed.Ok, confirmed.Message);
        RecordEnvelope original = fixture.Service.Session.Load().ById[confirmed.Operation!.Id];
        JsonObject body = JsonNode.Parse(original.Body.GetRawText())!.AsObject();
        body["identity"] = "reported-without-a-dispatch";
        body["target"]!["pullRequest"] = "2";
        body["target"]!.AsObject().Remove("mergeCommit");
        body["evidence"] = new JsonArray();
        body.Remove("dispatchedAt");
        body.Remove("observed");
        body["status"] = "not-started";
        fixture.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-10));
        RecordEnvelope intent = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject: original.Subject);
        body["status"] = "uncertain";
        string at = RecordParser.FormatTimestamp(fixture.Estate.Clock);
        body["dispatchedAt"] = at;
        RecordEnvelope uncertain = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject: original.Subject, supersedes: intent.Id);
        body["status"] = "observed-success";
        body["target"]!["mergeCommit"] = DirectPush;
        body["observed"] = new JsonObject { ["at"] = at, ["summary"] = "An outside landing was reported under this intent." };
        fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject: original.Subject, supersedes: uncertain.Id);
        Provider(fixture).TargetHistory = (baseline, _) => new(DirectPush, [new(Merged, false, baseline), new(DirectPush, false, Merged)]) { CommitHistoryRead = true };

        ChangeResponse audited = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(audited.Ok, audited.Message);
        Assert.Equal("1", Value(AuditTarget(fixture, audited.Observation!), "unmatched"));
        Assert.NotNull(audited.Ask);
        Assert.Contains(DirectPush, EstateModel.BodyString(fixture.Service.Session.Load().ById[audited.Ask.Id], "question")!, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AuditNeedsARecordedMergeOrAnOperatorSelectedExactStartingCommit()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.Grant();
        Provider(fixture).TargetHistory = (_, _) => throw new InvalidOperationException("Refused audit must not read the host.");
        ChangeResponse missing = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId));
        ChangeResponse unauthenticated = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.BuilderId) { From = Basis });
        ChangeResponse ambiguous = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = "main" });

        Assert.All(new[] { missing, unauthenticated, ambiguous }, result =>
        {
            Assert.False(result.Ok);
            Assert.Equal("change.audit-baseline", result.Problem?.Code);
        });
        Assert.Empty(fixture.Service.Session.Load().OfType("operation"));
    }

    [Fact]
    public void AuditDefaultsToTheFirstCheckedMergeAndAnUnprovenRangeStaysUncertain()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Null(through);
            return new(OutsideMerge, [new(DirectPush, false)], Complete: true) { CommitHistoryRead = true };
        };
        ChangeResponse failed = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId));
        Assert.False(failed.Ok);
        Assert.Equal("uncertain", failed.Status);
        RecordWritten failedReceipt = Assert.IsType<RecordWritten>(failed.Observation);
        JsonElement failedTarget = AuditTarget(fixture, failedReceipt);
        Assert.Equal("false", Value(failedTarget, "complete"));
        RecordEnvelope ask = AssertPinnedAsk(fixture, failed, failedReceipt);
        Assert.Contains(Value(failedTarget, "gap"), EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);

        Provider(fixture).TargetHistory = (baseline, _) => new(baseline, []) { CommitHistoryRead = true };
        ChangeResponse recovered = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId));
        Assert.True(recovered.Ok, recovered.Message);
        Assert.Equal("true", Value(AuditTarget(fixture, recovered.Observation!), "complete"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void EachCheckedMergeAuditsFromTheLastCompletedAuditAndRaisesAnOutsideLanding(bool firstComplete, bool onDemandBetweenMerges)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string product = DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.SeedPull(pushed: false);
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Equal(Merged, through);
            return new(Merged, [new(Merged, false, baseline)], Complete: firstComplete) { CommitHistoryRead = firstComplete ? true : null };
        };
        ChangeResponse first = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.NotNull(first.Audit);
        Assert.Equal(firstComplete ? "true" : "false", Value(AuditTarget(fixture, first.Audit), "complete"));
        if (firstComplete) Assert.Null(first.AuditAsk);
        else
        {
            RecordWritten ask = Assert.IsType<RecordWritten>(first.AuditAsk);
            Assert.Contains("history could not be read", EstateModel.BodyString(fixture.Service.Session.Load().ById[ask.Id], "question"),
                StringComparison.Ordinal);
        }

        if (onDemandBetweenMerges)
        {
            Provider(fixture).TargetHistory = (baseline, through) =>
            {
                Assert.Equal(DirectPush, baseline);
                Assert.Null(through);
                return new(DirectPush, []) { CommitHistoryRead = true };
            };
            ChangeResponse audit = fixture.Service.ChangesAudit(new(product, fixture.Estate.OperatorId) { From = DirectPush });
            Assert.True(audit.Ok, audit.Message);
            Assert.Equal("0", Value(AuditTarget(fixture, audit.Observation!), "commits"));
            Assert.Null(audit.Ask);
        }

        fixture.Provider.Memory.MergeCommit = LaterMerge;
        fixture.Provider.Memory.SetTarget("Example/widget", new("main", LaterMerge, Checks(LaterMerge)));
        fixture.Provider.Memory.Set("Example/widget", new("2", "work/change", "main", Head, "open", null, Checks(Head)));
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(firstComplete ? Merged : Head, baseline);
            Assert.Equal(LaterMerge, through);
            return new(LaterMerge, firstComplete
                ? [new(DirectPush, false, baseline), new(LaterMerge, false, DirectPush)]
                : [new(Merged, false, baseline), new(DirectPush, false, Merged), new(LaterMerge, false, DirectPush)]) { CommitHistoryRead = true };
        };
        ChangeResponse later = fixture.Service.ChangesMerge(fixture.Merge with { Product = product, PullRequest = "2" });
        Assert.True(later.Ok, later.Message);
        Assert.NotNull(later.Audit);
        Assert.Equal("1", Value(AuditTarget(fixture, later.Audit), "unmatched"));
        Assert.NotNull(later.AuditAsk);
        Assert.Contains(DirectPush, EstateModel.BodyString(fixture.Service.Session.Load().ById[later.AuditAsk.Id], "question")!, StringComparison.Ordinal);

        ChangeResponse observedAgain = fixture.Service.ChangesObserve(new(later.Operation!.Id, fixture.Estate.OperatorId));
        Assert.Equal(later.Audit.Id, observedAgain.Audit?.Id);
        Assert.Equal(later.AuditAsk.Id, observedAgain.AuditAsk?.Id);
        Assert.Equal(firstComplete ? 1 : 2, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ReobservingAnIncompleteMergeAuditReadsTheSameEndpointAgain()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        int reads = 0;
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Equal(Merged, through);
            bool complete = ++reads is 2 or 3;
            return History(baseline, [DirectPush, Merged]) with { Complete = complete, CommitHistoryRead = complete };
        };
        ChangeResponse first = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.True(first.Ok, first.Message);
        RecordWritten incomplete = Assert.IsType<RecordWritten>(first.Audit);
        RecordWritten firstAsk = Assert.IsType<RecordWritten>(first.AuditAsk);
        Assert.Equal("false", Value(AuditTarget(fixture, incomplete), "complete"));

        var observe = new ChangesObserveRequest(first.Operation!.Id, fixture.Estate.OperatorId);
        ChangeResponse recovered = fixture.Service.ChangesObserve(observe);

        Assert.True(recovered.Ok, recovered.Message);
        Assert.Equal(2, reads);
        Assert.Equal(first.Operation, recovered.Operation);
        RecordWritten complete = Assert.IsType<RecordWritten>(recovered.Audit);
        Assert.NotEqual(incomplete.Id, complete.Id);
        JsonElement completeTarget = AuditTarget(fixture, complete);
        Assert.Equal("true", Value(completeTarget, "complete"));
        Assert.Equal(Head, Value(completeTarget, "baseline"));
        Assert.Equal(Merged, Value(completeTarget, "through"));
        // The direct push is still there, and the first ask names it.
        Assert.Equal(firstAsk, recovered.AuditAsk);

        ChangeResponse pinned = fixture.Service.ChangesObserve(new(incomplete.Id, fixture.Estate.OperatorId));
        Assert.Equal(incomplete, pinned.Observation);
        Assert.Equal(firstAsk, pinned.Ask);
        Assert.Equal(incomplete.Hash, fixture.Service.Session.Load().ById[firstAsk.Id].Subject?.Hash);
        ChangeResponse observedAgain = fixture.Service.ChangesObserve(observe);
        Assert.Equal(complete, observedAgain.Audit);
        Assert.Equal(recovered.AuditAsk, observedAgain.AuditAsk);
        Assert.Equal(3, reads);
        ChangeResponse reopened = fixture.Service.ChangesObserve(observe);
        Assert.Equal("false", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(reopened.Audit)), "complete"));
        Assert.NotEqual(firstAsk, reopened.AuditAsk);
        Assert.NotNull(reopened.AuditAsk);
        Assert.Equal(4, reads);
        Assert.Equal(2, fixture.Service.Session.Load().Current("ask").Count());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AuditRaisesHostRulesDriftWithAnOtherwiseCleanTarget()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        JsonObject declaration = fixture.Entry("code");
        declaration["mergeQueue"] = "required";
        declaration["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        declaration["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        string product = fixture.Declare(fixture.Product, declaration);
        Provider(fixture).TargetHistory = (baseline, _) => new(baseline, []) { CommitHistoryRead = true };
        fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.Context], MergeQueueRequired: false);

        ChangeResponse audit = fixture.Service.ChangesAudit(new(product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(audit.Ok, audit.Message);
        Assert.NotNull(audit.Ask);
        Assert.Contains("host target rules differ", EstateModel.BodyString(fixture.Service.Session.Load().ById[audit.Ask.Id], "question")!, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConfirmedMergeAuditsEvenWhenItsTargetChecksAreUnavailable(bool legacy)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string product = legacy ? fixture.Product : DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.SeedPull(pushed: false);
        fixture.Provider.AfterEffect = () => fixture.Provider.ReadUnavailable = true;
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Merged, through);
            return new(Merged, [new(DirectPush, false, baseline), new(Merged, false, DirectPush)]) { CommitHistoryRead = true };
        };

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("observed-success", merged.Status);
        Assert.Equal("uncertain", merged.CheckStatus);
        Assert.NotNull(merged.Audit);
        Assert.NotNull(merged.AuditAsk);
        Assert.Equal("1", Value(AuditTarget(fixture, merged.Audit), "unmatched"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueueAuditMatchesTheRecordedGroupLandingAndRaisesItsWorkflowChange(bool legacy)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string product = legacy ? fixture.Product : DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.SeedPull(pushed: false);
        fixture.Provider.Memory.QueueRequired = true;
        fixture.Provider.QueueWorkflowChanged = true;
        fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(Merged)) { Group = Merged });
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Equal(Merged, through);
            return new(Merged, [new(Merged, true, baseline)]) { CommitHistoryRead = true };
        };
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.NotNull(enqueued.Operation);
        fixture.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        ChangeResponse merged = fixture.Service.ChangesObserve(new(enqueued.Operation.Id, fixture.Estate.OperatorId));

        Assert.True(merged.Ok, merged.Message);
        Assert.NotNull(merged.Audit);
        JsonElement audit = AuditTarget(fixture, merged.Audit);
        Assert.Equal("1", Value(audit, "matched"));
        Assert.Equal("0", Value(audit, "unmatched"));
        Assert.Equal("1", Value(audit, "queueWorkflowChanges"));
        Assert.NotNull(merged.AuditAsk);
        string question = EstateModel.BodyString(fixture.Service.Session.Load().ById[merged.AuditAsk.Id], "question")!;
        Assert.Contains(Merged, question, StringComparison.Ordinal);
        Assert.Contains("queue workflow", question, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AMixedQueueGroupNamesTheLandingWithoutItsOwnCheckedMerge()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        fixture.Provider.Memory.QueueRequired = true;
        fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(LaterMerge)) { Group = LaterMerge });
        Provider(fixture).TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Equal(LaterMerge, through);
            return History(baseline, [Merged, LaterMerge]);
        };
        ChangeResponse queued = fixture.Service.ChangesMerge(fixture.Merge);
        fixture.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        fixture.Provider.Memory.Set("Example/widget", new("2", "work/elsewhere", "main", OutsideMerge, "merged", LaterMerge, Checks(OutsideMerge)));

        ChangeResponse result = fixture.Service.ChangesObserve(new(queued.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(result.Ok, result.Message);
        RecordWritten receipt = Assert.IsType<RecordWritten>(result.Audit);
        JsonElement target = AuditTarget(fixture, receipt);
        Assert.Equal("true", Value(target, "complete"));
        Assert.Equal("1", Value(target, "matched"));
        Assert.Equal("1", Value(target, "unmatched"));
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(result.AuditAsk?.Id, ask.Id);
        Assert.Equal(receipt.Hash, ask.Subject?.Hash);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(LaterMerge, question, StringComparison.Ordinal);
        Assert.DoesNotContain(Merged, question, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AnOutsideQueueLandingNeedsAnAskEvenWhenTheHostSaysItWasMerged()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull(pushed: false);
        fixture.Provider.Memory.Set("Example/widget", new("2", "work/elsewhere", "main", Head, "merged", OutsideMerge, Checks(Head)));
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, [OutsideMerge]);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        Assert.Equal("1", Value(AuditTarget(fixture, result.Observation!), "unmatched"));
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Contains(OutsideMerge, EstateModel.BodyString(ask, "question")!, StringComparison.Ordinal);
        Assert.Equal(result.Observation!.Hash, ask.Subject?.Hash);
    }

    [Fact]
    public void ANewlyProvedQueueEndpointAuditsTheRestOfTheGroup()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        fixture.Provider.Memory.QueueRequired = true;
        fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(Merged)));
        Provider(fixture).TargetHistory = (baseline, through) => through == LaterMerge
            ? History(baseline, [DirectPush, LaterMerge]) : History(baseline, [Merged]);
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge);
        fixture.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        ChangeResponse first = fixture.Service.ChangesObserve(new(enqueued.Operation!.Id, fixture.Estate.OperatorId));
        Assert.Equal(Merged, Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(first.Audit)), "through"));

        fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(LaterMerge)) { Group = LaterMerge });
        ChangeResponse result = fixture.Service.ChangesObserve(new(first.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(result.Ok, result.Message);
        Assert.NotEqual(first.Audit.Id, result.Audit?.Id);
        Assert.Equal(LaterMerge, Value(AuditTarget(fixture, result.Audit!), "through"));
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Contains(DirectPush, EstateModel.BodyString(ask, "question")!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompletedAutomaticAuditMustEndAtItsMergeOrObservedQueueGroup(bool queued)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        string landing = queued ? LaterMerge : Merged;
        if (queued)
        {
            fixture.Provider.Memory.QueueRequired = true;
            fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(landing)) { Group = landing });
        }
        Provider(fixture).TargetHistory = (baseline, _) => new(landing, queued ? [new(Merged, false, baseline), new(landing, false, Merged)] : [new(landing, false, baseline)]) { CommitHistoryRead = true };
        RecordEnvelope? settlement = null;
        fixture.Service.BeforeValidatingRecords = records =>
        {
            foreach (RecordEnvelope proposed in records.Select(record => record.Envelope))
            {
                string? status = EstateModel.BodyString(proposed, "status");
                if (status is not ("observed-success" or "uncertain")
                    || !proposed.Body.TryGetProperty("target", out JsonElement target)
                    || !target.TryGetProperty("observation", out JsonElement kind) || !kind.ValueEquals("target-history")) continue;
                if (status == "observed-success") settlement = proposed;
                throw new IOException("The audit settlement write was interrupted.");
            }
        };
        ChangeResponse result = fixture.Service.ChangesMerge(fixture.Merge);
        if (queued)
        {
            fixture.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
            result = fixture.Service.ChangesObserve(new(result.Operation!.Id, fixture.Estate.OperatorId));
        }
        fixture.Service.BeforeValidatingRecords = null;
        Assert.Equal("observed-success", result.Status);
        RecordEnvelope expected = Assert.IsType<RecordEnvelope>(settlement);
        Assert.Equal(landing, Value(expected.Body.GetProperty("target"), "through"));
        JsonObject changed = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        changed["target"]!["through"] = OutsideMerge;
        changed["target"]!["observedHead"] = OutsideMerge;

        WriteOutcome refused = RecordSettlement(JsonSerializer.SerializeToElement(changed));

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operation.target-history");
        if (queued)
        {
            JsonObject unpinned = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
            unpinned["target"]!.AsObject().Remove("targetRun");
            unpinned["target"]!.AsObject().Remove("targetRunHash");
            WriteOutcome unproven = RecordSettlement(JsonSerializer.SerializeToElement(unpinned));
            Assert.False(unproven.Ok);
            Assert.Contains(unproven.Problem!.Findings, finding => finding.Code == "operation.target-history");
        }
        JsonObject brokenLink = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        string first = Value(expected.Body.GetProperty("target"), "history-0");
        brokenLink["target"]!["history-0"] = first.Replace(Head, OutsideMerge, StringComparison.Ordinal);
        WriteOutcome discontinuous = RecordSettlement(JsonSerializer.SerializeToElement(brokenLink));
        Assert.False(discontinuous.Ok, "A completed receipt must keep the observed first-parent links intact.");
        Assert.Contains(discontinuous.Problem!.Findings, finding => finding.Code == "operation.target-history");

        JsonObject wrongAttention = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        wrongAttention["target"]!["attention"] = Value(expected.Body.GetProperty("target"), "attention") == "true" ? "false" : "true";
        WriteOutcome inconsistent = RecordSettlement(JsonSerializer.SerializeToElement(wrongAttention));
        Assert.False(inconsistent.Ok, "The receipt's attention flag must agree with its findings.");
        Assert.Contains(inconsistent.Problem!.Findings, finding => finding.Code == "operation.target-history");

        WriteOutcome recorded = RecordSettlement(expected.Body);
        Assert.True(recorded.Ok, recorded.Problem?.Message);
        Assert.Equal(0, fixture.Service.Validate().Errors);

        WriteOutcome RecordSettlement(JsonElement body) => fixture.Service.NewRecord(new("operation",
            fixture.Estate.OperatorId, body, $"operation:{expected.Subject!.Id}:{expected.Subject.Hash}", expected.Supersedes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedOnDemandAskRecoversThePinnedReceiptWithoutAnotherHostRead(bool observe)
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        int reads = 0;
        Provider(fixture).TargetHistory = (baseline, _) =>
        {
            reads++;
            return reads == 1 ? History(baseline, [DirectPush]) : new(baseline, []) { CommitHistoryRead = true };
        };
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId) { From = Basis };
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted ask write.");
        };
        ChangeResponse interrupted = fixture.Service.ChangesAudit(request);
        fixture.Service.BeforeValidatingRecords = null;
        Assert.False(interrupted.Ok);
        RecordWritten pinned = Assert.IsType<RecordWritten>(interrupted.Observation);
        ChangeResponse recovered = observe
            ? fixture.Service.ChangesObserve(new(pinned.Id, fixture.Estate.OperatorId))
            : fixture.Service.ChangesAudit(request);

        Assert.True(recovered.Ok, recovered.Message);
        Assert.Equal(1, reads);
        Assert.Equal(pinned, recovered.Observation);
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(pinned.Hash, ask.Subject?.Hash);
        Assert.Contains(DirectPush, EstateModel.BodyString(ask, "question")!, StringComparison.Ordinal);
        Assert.Equal(ask.Id, fixture.Service.ChangesObserve(new(pinned.Id, fixture.Estate.OperatorId)).Ask?.Id);
    }

    [Fact]
    public void ARefusedFinalAuditWriteAnswersWithTheRecordedStatus()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, [DirectPush]);
        var request = new ChangesAuditRequest(fixture.Product, fixture.Estate.OperatorId) { From = Basis };
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => EstateModel.BodyString(record.Envelope, "status") == "observed-success"))
                throw new IOException("Interrupted final audit write.");
        };
        ChangeResponse refused = fixture.Service.ChangesAudit(request);
        fixture.Service.BeforeValidatingRecords = null;

        Assert.False(refused.Ok);
        RecordWritten pending = Assert.IsType<RecordWritten>(refused.Observation);
        Assert.Equal("dispatched", EstateModel.BodyString(fixture.Service.Session.Load().ById[pending.Id], "status"));
        Assert.Equal("dispatched", refused.Status);

        ChangeResponse completed = fixture.Service.ChangesAudit(request);
        Assert.True(completed.Ok, completed.Message);
        Assert.Equal("observed-success", completed.Status);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void LegacyMergeRecordsWhyItsProviderCannotAudit()
    {
        using var fixture = new Fixture();
        fixture.SeedPull();

        ChangeResponse result = fixture.Service.ChangesMerge(fixture.Merge);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("passed", result.CheckStatus);
        Assert.Equal("false", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(result.Audit)), "complete"));
        Assert.Contains("provider has no target history", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARewriteNamesAllVerifiedNewLandingsInOneAskAndLeavesCoverageOpen()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        Provider(fixture).TargetHistory = (_, _) => new(OutsideMerge, [new(DirectPush, false, Basis), new(OutsideMerge, false, DirectPush)],
            Complete: false, BaselineMissing: true) { CommitHistoryRead = true };

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId));

        Assert.False(result.Ok);
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(result.Observation?.Hash, ask.Subject?.Hash);
        string question = EstateModel.BodyString(ask, "question")!;
        Assert.Contains(DirectPush, question, StringComparison.Ordinal);
        Assert.Contains(OutsideMerge, question, StringComparison.Ordinal);
        Assert.Contains("rewritten", question, StringComparison.Ordinal);
        Assert.Equal("false", Value(AuditTarget(fixture, result.Observation!), "complete"));
    }

    [Fact]
    public void AnOverflowAskNamesTheOmittedCountAndItsOperatorViewShowsAllCommits()
    {
        using var fixture = new Fixture(provider: new AuditProvider());
        string[] commits = [.. Enumerable.Range(1, 55).Select(number => number.ToString("x40", System.Globalization.CultureInfo.InvariantCulture))];
        Provider(fixture).TargetHistory = (baseline, _) => History(baseline, commits);

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
        string question = EstateModel.BodyString(ask, "question")!;
        int omitted = commits.Count(commit => !question.Contains(commit, StringComparison.Ordinal));
        Assert.InRange(omitted, 1, commits.Length - 1);
        Assert.Contains($"leaves out {omitted} unmatched commits", question, StringComparison.Ordinal);
        Assert.Contains("pinned observation names them all", question, StringComparison.Ordinal);
        Assert.Equal(result.Observation!.Hash, ask.Subject?.Hash);
        JsonElement evidence = fixture.Service.Asks(fixture.Estate.OperatorId).Json.GetProperty("principals")[0]
            .GetProperty("delivered")[0].GetProperty("subjectEvidence");
        Assert.All(commits, commit => Assert.Contains(evidence.EnumerateArray(), item => item.GetString()!.Contains(commit, StringComparison.Ordinal)));
    }

    private static AuditProvider Provider(Fixture fixture) => (AuditProvider)fixture.Provider;

    internal sealed class AuditProvider : ControlledProvider, ITargetHistoryProvider
    {
        internal string? TargetAuditVisibility { get; set; } = "private";
        internal Func<string, string?, TargetHistoryObservation> TargetHistory { get; set; } =
            (baseline, through) => through is not null && through != baseline ? History(baseline, [through]) : new(baseline, []) { CommitHistoryRead = true };
        public string? ObserveVisibility(string destination) => TargetAuditVisibility;
        public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
            CancellationToken cancellationToken = default) => TargetHistory(baseline, through);
    }

    private static TargetHistoryObservation History(string baseline, string[] commits) =>
        new(commits[^1], [.. commits.Select((commit, index) => new TargetHistoryCommit(commit, false, index == 0 ? baseline : commits[index - 1]))]) { CommitHistoryRead = true };

    private static string DeclareAudit(Fixture fixture)
    {
        RecordWritten device = Assert.IsType<RecordWritten>(fixture.Service.DeviceCreate(new(fixture.Estate.OperatorId, "Audit test device", "file")).Written);
        Assert.True(fixture.Service.DeviceAdmit(new(device.Id, fixture.Estate.OperatorId, "Admit the audit test device.")).Ok);
        var signer = new Vericairn.Records.Signing.StoreSigner(
            new Vericairn.Records.Signing.FileKeyStore(Vericairn.Records.Signing.VericairnHome.Path()), device.Id);
        fixture.Estate.SetClock(DateTimeOffset.UtcNow);
        return CheckedPushStatusTests.DeclareHostStatusRelaxation(fixture, fixture.Product, signer, out _);
    }

    private static JsonElement AuditTarget(Fixture fixture, RecordWritten audit) => fixture.Service.Session.Load().ById[audit.Id].Body.GetProperty("target");
    private static string Value(JsonElement value, string name) => value.GetProperty(name).GetString()!;
}
