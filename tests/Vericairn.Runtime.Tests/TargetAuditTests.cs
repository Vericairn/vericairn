// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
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
        using var fixture = new Fixture();
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        fixture.Provider.TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Basis, baseline);
            Assert.Null(through);
            return new(OutsideMerge, [new(Merged, false), new(DirectPush, false), new(OutsideMerge, true)]);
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

    [Theory]
    [InlineData(RepositoryVisibility.Public, false, true, true)]
    [InlineData(RepositoryVisibility.Unavailable, false, false, false)]
    [InlineData(RepositoryVisibility.Private, true, false, false)]
    public void OnDemandAuditUsesTheTypedVisibilityObservation(RepositoryVisibility visibility, bool fails, bool complete, bool raisesAsk)
    {
        using var fixture = new Fixture();
        fixture.Provider.TargetHistory = (baseline, _) => new(baseline, []);
        fixture.Provider.Memory.HostVisibility = visibility;
        fixture.Provider.VisibilityReadFails = fails;

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.Equal(complete, result.Ok);
        Assert.Equal(complete ? "observed-success" : "uncertain", result.Status);
        Assert.Equal("Example/widget", Assert.Single(fixture.Provider.VisibilityReads));
        RecordWritten observation = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, observation);
        Assert.Equal(Basis, Value(target, "observedHead"));
        Assert.Equal("0", Value(target, "commits"));
        Assert.Equal("0", Value(target, "unmatched"));
        Assert.Equal("private", Value(target, "recordedVisibility"));
        if (raisesAsk)
        {
            Assert.Equal("public", Value(target, "hostVisibility"));
            RecordEnvelope ask = Assert.Single(fixture.Service.Session.Load().Current("ask"));
            Assert.Equal(ask.Id, Assert.IsType<RecordWritten>(result.Ask).Id);
            Assert.Equal(new RecordReference("operation", observation.Id, observation.Hash), ask.Subject);
            Assert.Equal(fixture.Estate.OperatorId, EstateModel.BodyString(ask, "to"));
            Assert.Contains("public visibility", EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        }
        else
        {
            Assert.False(target.TryGetProperty("hostVisibility", out _));
            Assert.Null(result.Ask);
            Assert.Empty(fixture.Service.Session.Load().Current("ask"));
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("approved-none", false, true)]
    [InlineData("approved-none", true, true)]
    [InlineData("unmarked-none", false, false)]
    [InlineData("required", false, false)]
    public void OnDemandAuditNeedsRuleEvidenceWithoutAPolicyUnlessItsDeclarationApprovesNoHostStatus(string hostStatus, bool policyInstalled, bool complete)
    {
        using var fixture = new Fixture(checkedCompatibility: false);
        string product = hostStatus == "required" ? DeclareHostStatus(fixture) : DeclareAudit(fixture, marked: hostStatus == "approved-none");
        UseMemoryHost(fixture, policyInstalled);
        fixture.Provider.Memory.SetTargetHistory("Example/widget", "main", Basis, new(Basis, []));

        ChangeResponse result = fixture.Service.ChangesAudit(new(product, fixture.Estate.OperatorId) { From = Basis });

        // Both host reads succeed, so only the missing rule evidence can leave the audit incomplete.
        RecordWritten observation = Assert.IsType<RecordWritten>(result.Observation);
        JsonElement target = AuditTarget(fixture, observation);
        Assert.Equal(Basis, Value(target, "observedHead"));
        Assert.Equal("private", Value(target, "hostVisibility"));
        Assert.Equal("private", Value(target, "recordedVisibility"));
        AssertRuleEvidence(fixture, observation, complete);
        Assert.Equal(complete, result.Ok);
        Assert.Equal(complete ? "observed-success" : "uncertain", result.Status);
        Assert.Null(result.Ask);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("after", true, false)]
    [InlineData("after", true, true)]
    [InlineData("after", false, false)]
    [InlineData("after", false, true)]
    [InlineData("at", true, false)]
    [InlineData("at", true, true)]
    [InlineData("at", false, false)]
    [InlineData("at", false, true)]
    [InlineData("before", true, false)]
    [InlineData("before", true, true)]
    [InlineData("before", false, false)]
    [InlineData("before", false, true)]
    public void AnAuditOfATargetWithACheckedMergeNeedsAPolicyOnlyWhenTheMergeRunsIt(string landing, bool onDemand, bool policyInstalled)
    {
        // The first checked merge lands after, at or before the audit's baseline. An on-demand audit starts at the operator's commit, by
        // default the first merge's base. A merge's audit starts where the last completed one ended, so later merges move its baseline on.
        string lastMerge = new('9', 40);
        (string[] merges, string baseline, string[] range) = (landing, onDemand) switch
        {
            ("after", _) => (new[] { Merged }, Head, new[] { Merged }),
            ("at", true) => ([Merged], Merged, []),
            ("before", true) => ([Merged], DirectPush, []),
            ("at", false) => ([Merged, LaterMerge], Merged, [LaterMerge]),
            _ => ([Merged, LaterMerge, lastMerge], LaterMerge, [lastMerge]),
        };
        using var fixture = new Fixture();
        string product = DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        ChangeResponse merged = null!;
        for (int index = 0; index < merges.Length; index++)
        {
            string number = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool complete = index == merges.Length - 2;
            fixture.Provider.Memory.MergeCommit = merges[index];
            fixture.Provider.Memory.SetTarget("Example/widget", new("main", merges[index], Checks(merges[index])));
            fixture.Provider.Memory.Set("Example/widget", new(number, "work/change", "main", Head, "open", null, Checks(Head)));
            // Only the audit before the last merge reads the history. The last merge's own cannot, so observing that merge audits it again.
            TargetHistoryCommit[] landed = [.. merges[..(index + 1)].Select(commit => new TargetHistoryCommit(commit, false))];
            fixture.Provider.TargetHistory = complete ? (_, through) => new(through!, landed) : null;
            merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product, PullRequest = number });
            Assert.Equal(complete ? "true" : "false", Value(AuditTarget(fixture, Assert.IsType<RecordWritten>(merged.Audit)), "complete"));
        }
        UseMemoryHost(fixture, policyInstalled);
        fixture.Provider.Memory.SetTargetHistory("Example/widget", "main", baseline,
            new(range.LastOrDefault() ?? baseline, [.. range.Select(commit => new TargetHistoryCommit(commit, false))]), onDemand ? null : merges[^1]);

        ChangeResponse audited = onDemand
            ? fixture.Service.ChangesAudit(new(product, fixture.Estate.OperatorId) { From = landing == "after" ? null : baseline })
            : fixture.Service.ChangesObserve(new(merged.Operation!.Id, fixture.Estate.OperatorId));

        // Both host reads succeed, so only the missing rule evidence can leave the audit incomplete.
        RecordWritten observation = Assert.IsType<RecordWritten>(onDemand ? audited.Observation : audited.Audit);
        JsonElement target = AuditTarget(fixture, observation);
        Assert.Equal(baseline, Value(target, "baseline"));
        Assert.Equal(range.LastOrDefault() ?? baseline, Value(target, "observedHead"));
        Assert.Equal(range.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), Value(target, "matched"));
        Assert.Equal("0", Value(target, "unmatched"));
        Assert.Equal("private", Value(target, "hostVisibility"));
        AssertRuleEvidence(fixture, observation, complete: onDemand || policyInstalled);
        Assert.Null(onDemand ? audited.Ask : audited.AuditAsk);
        if (onDemand) Assert.Equal("observed-success", audited.Status);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(RepositoryVisibility.Public, "public", false)]
    [InlineData(RepositoryVisibility.Private, "private", true)]
    public void OnDemandAuditPinsTheCurrentSameLocationRepository(RepositoryVisibility visibility, string hostVisibility, bool raisesAsk)
    {
        using var fixture = new Fixture();
        fixture.Estate.AdmitFileSigner();
        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        string refs = ContentHash.Sha256("fixture advertised refs"u8);
        fixture.Adapter.HistorySnapshot = new(refs, new("fixture-scanner", "1.2.3", refs, "passed", 0), []);
        fixture.Adapter.ObservedHistory = refs;
        ChangeResponse scanned = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));
        Assert.True(scanned.Ok, scanned.Message);
        JsonObject revised = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        revised["visibility"] = "public";
        WriteOutcome publication = fixture.Service.NewRecord(new("resource", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(revised), Supersedes: repository.Id));
        Assert.True(publication.Ok, publication.Problem?.Message);
        RecordWritten effective = Assert.IsType<RecordWritten>(publication.Written);
        fixture.Provider.TargetHistory = (baseline, _) => new(baseline, []);
        fixture.Provider.Memory.HostVisibility = visibility;

        ChangeResponse result = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });

        Assert.True(result.Ok, result.Message);
        RecordWritten observation = Assert.IsType<RecordWritten>(result.Observation);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope audit = model.ById[observation.Id];
        Assert.Equal(observation.Hash, audit.ComputedHash);
        Assert.True(SignatureChecks.IsAuthentic(model, audit));
        if (raisesAsk)
        {
            RecordEnvelope ask = model.ById[Assert.IsType<RecordWritten>(result.Ask).Id];
            Assert.Equal(audit.Reference, ask.Subject);
            Assert.True(SignatureChecks.IsAuthentic(model, ask));
            Assert.Contains("The repository resource records public.", EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        }
        else Assert.Null(result.Ask);

        JsonElement target = audit.Body.GetProperty("target");
        Assert.Equal(repository.Id, Value(target, "repository"));
        Assert.Equal(repository.ComputedHash, Value(target, "repositoryHash"));
        Assert.Equal(effective.Id, Value(target, "visibilityRepository"));
        Assert.Equal(effective.Hash, Value(target, "visibilityRepositoryHash"));
        Assert.Equal(EstateModel.BodyString(model.ById[effective.Id], "visibility"), Value(target, "recordedVisibility"));
        Assert.Equal(hostVisibility, Value(target, "hostVisibility"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false, true, "private")]
    [InlineData(true, false, "private")]
    [InlineData(true, true, "public")]
    public void ATargetAuditWithAnInvalidVisibilityPinIsRefused(bool includeRepository, bool matchingHash, string recordedVisibility)
    {
        using var fixture = new Fixture();
        fixture.Estate.AdmitFileSigner();
        RecordEnvelope repository = Assert.Single(fixture.Estate.Load().Current("resource"));
        fixture.Provider.TargetHistory = (baseline, _) => new(baseline, []);
        RecordEnvelope? settlement = null;
        fixture.Service.BeforeValidatingRecords = records =>
        {
            foreach (RecordEnvelope record in records.Select(item => item.Envelope))
            {
                string? status = EstateModel.BodyString(record, "status");
                if (status is not ("observed-success" or "uncertain")
                    || !record.Body.TryGetProperty("target", out JsonElement target)
                    || !target.TryGetProperty("observation", out JsonElement kind) || !kind.ValueEquals("target-history")) continue;
                if (status == "observed-success") settlement = record;
                throw new IOException("The audit settlement write was interrupted.");
            }
        };
        fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Basis });
        fixture.Service.BeforeValidatingRecords = null;

        RecordEnvelope expected = Assert.IsType<RecordEnvelope>(settlement);
        JsonObject body = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonObject facts = body["target"]!.AsObject();
        if (includeRepository) facts["visibilityRepository"] = repository.Id;
        else facts.Remove("visibilityRepository");
        facts["visibilityRepositoryHash"] = matchingHash ? repository.ComputedHash : expected.ComputedHash;
        facts["recordedVisibility"] = recordedVisibility;

        WriteOutcome refused = RecordSettlement();

        Assert.False(refused.Ok);
        Assert.Contains(refused.Problem!.Findings, finding => finding.Code == "operation.target-history");
        facts.Remove("visibilityRepository");
        facts.Remove("visibilityRepositoryHash");
        facts["recordedVisibility"] = "private";
        WriteOutcome historical = RecordSettlement();
        Assert.True(historical.Ok, historical.Problem?.Message);
        Assert.Equal(0, fixture.Service.Validate().Errors);

        WriteOutcome RecordSettlement() => fixture.Service.NewRecord(new("operation", fixture.Estate.OperatorId,
            JsonSerializer.SerializeToElement(body), $"product:{fixture.Product}", expected.Supersedes));
    }

    [Fact]
    public void AProviderWithTargetHistoryAuditsSingleFormDeclarationsAtMerge()
    {
        using var fixture = new Fixture();
        fixture.Provider.SupportsTargetAudit = true;
        fixture.Provider.TargetHistory = (_, through) =>
        {
            Assert.Equal(Merged, through);
            return new(Merged, [new(DirectPush, false), new(Merged, false)]);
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
        using var fixture = new Fixture();
        string[] commits = [.. Enumerable.Range(1, 35).Select(number => number.ToString("x40", System.Globalization.CultureInfo.InvariantCulture))];
        fixture.Provider.TargetHistory = (_, _) => new(commits[^1], commits.Select(commit => new TargetHistoryCommit(commit, false)).ToArray());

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
        using var fixture = new Fixture();
        fixture.Provider.SupportsTargetAudit = true;
        fixture.Provider.TargetHistory = (_, _) => new(Merged, [new(DirectPush, false), new(Merged, false)]);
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
        using var fixture = new Fixture();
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
        fixture.Provider.TargetHistory = (_, _) => new(DirectPush, [new(Merged, false), new(DirectPush, false)]);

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
        using var fixture = new Fixture();
        fixture.Grant();
        fixture.Provider.TargetHistory = (_, _) => throw new InvalidOperationException("Refused audit must not read the host.");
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
        using var fixture = new Fixture();
        fixture.SeedPull();
        Assert.True(fixture.Service.ChangesMerge(fixture.Merge).Ok);
        fixture.Provider.TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Null(through);
            return new(OutsideMerge, [new(DirectPush, false)], Complete: true);
        };
        ChangeResponse failed = fixture.Service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId));
        Assert.False(failed.Ok);
        Assert.Equal("uncertain", failed.Status);
        Assert.Null(failed.Ask);
        Assert.Equal("false", Value(AuditTarget(fixture, failed.Observation!), "complete"));

        fixture.Provider.TargetHistory = (baseline, _) => new(baseline, []);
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
        using var fixture = new Fixture();
        string product = DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.SeedPull(pushed: false);
        fixture.Provider.TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Equal(Merged, through);
            return new(Merged, [new(Merged, false)], Complete: firstComplete);
        };
        ChangeResponse first = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.NotNull(first.Audit);
        Assert.Equal(firstComplete ? "true" : "false", Value(AuditTarget(fixture, first.Audit), "complete"));
        Assert.Null(first.AuditAsk);

        if (onDemandBetweenMerges)
        {
            fixture.Provider.TargetHistory = (baseline, through) =>
            {
                Assert.Equal(DirectPush, baseline);
                Assert.Null(through);
                return new(DirectPush, []);
            };
            ChangeResponse audit = fixture.Service.ChangesAudit(new(product, fixture.Estate.OperatorId) { From = DirectPush });
            Assert.True(audit.Ok, audit.Message);
            Assert.Equal("0", Value(AuditTarget(fixture, audit.Observation!), "commits"));
            Assert.Null(audit.Ask);
        }

        fixture.Provider.Memory.MergeCommit = LaterMerge;
        fixture.Provider.Memory.SetTarget("Example/widget", new("main", LaterMerge, Checks(LaterMerge)));
        fixture.Provider.Memory.Set("Example/widget", new("2", "work/change", "main", Head, "open", null, Checks(Head)));
        fixture.Provider.TargetHistory = (baseline, through) =>
        {
            Assert.Equal(firstComplete ? Merged : Head, baseline);
            Assert.Equal(LaterMerge, through);
            return new(LaterMerge, firstComplete
                ? [new(DirectPush, false), new(LaterMerge, false)]
                : [new(Merged, false), new(DirectPush, false), new(LaterMerge, false)]);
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
        Assert.Single(fixture.Service.Session.Load().Current("ask"));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AuditRaisesHostRulesDriftWithAnOtherwiseCleanTarget()
    {
        using var fixture = new Fixture();
        JsonObject declaration = fixture.Entry("code");
        declaration["mergeQueue"] = "required";
        declaration["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        declaration["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        string product = fixture.Declare(fixture.Product, declaration);
        fixture.Provider.TargetHistory = (baseline, _) => new(baseline, []);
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
        using var fixture = new Fixture();
        fixture.Provider.SupportsTargetAudit = legacy;
        string product = legacy ? fixture.Product : DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.SeedPull(pushed: false);
        fixture.Provider.AfterEffect = () => fixture.Provider.ReadUnavailable = true;
        fixture.Provider.TargetHistory = (_, through) =>
        {
            Assert.Equal(Merged, through);
            return new(Merged, [new(DirectPush, false), new(Merged, false)]);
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
        using var fixture = new Fixture();
        fixture.Provider.SupportsTargetAudit = legacy;
        string product = legacy ? fixture.Product : DeclareAudit(fixture);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.SeedPull(pushed: false);
        fixture.Provider.Memory.QueueRequired = true;
        fixture.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, Checks(Head)) { TargetHead = Head });
        fixture.Provider.QueueWorkflowChanged = true;
        fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(LaterMerge)) { Group = LaterMerge });
        fixture.Provider.TargetHistory = (baseline, through) =>
        {
            Assert.Equal(Head, baseline);
            Assert.Equal(LaterMerge, through);
            return new(LaterMerge, [new(Merged, false), new(LaterMerge, true)]);
        };
        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });
        Assert.NotNull(enqueued.Operation);
        fixture.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        ChangeResponse merged = fixture.Service.ChangesObserve(new(enqueued.Operation.Id, fixture.Estate.OperatorId));

        Assert.True(merged.Ok, merged.Message);
        Assert.NotNull(merged.Audit);
        JsonElement audit = AuditTarget(fixture, merged.Audit);
        Assert.Equal("2", Value(audit, "matched"));
        Assert.Equal("0", Value(audit, "unmatched"));
        Assert.Equal("1", Value(audit, "queueWorkflowChanges"));
        Assert.NotNull(merged.AuditAsk);
        string question = EstateModel.BodyString(fixture.Service.Session.Load().ById[merged.AuditAsk.Id], "question")!;
        Assert.Contains(LaterMerge, question, StringComparison.Ordinal);
        Assert.Contains("queue workflow", question, StringComparison.Ordinal);
        Assert.Contains(fixture.Service.Session.Load().ById[merged.Operation!.Id].Body.GetProperty("evidence").EnumerateArray(),
            entry => Value(entry, "summary").Contains($"Pull request 1 at `{Head}` changes", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompletedAutomaticAuditMustEndAtItsMergeOrObservedQueueGroup(bool queued)
    {
        using var fixture = new Fixture();
        fixture.Provider.SupportsTargetAudit = true;
        fixture.SeedPull();
        string landing = queued ? LaterMerge : Merged;
        if (queued)
        {
            fixture.Provider.Memory.QueueRequired = true;
            fixture.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged, Checks(landing)) { Group = landing });
        }
        fixture.Provider.TargetHistory = (_, _) => new(landing, queued ? [new(Merged, false), new(landing, false)] : [new(landing, false)]);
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
        WriteOutcome recorded = RecordSettlement(expected.Body);
        Assert.True(recorded.Ok, recorded.Problem?.Message);
        Assert.Equal(0, fixture.Service.Validate().Errors);

        WriteOutcome RecordSettlement(JsonElement body) => fixture.Service.NewRecord(new("operation",
            fixture.Estate.OperatorId, body, $"operation:{expected.Subject!.Id}", expected.Supersedes));
    }

    // The in-memory host supplies no check policy of its own, so only an installed pack can read the target rules.
    private static void UseMemoryHost(Fixture fixture, bool policyInstalled)
    {
        fixture.Service.Providers = new();
        fixture.Service.Providers.Register(fixture.Provider.Memory);
        if (policyInstalled) SoftwareEffectReviews.RegisterCheckedCompatibility(fixture.Service.Providers);
    }

    private static void AssertRuleEvidence(Fixture fixture, RecordWritten audit, bool complete)
    {
        JsonElement body = fixture.Service.Session.Load().ById[audit.Id].Body;
        Assert.Equal(complete ? "true" : "false", Value(body.GetProperty("target"), "complete"));
        Assert.Equal(!complete, body.GetProperty("evidence").EnumerateArray()
            .Any(entry => Value(entry, "summary").Contains("required host rules could not be observed completely", StringComparison.Ordinal)));
    }

    private static string DeclareHostStatus(Fixture fixture)
    {
        JsonObject entry = fixture.Entry("code");
        entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        return fixture.Declare(fixture.Product, entry);
    }

    private static string DeclareAudit(Fixture fixture, bool marked = true)
    {
        string decision = Value(fixture.Grant().Body, "basis");
        JsonObject entry = fixture.Entry("code");
        entry["settings"] = new JsonObject { ["hostStatus"] = "none" };
        if (marked) entry["settings"]!["requiresReader"] = true;
        entry["relaxations"] = new JsonArray(new JsonObject { ["setting"] = "hostStatus", ["reason"] = "Use the recorded merge audit.", ["decision"] = decision });
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        return fixture.Declare(fixture.Product, signing.Signer, entry);
    }

    private static JsonElement AuditTarget(Fixture fixture, RecordWritten audit) => fixture.Service.Session.Load().ById[audit.Id].Body.GetProperty("target");
    private static string Value(JsonElement value, string name) => value.GetProperty(name).GetString()!;
}
