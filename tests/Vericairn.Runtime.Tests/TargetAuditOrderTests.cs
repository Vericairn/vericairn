// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using static Vericairn.Runtime.Tests.ChangesFlowTests;
using static Vericairn.Runtime.Tests.TargetAuditGapTests;

namespace Vericairn.Runtime.Tests;

/// <summary>What an audit asks depends on what was recorded before it: which step stopped, which route came next, and what was read in between.</summary>
public sealed class TargetAuditOrderTests
{
    private static readonly string DirectPush = new('d', 40);
    private static readonly string OutsideMerge = new('e', 40);
    private static readonly string LaterMerge = new('f', 40);
    // The target's first-parent line, oldest first.
    private static readonly string[] Line = [Basis, Head, DirectPush, OutsideMerge, LaterMerge];
    private const string Unread = "An older parent could not be read.";

    [Theory]
    [InlineData("a checked merge that lands later", true)]
    [InlineData("an audit from the same start to a later tip", true)]
    [InlineData("an audit from an earlier start to a later tip", true)]
    [InlineData("two audits that meet inside the interval", true)]
    [InlineData("an audit whose queue workflow could not be read", true)]
    [InlineData("an audit of a part of the interval", false)]
    [InlineData("an audit with a gap at a later tip", false)]
    [InlineData("nothing", false)]
    public void AGapAsksAgainOnlyWhenLaterEvidenceClosedItsInterval(string evidence, bool closes)
    {
        using var host = new Host();
        host.Unreadable.Add((Head, OutsideMerge));
        host.Tip = OutsideMerge;
        ChangeResponse first = host.Audit(Head, 4);
        AssertGap(host.Fixture, first.Observation, first.Ask, Unread);
        Assert.Contains(OutsideMerge, host.Question(first.Ask), StringComparison.Ordinal);

        // The first ask names the commit that the gap's audit placed. What comes later asks about the other commits only.
        host.Tip = LaterMerge;
        switch (evidence)
        {
            case "a checked merge that lands later":
                ChangeResponse merge = host.Merge("1", LaterMerge);
                Assert.Contains(DirectPush, host.Question(merge.AuditAsk), StringComparison.Ordinal);
                Assert.DoesNotContain(OutsideMerge, host.Question(merge.AuditAsk), StringComparison.Ordinal);
                Assert.Equal("true", host.Fact(merge.Audit, "complete"));
                break;
            case "an audit from the same start to a later tip":
                Assert.True(host.Audit(Head, 4).Ok);
                break;
            case "an audit from an earlier start to a later tip":
                Assert.True(host.Audit(Basis, 4).Ok);
                break;
            case "two audits that meet inside the interval":
                host.Tip = DirectPush;
                Assert.True(host.Audit(Head, 4).Ok);
                host.Tip = LaterMerge;
                Assert.True(host.Audit(DirectPush, 4).Ok);
                break;
            case "an audit whose queue workflow could not be read":
                host.WorkflowUnread = true;
                Assert.False(host.Audit(Head, 4).Ok);
                host.WorkflowUnread = false;
                break;
            case "an audit of a part of the interval":
                Assert.True(host.Audit(DirectPush, 4).Ok);
                break;
            case "an audit with a gap at a later tip":
                host.Unreadable.Add((Head, LaterMerge));
                ChangeResponse other = host.Audit(Head, 4);
                Assert.NotEqual(first.Ask, other.Ask);
                break;
        }

        // The audit of a part placed the newest commit. The branch is at an older one now, so a receipt says that the newest is gone. What
        // cannot be read again still closes nothing.
        host.Tip = OutsideMerge;
        bool gone = evidence == "an audit of a part of the interval";
        ChangeResponse returned = host.Audit(Head, closes ? 4 : gone ? 3 : 0);
        if (closes)
        {
            AssertGap(host.Fixture, returned.Observation, returned.Ask, Unread);
            Assert.NotEqual(first.Ask, returned.Ask);
            Assert.DoesNotContain("Target commit", host.Question(returned.Ask), StringComparison.Ordinal);
        }
        else
        {
            if (gone) Assert.NotEqual(first.Observation, returned.Observation);
            else Assert.Equal(first.Observation, returned.Observation);
            Assert.Equal(first.Ask, returned.Ask);
        }
        ChangeResponse repeated = host.Audit(Head, 0);
        Assert.Equal(returned.Observation, repeated.Observation);
        Assert.Equal(returned.Ask, repeated.Ask);
        host.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatWasProvenBeforeAGapNeverHelpsToCloseIt(bool sideParent)
    {
        string side = new('9', 40);
        using var host = new Host();
        Func<string, string?, TargetHistoryObservation> whole = host.Provider.TargetHistory;
        bool sideUnread = false;
        if (sideParent)
            host.Provider.TargetHistory = (baseline, through) =>
            {
                // The side commit came in at the first landing. When it cannot be read, every first-parent link is still intact.
                TargetHistoryObservation observed = whole(baseline, through);
                if (baseline != Head) return observed;
                return sideUnread && host.Tip == OutsideMerge
                    ? observed with { Complete = false, Reason = Unread, CommitHistoryRead = false }
                    : observed with { AdditionalCommits = [new(side, DirectPush, [Head])] };
            };
        host.Tip = DirectPush;
        Assert.True(host.Audit(Head, 4).Ok);
        if (sideParent) sideUnread = true;
        else host.Unreadable.Add((Head, OutsideMerge));
        host.Tip = OutsideMerge;
        ChangeResponse first = host.Audit(Head, 4);
        AssertGap(host.Fixture, first.Observation, first.Ask, Unread);

        // The start of the interval was read before the gap. Reading only the rest of it now shows nothing about what the gap lacks.
        for (int time = 0; time < 2; time++)
        {
            Assert.True(host.Audit(DirectPush, 3).Ok);
            ChangeResponse repeated = host.Audit(Head, 0);
            Assert.Equal((first.Observation, first.Ask), (repeated.Observation, repeated.Ask));
        }

        // The start is read again too. Now later audits cover the whole interval, and the gap is a new one.
        host.Tip = DirectPush;
        Assert.True(host.Audit(Head, 3).Ok);
        host.Tip = OutsideMerge;
        ChangeResponse returned = host.Audit(Head, 4);
        Assert.NotEqual(first.Ask, returned.Ask);
        Assert.Equal(returned.Ask, host.Audit(Head, 0).Ask);
        host.Valid();
    }

    [Fact]
    public void AnAuditFromElsewhereThatReadBeforeTheGapDoesNotCloseIt()
    {
        using var host = new Host(custody: false);
        host.Unreadable.Add((Head, OutsideMerge));
        host.Tip = LaterMerge;
        ChangeResponse complete = host.Fixture.Service.ChangesAudit(host.Request(Head));
        Assert.True(complete.Ok, complete.Message);
        RecordEnvelope earlier = host.Record(complete.Observation);
        host.Tip = OutsideMerge;
        ChangeResponse gap = host.Fixture.Service.ChangesAudit(host.Request(Head));

        // Another clone's audit of the whole interval arrives. Its record is later than the gap, and it says that it observed earlier.
        EstateModel model = host.Fixture.Service.Session.Load();
        string? supersedes = null;
        foreach (RecordEnvelope revision in model.Chain(earlier).Select(id => model.ById[id]))
        {
            JsonObject body = JsonNode.Parse(revision.Body.GetRawText())!.AsObject();
            body["identity"] = "change-audit:another-clone";
            if (body["dispatchedAt"] is not null) body["dispatchedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
            if (body["observed"] is JsonObject observed) observed["at"] = "2026-01-01T00:00:00Z";
            WriteOutcome written = host.Fixture.Service.NewRecord(new("operation", host.By, JsonSerializer.SerializeToElement(body),
                $"product:{revision.Subject!.Id}:{revision.Subject.Hash}", supersedes));
            Assert.True(written.Ok, string.Join(' ', written.Problem?.Findings.Select(finding => finding.Message) ?? []));
            supersedes = written.Written!.Id;
        }
        Assert.NotNull(host.Fixture.Service.ChangesObserve(new(supersedes!, host.By)).Ask);

        // The gap keeps its ask. The other clone's audit named a newer commit, and a receipt says that the branch is without it.
        ChangeResponse repeated = host.Fixture.Service.ChangesAudit(host.Request(Head));
        Assert.Equal(gap.Ask, repeated.Ask);
        Assert.NotEqual(gap.Observation, repeated.Observation);
        ChangeResponse again = host.Fixture.Service.ChangesAudit(host.Request(Head));
        Assert.Equal((repeated.Observation, gap.Ask), (again.Observation, again.Ask));
        host.Valid();
    }

    [Theory]
    [InlineData("history unread", "rewritten", 2)]
    [InlineData("history unread", "history unread, later part", 2)]
    [InlineData("history unread, part placed", "rewritten", 2)]
    // The second cause reads every commit, so it closes the first gap each time, and the first gap comes back three times.
    [InlineData("history unread", "workflow unread", 5)]
    public void TwoCausesThatTakeTurnsAskOnceEachUntilOneClosesTheOther(string one, string other, int asks)
    {
        foreach (bool merge in new[] { false, true })
        {
            using var host = new Host(custody: false);
            string cause = one;
            host.Tip = OutsideMerge;
            Func<string, string?, TargetHistoryObservation> whole = host.Provider.TargetHistory;
            host.Provider.TargetHistory = (baseline, through) => (baseline, through ?? host.Tip) != (Head, OutsideMerge) ? whole(baseline, through)
                : Reading(cause, OutsideMerge, [DirectPush, OutsideMerge], cause.EndsWith("placed", StringComparison.Ordinal) ? 1 : 2);
            if (merge) host.Merge("1", Head);
            ChangeResponse? merged = merge ? host.Merge("2", OutsideMerge) : null;
            var answers = new List<(string Cause, RecordWritten? Audit, RecordWritten? Ask)>();
            for (int look = 0; look < 8; look++)
            {
                cause = look % 2 == 0 ? one : other;
                ChangeResponse answer = merge ? host.Observe(merged!, null) : host.Fixture.Service.ChangesAudit(host.Request(Head));
                answers.Add((cause, merge ? answer.Audit : answer.Observation, merge ? answer.AuditAsk : answer.Ask));
            }
            Assert.All(answers, answer => Assert.Contains(Sentence(answer.Cause), host.Question(answer.Ask), StringComparison.Ordinal));
            Assert.All(answers, answer => Assert.Contains(Sentence(answer.Cause), host.Fact(answer.Audit, "gap"), StringComparison.Ordinal));
            Assert.Equal(asks, answers.Select(answer => answer.Ask).Distinct().Count());
            Assert.Equal(asks, host.Asks().Length);
            host.Valid();
        }
    }

    [Theory]
    [InlineData("rewritten")]
    [InlineData("history unread")]
    [InlineData("workflow unread")]
    [InlineData("visibility")]
    [InlineData("visibility unread")]
    [InlineData("rule")]
    [InlineData("workflow changed")]
    [InlineData("nothing else")]
    [InlineData("rewritten|visibility")]
    [InlineData("rewritten|rule")]
    [InlineData("rewritten|workflow changed")]
    [InlineData("history unread|rule")]
    [InlineData("history unread|visibility unread")]
    [InlineData("workflow unread|visibility")]
    [InlineData("visibility|rule")]
    [InlineData("rule|workflow changed")]
    public void TheQuestionSaysWhatIsWrongThenTheCountsThenTheCommits(string kinds)
    {
        string[] found = kinds.Split('|');
        int changes = found.Contains("workflow changed") ? 2 : 0;
        string reading = found.FirstOrDefault(kind => kind is "rewritten" or "history unread" or "workflow unread") ?? "whole";
        foreach (int count in new[] { 5, 45, 60, 100, 300 })
        {
            using var host = new Host(queue: true, custody: false);
            if (found.Contains("rule")) host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
            if (found.Contains("visibility")) host.Provider.TargetAuditVisibility = "public";
            if (found.Contains("visibility unread")) host.Provider.TargetAuditVisibility = null;
            int next = 1;
            string[] commits = Commits();
            ChangeResponse audit = host.Fixture.Service.ChangesAudit(host.Request(Head));
            string text = host.Question(audit.Ask);
            Assert.InRange(text.Length, 1, 4000);
            int first = text.IndexOf("Target commit `", StringComparison.Ordinal);
            Assert.All(found.Select(Sentence).Where(sentence => sentence.Length > 0), sentence =>
                Assert.InRange(text.IndexOf(sentence, StringComparison.Ordinal), 0, first));
            // Everything that is not named is counted.
            int named = commits.Count(commit => text.Contains($"`{commit}` has no recorded checked merge.", StringComparison.Ordinal));
            int workflows = commits.Count(commit => text.Contains($"`{commit}` changed the checked-push queue workflow.", StringComparison.Ordinal));
            string left = string.Join(" and ", new[]
            {
                named < count ? $"{count - named} unmatched commits" : null, workflows < changes ? $"{changes - workflows} queue workflow changes" : null,
            }.OfType<string>());
            if (count == 5) Assert.Equal((5, changes), (named, workflows));
            else Assert.InRange(named, 30, count - 1);
            Assert.EndsWith(left.Length == 0 ? "." : $" The question leaves out {left}. The pinned observation names them all.", text, StringComparison.Ordinal);
            Assert.Equal(left.Length == 0, !text.Contains("leaves out", StringComparison.Ordinal));

            // An ask that was written in the earlier order names all that its receipt found.
            _ = Commits();
            host.Interrupt(IsAsk);
            ChangeResponse unasked = host.Fixture.Service.ChangesAudit(host.Request(Head));
            Assert.Null(unasked.Ask);
            host.Interrupt(null);
            AssertEarlierAskIsRecognized(host.Fixture, host.Record(unasked.Observation));
            host.Valid();

            string[] Commits()
            {
                string[] commits = [.. Enumerable.Range(next, count).Select(number => number.ToString("x40", CultureInfo.InvariantCulture))];
                next += count;
                host.Provider.TargetHistory = (_, _) => Reading(reading, commits[^1], commits, count, changes);
                return commits;
            }
        }
    }

    [Fact]
    public void EachUnmetHostRequirementHasItsOwnQuestionBesideALongListOfCommits()
    {
        using var host = new Host(queue: true, custody: false);
        string[] commits = [.. Enumerable.Range(1, 100).Select(number => number.ToString("x40", CultureInfo.InvariantCulture))];
        host.Provider.TargetHistory = (_, _) => Reading("history unread", commits[^1], commits, commits.Length);
        List<string> questions = [];
        foreach (bool queue in new[] { false, true })
        {
            host.Provider.CheckedPushRules = Rules(queue ? "tests" : CheckedPushStatus.Context, queue);
            ChangeResponse audit = host.Fixture.Service.ChangesAudit(host.Request(Head));
            questions.Add(EstateModel.BodyString(host.Record(audit.Ask), "question")!);
            Assert.Contains(queue ? "the host does not require the merge queue's check" : "the declaration requires a merge queue, and the host does not",
                questions[^1], StringComparison.Ordinal);
            Assert.Equal(audit.Ask, host.Fixture.Service.ChangesAudit(host.Request(Head)).Ask);
        }
        Assert.NotEqual(questions[0], questions[1]);
        Assert.Equal(2, host.Asks().Length);
        host.Valid();
    }

    // What the target's reading says for one cause. It places the newest of the given commits.
    private static TargetHistoryObservation Reading(string cause, string end, string[] commits, int placed, int workflowChanges = 0) => new(end,
        [.. commits.Select((commit, index) => new TargetHistoryCommit(commit, index >= commits.Length - workflowChanges, index == 0 ? cause == "rewritten" ? null : Head : commits[index - 1]))
            .TakeLast(placed)],
        Complete: cause == "whole", Reason: cause == "whole" ? null : Sentence(cause), BaselineMissing: cause == "rewritten")
    {
        CommitHistoryRead = !cause.StartsWith("history unread", StringComparison.Ordinal),
    };

    private static string Sentence(string kind) => kind switch
    {
        "rewritten" => "The target may have been rewritten.",
        "history unread, later part" => "A later parent could not be read.",
        "workflow unread" => "The queue workflow could not be read at every pinned target commit.",
        "visibility" => "The host reports public visibility.",
        "visibility unread" => "The host's visibility could not be read.",
        "rule" => "the declaration requires a merge queue, and the host does not.",
        "workflow changed" or "nothing else" => "",
        _ => Unread,
    };

    /// <summary>Writes the lost ask of a receipt in the earlier order. The receipt then has its ask, and an observation writes no other.</summary>
    internal static void AssertEarlierAskIsRecognized(Fixture fixture, RecordEnvelope receipt)
    {
        string by = fixture.Estate.OperatorId;
        WriteOutcome written = fixture.Service.NewRecord(new("ask", by, JsonSerializer.SerializeToElement(new
        {
            to = by, state = "open", question = EarlierQuestion(receipt),
            recommendation = "Review the pinned target-history observation and reconcile the target branch and host settings.",
            consequence = "The target audit findings remain unresolved.",
        }), $"operation:{receipt.Id}:{receipt.ComputedHash}"));
        Assert.True(written.Ok, written.Problem?.Message);
        int before = fixture.Service.Session.Load().Current("ask").Count();
        Assert.Equal(written.Written, fixture.Service.ChangesObserve(new(receipt.Id, by)).Ask);
        Assert.Equal(before, fixture.Service.Session.Load().Current("ask").Count());
    }

    // The order before this revision: the omitted evidence, the credit that was not established, the gap of an unread history, then the
    // commits, and everything else until the 4,000 characters are full.
    private static string EarlierQuestion(RecordEnvelope receipt)
    {
        JsonElement target = receipt.Body.GetProperty("target");
        string? Fact(string name) => target.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        int unmatched = int.Parse(Fact("unmatched")!, CultureInfo.InvariantCulture);
        string question = "How should the target audit findings be resolved?";
        List<string> rest = [.. receipt.Body.GetProperty("evidence").EnumerateArray().Where(item => !item.TryGetProperty("location", out _))
            .Select(item => item.GetProperty("summary").GetString()!)];
        foreach (string first in new[]
        {
            Fact("retentionGap"),
            Fact("notEstablished") is null ? null : rest.Single(finding => finding.StartsWith("Checked merge credit was not established", StringComparison.Ordinal)),
            Fact("historyAttention") == "true" ? Fact("gap") : null,
        }.OfType<string>())
        {
            question += " " + first;
            rest.Remove(first);
        }
        int included = 0;
        while (included < rest.Count && question.Length + 1 + rest[included].Length + Omission(included + 1).Length <= 4000)
            question += " " + rest[included++];
        return question + Omission(included);

        string Omission(int shown) => unmatched > shown ? $" The question leaves out {unmatched - shown} unmatched commits. The pinned observation names "
                + (Fact("retentionGap") is null ? "them all." : "the retained commits.")
            : shown < rest.Count ? " The pinned observation shows the remaining findings." : "";
    }

    [Fact]
    public void AGapWithoutAnEndpointAsksAgainAfterAReadingFromItsStartReachedOne()
    {
        using var host = new Host();
        host.Tip = null;
        ChangeResponse first = host.Audit(Head, 4);
        AssertGap(host.Fixture, first.Observation, first.Ask, Unread);
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        host.Tip = OutsideMerge;
        Assert.True(host.Audit(DirectPush, 4).Ok);
        host.Tip = null;
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        host.Tip = OutsideMerge;
        host.Unreadable.Add((Head, OutsideMerge));
        ChangeResponse known = host.Audit(Head, 4);
        host.Tip = null;
        ChangeResponse second = host.Audit(Head, 4);
        Assert.Equal(3, new[] { first.Ask, known.Ask, second.Ask }.Distinct().Count());

        // The end is seen again, and a receipt says so.
        host.Tip = OutsideMerge;
        Assert.Equal(known.Ask, host.Audit(Head, 3).Ask);
        Assert.Equal(known.Ask, host.Audit(Head, 0).Ask);
        host.Unreadable.Clear();
        Assert.True(host.Audit(Head, 4).Ok);
        host.Tip = null;
        ChangeResponse third = host.Audit(Head, 4);
        Assert.NotEqual(second.Ask, third.Ask);
        host.Valid();
    }

    [Fact]
    public void AGapOfAMergeThatAnOnDemandAuditClosedAsksAgainAtTheNextLook()
    {
        using var host = new Host();
        host.Unreadable.Add((Head, OutsideMerge));
        ChangeResponse merge = host.Merge("1", OutsideMerge);
        AssertGap(host.Fixture, merge.Audit, merge.AuditAsk, Unread);
        Assert.Equal(merge.AuditAsk, host.Observe(merge, 3).AuditAsk);

        host.Tip = LaterMerge;
        Assert.True(host.Audit(Head, 4).Ok);

        ChangeResponse returned = host.Observe(merge, 7);
        AssertGap(host.Fixture, returned.Audit, returned.AuditAsk, Unread);
        Assert.NotEqual(merge.AuditAsk, returned.AuditAsk);
        Assert.Equal(returned.AuditAsk, host.Observe(merge, 3).AuditAsk);
        host.Valid();
    }

    [Theory]
    [InlineData("visibility")]
    [InlineData("unread visibility")]
    [InlineData("rules")]
    [InlineData("unread rules")]
    public void AHostFindingThatClearedAtAnotherEndpointAsksAgainWhenItReturns(string finding)
    {
        using var host = new Host(queue: true);
        host.Unreadable.Add((Head, DirectPush));
        host.Unreadable.Add((Head, OutsideMerge));
        void Set(bool clear)
        {
            host.Provider.TargetAuditVisibility = clear ? "private" : finding switch { "visibility" => "public", "unread visibility" => null, _ => "private" };
            host.Provider.CheckedPushRules = clear ? Rules(CheckedPushStatus.QueueCheck, queue: true) : finding switch
            {
                "rules" => Rules("tests", queue: true),
                "unread rules" => new(false, [], false),
                _ => Rules(CheckedPushStatus.QueueCheck, queue: true),
            };
        }

        Set(clear: false);
        host.Tip = DirectPush;
        ChangeResponse first = host.Audit(Head, 4);
        host.Tip = OutsideMerge;
        ChangeResponse elsewhere = host.Audit(Head, 4);
        host.Tip = DirectPush;
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        // The gap stays when the setting clears, so the ask that named both still answers for it.
        host.Tip = OutsideMerge;
        Set(clear: true);
        Assert.Equal(elsewhere.Ask, host.Audit(Head, 3).Ask);
        host.Tip = DirectPush;
        Assert.Equal(first.Ask, host.Audit(Head, 3).Ask);
        Assert.Equal(first.Ask, host.Audit(Head, 0).Ask);

        // The setting comes back, and the gap beside it did not change.
        Set(clear: false);
        ChangeResponse returned = host.Audit(Head, 4);
        Assert.NotEqual(first.Ask, returned.Ask);
        Assert.DoesNotContain(Unread, host.Question(returned.Ask), StringComparison.Ordinal);
        Assert.Contains(host.Question(returned.Ask)["How should the target audit findings be resolved? ".Length..], host.Question(first.Ask), StringComparison.Ordinal);
        Assert.Contains("Named by ask: " + first.Ask!.Id, returned.Message, StringComparison.Ordinal);
        Assert.Equal(returned.Ask, host.Audit(Head, 0).Ask);
        host.Valid();
    }

    [Theory]
    [InlineData("visibility", true)]
    [InlineData("visibility", false)]
    [InlineData("queue rule", true)]
    [InlineData("queue rule", false)]
    [InlineData("one requirement beside another", true)]
    [InlineData("one requirement beside another", false)]
    public void ASettingThatComesAndGoesAsksForItselfAndNeverForWhatStays(string setting, bool elsewhere)
    {
        // A checked merge needs the declared rules, so the rules change at audits on demand and the visibility at a merge.
        bool merges = setting == "visibility";
        using var host = new Host(queue: !merges, custody: false);
        host.Unreadable.Add((Head, OutsideMerge));
        string other = merges ? "The host reports public visibility." : setting == "queue rule" ? "requires a merge queue, and the host does not" : "where no push reports it";
        void Set(bool changed)
        {
            host.Provider.TargetAuditVisibility = changed && merges ? "public" : "private";
            host.Provider.CheckedPushRules = setting switch
            {
                "queue rule" when changed => Rules(CheckedPushStatus.Context, queue: false),
                // The queue's own check is missing all the time, and beside it a check that no push reports comes and goes.
                "one requirement beside another" => Rules(changed ? CheckedPushStatus.Context : "tests", queue: true),
                _ => Rules(CheckedPushStatus.QueueCheck, queue: true),
            };
        }

        Set(changed: false);
        ChangeResponse? merge = merges ? host.Merge("1", OutsideMerge) : null;
        RecordWritten? Look()
        {
            host.Tip = OutsideMerge;
            return merge is null ? host.Fixture.Service.ChangesAudit(host.Request(Head)).Ask : host.Observe(merge, null).AuditAsk;
        }
        RecordWritten? first = Look();
        Assert.Contains(Unread, host.Question(first), StringComparison.Ordinal);
        for (int time = 0; time < 3; time++)
        {
            Set(changed: true);
            if (!elsewhere) Assert.Contains(other, host.Question(Look()), StringComparison.Ordinal);
            else
            {
                host.Tip = LaterMerge;
                Assert.Contains(other, host.Question(host.Fixture.Service.ChangesAudit(host.Request(OutsideMerge)).Ask), StringComparison.Ordinal);
            }
            Set(changed: false);
            Assert.Equal(first, Look());
            Assert.Equal(first, Look());
        }

        string[] questions = [.. host.Asks().Select(ask => EstateModel.BodyString(ask, "question")!)];
        Assert.Single(questions, question => question.Contains(Unread, StringComparison.Ordinal));
        Assert.Equal(3, questions.Count(question => question.Contains(other, StringComparison.Ordinal)));
        if (setting == "one requirement beside another") Assert.Single(questions, question => question.Contains(CheckedPushStatus.QueueCheck, StringComparison.Ordinal));
        host.Valid();
    }

    [Theory]
    [InlineData("the host timed out")]
    [InlineData("Page 2 of 3 is missing. It holds the oldest commits.")]
    public void AProvidersOwnReasonIsAskedOnceWhateverStandsBesideIt(string reason)
    {
        using var host = new Host(queue: true, custody: false) { Reason = reason, Tip = OutsideMerge };
        host.Unreadable.Add((Head, OutsideMerge));
        var asks = new List<RecordWritten?>();
        foreach (bool read in new[] { true, false, true, false })
        {
            host.Provider.TargetAuditVisibility = read ? "private" : null;
            host.Provider.CheckedPushRules = read ? Rules(CheckedPushStatus.QueueCheck, queue: true) : new(false, [], false);
            asks.Add(host.Fixture.Service.ChangesAudit(host.Request(Head)).Ask);
        }

        Assert.Contains(reason, host.Question(asks[0]), StringComparison.Ordinal);
        Assert.Equal(asks[0], asks[2]);
        // The settings could be read in between, so not being able to read them is asked about each time, and by itself.
        Assert.All(new[] { asks[1], asks[3] }, ask => Assert.Equal("How should the target audit findings be resolved? The host's visibility could not be read. "
            + "The required host rules could not be read.", host.Question(ask)));
        Assert.Equal(3, host.Asks().Length);
        host.Valid();
    }

    [Fact]
    public void AReadingThatPlacesFewerCommitsRepeatsTheAskThatNamesThem()
    {
        using var host = new Host();
        string[] placed = [];
        host.Tip = LaterMerge;
        host.Provider.TargetHistory = (_, _) => new(LaterMerge,
            [.. placed.Select((commit, index) => new TargetHistoryCommit(commit, false, index == 0 ? null : placed[index - 1]))],
            Complete: false, Reason: Unread) { CommitHistoryRead = false };
        ChangeResponse Place(int signatures, params string[] commits)
        {
            placed = commits;
            return host.Audit(Head, signatures);
        }

        ChangeResponse first = Place(4, OutsideMerge, LaterMerge);
        Assert.Equal(first.Ask, Place(0, LaterMerge).Ask);
        Assert.Equal(first.Ask, Place(0).Ask);
        ChangeResponse more = Place(4, DirectPush, OutsideMerge, LaterMerge);
        Assert.NotEqual(first.Ask, more.Ask);
        Assert.Contains(DirectPush, EstateModel.BodyString(host.Record(more.Ask), "question"), StringComparison.Ordinal);
        Assert.DoesNotContain(OutsideMerge, host.Question(more.Ask), StringComparison.Ordinal);
        Assert.Equal(first.Ask, Place(0, OutsideMerge, LaterMerge).Ask);
        Assert.Equal(more.Observation, Place(0, DirectPush, OutsideMerge, LaterMerge).Observation);
        host.Valid();
    }

    [Fact]
    public void ADifferentUnmetHostRequirementRaisesItsOwnAskDuringAnOpenGap()
    {
        using var host = new Host(queue: true);
        host.Tip = OutsideMerge;
        host.Unreadable.Add((Head, OutsideMerge));
        host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
        ChangeResponse route = host.Audit(Head, 4);
        AssertGap(host.Fixture, route.Observation, route.Ask, "requires a merge queue, and the host does not");

        host.Provider.CheckedPushRules = Rules("tests", queue: true);
        ChangeResponse check = host.Audit(Head, 4);
        AssertGap(host.Fixture, check.Observation, check.Ask, CheckedPushStatus.QueueCheck);
        Assert.NotEqual(route.Ask, check.Ask);
        Assert.DoesNotContain("requires a merge queue, and the host does not", EstateModel.BodyString(host.Record(check.Ask), "question"), StringComparison.Ordinal);
        Assert.Equal(check.Ask, host.Audit(Head, 0).Ask);

        host.Provider.CheckedPushRules = Rules(CheckedPushStatus.Context, queue: false);
        Assert.NotEqual(route.Ask, host.Audit(Head, 4).Ask);
        host.Valid();
    }

    [Theory]
    [InlineData("required", false, true, false, "requires a merge queue, and the host does not")]
    [InlineData("none", true, false, true, "has no merge queue, and the host requires one")]
    [InlineData("required", true, true, true, "where no push reports it")]
    [InlineData("required", true, false, false, "the merge queue's check `vericairn-checked-push`")]
    [InlineData("none", false, false, false, "the host does not require `vericairn/checked-push`.")]
    [InlineData("required", false, false, false, "requires a merge queue, and the host does not|the host does not require `vericairn/checked-push`.")]
    [InlineData("required", true, false, true, "")]
    [InlineData("none", false, true, false, "")]
    public void EachUnmetHostRequirementIsNamed(string declared, bool queue, bool pushStatus, bool queueCheck, string named)
    {
        IReadOnlyList<string> unmet = SoftwareTargetHistory.RulesDrift(declared, queue, pushStatus, queueCheck);
        string[] expected = named.Split('|', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected.Length, unmet.Count);
        Assert.All(expected.Zip(unmet), pair => Assert.Contains(pair.First, pair.Second, StringComparison.Ordinal));
        Assert.Equal(unmet.Count, unmet.Distinct(StringComparer.Ordinal).Count());
        Assert.All(unmet, finding => Assert.StartsWith("The host target rules differ from the declaration", finding, StringComparison.Ordinal));
        Assert.Equal(("vericairn/checked-push", "vericairn-checked-push"), (CheckedPushStatus.Context, CheckedPushStatus.QueueCheck));
    }

    [Theory]
    [InlineData("the earlier wording", true)]
    [InlineData("no finding", false)]
    [InlineData("a finding without the fact", false)]
    [InlineData("the earlier wording and a named requirement", false)]
    public void AReceiptKeepsItsHostFindingInTheKnownForm(string form, bool accepted)
    {
        const string earlier = "The host target rules differ from the declaration on the merge route or required checked-push check.";
        using var host = new Host(queue: true, custody: false);
        host.Tip = OutsideMerge;
        host.Provider.CheckedPushRules = Rules("tests", queue: true);
        RecordEnvelope? settled = null;
        host.Fixture.Service.BeforeValidatingRecords = records =>
        {
            settled = records.Select(record => record.Envelope).FirstOrDefault(IsAuditReceipt);
            if (settled is not null) throw new IOException("Interrupted audit receipt.");
        };
        host.Fixture.Service.ChangesAudit(host.Request(Head));
        host.Fixture.Service.BeforeValidatingRecords = null;
        RecordEnvelope expected = Assert.IsType<RecordEnvelope>(settled);
        JsonObject body = JsonNode.Parse(expected.Body.GetRawText())!.AsObject();
        JsonArray evidence = body["evidence"]!.AsArray();
        JsonNode finding = Assert.Single(evidence, item => item!["summary"]!.GetValue<string>().StartsWith("The host target rules", StringComparison.Ordinal))!;
        switch (form)
        {
            case "the earlier wording": finding["summary"] = earlier; break;
            case "no finding": evidence.Remove(finding); break;
            case "a finding without the fact": body["target"]!["rulesDrift"] = "false"; break;
            case "the earlier wording and a named requirement":
                evidence.Insert(evidence.IndexOf(finding), new JsonObject { ["summary"] = earlier });
                break;
        }

        WriteOutcome written = host.Fixture.Service.NewRecord(new("operation", host.By, JsonSerializer.SerializeToElement(body),
            $"product:{expected.Subject!.Id}:{expected.Subject.Hash}", expected.Supersedes));

        Assert.Equal(accepted, written.Ok);
        if (accepted) Assert.Contains(earlier, EstateModel.BodyString(host.Record(host.Fixture.Service.ChangesObserve(new(written.Written!.Id, host.By)).Ask), "question"), StringComparison.Ordinal);
        else Assert.Contains(written.Problem!.Findings, problem => problem.Code == "operation.target-history");
        host.Valid();
    }

    [Fact]
    public void AMergeRecoversTheLostAskOfTheOnDemandAuditThatItAnsweredWith()
    {
        using var host = new Host();
        host.Tip = OutsideMerge;
        host.Unreadable.Add((Head, OutsideMerge));
        host.Interrupt(IsAuditReceipt);
        ChangeResponse merge = host.Merge("1", OutsideMerge, 12);
        Assert.Null(merge.Audit);

        host.Interrupt(IsAsk);
        ChangeResponse onDemand = host.Audit(Head, 4);
        Assert.Null(onDemand.Ask);
        ChangeResponse pending = host.Observe(merge, 4);
        Assert.Equal(onDemand.Observation, pending.Audit);
        Assert.Null(pending.AuditAsk);
        Assert.Contains("The ask is pending", pending.Message, StringComparison.Ordinal);

        host.Interrupt(null);
        host.Reason = "The oldest page could not be read.";
        ChangeResponse changed = host.Observe(merge, 8);

        AssertGap(host.Fixture, changed.Audit, changed.AuditAsk, host.Reason);
        Assert.NotEqual(onDemand.Observation, changed.Audit);
        RecordEnvelope[] asks = host.Asks();
        Assert.Equal(2, asks.Length);
        RecordEnvelope recovered = Assert.Single(asks, ask => ask.Subject!.Id == onDemand.Observation!.Id);
        Assert.Contains(Unread, EstateModel.BodyString(recovered, "question"), StringComparison.Ordinal);
        Assert.True(string.CompareOrdinal(recovered.Id, changed.AuditAsk!.Id) < 0);
        Assert.Equal(changed.AuditAsk, host.Observe(merge, 3).AuditAsk);
        host.Valid();
    }

    [Fact]
    public void AnOnDemandAuditRecoversTheLostAskOfAMergeBeforeItsOwnFindings()
    {
        using var host = new Host();
        host.Unreadable.Add((Head, OutsideMerge));
        host.Interrupt(IsAsk);
        ChangeResponse merge = host.Merge("1", OutsideMerge);
        Assert.NotNull(merge.Audit);
        Assert.Null(merge.AuditAsk);

        // While the lost ask cannot be recorded, no newer finding takes its place.
        host.Tip = OutsideMerge;
        host.Reason = "The oldest page could not be read.";
        ChangeResponse held = host.Audit(Head, 1);
        Assert.Equal(merge.Audit, held.Observation);
        Assert.Null(held.Ask);
        Assert.Single(AuditReceipts(host.Fixture));

        host.Interrupt(null);
        ChangeResponse changed = host.Audit(Head, 5);
        AssertGap(host.Fixture, changed.Observation, changed.Ask, host.Reason);
        Assert.Equal(new[] { merge.Audit!.Id, changed.Observation!.Id }, host.Asks().Select(ask => ask.Subject!.Id));
        host.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALaterMergeRecoversTheLostAskOfAnEarlierOneAndContinuesFromIt(bool stillInterrupted)
    {
        using var host = new Host();
        host.Interrupt(IsAsk);
        ChangeResponse first = host.Merge("1", OutsideMerge);
        Assert.Equal("true", host.Fact(first.Audit, "complete"));
        Assert.Null(first.AuditAsk);
        if (!stillInterrupted) host.Interrupt(null);

        // The first merge's discrepancy lets coverage advance once its ask exists.
        ChangeResponse second = host.Merge("2", LaterMerge, stillInterrupted ? 10 : 13);
        if (stillInterrupted)
        {
            Assert.Null(second.Audit);
            Assert.Contains(first.Audit!.Id, second.Message, StringComparison.Ordinal);
            Assert.Contains($"The target audit is pending. Run changes observe --operation {second.Operation!.Id}", second.Message, StringComparison.Ordinal);
            Assert.Single(AuditReceipts(host.Fixture));
            host.Interrupt(null);
            second = host.Observe(second, 7);
        }

        RecordEnvelope ask = Assert.Single(host.Asks());
        Assert.Equal(first.Audit!.Id, ask.Subject!.Id);
        Assert.Equal(OutsideMerge, host.Fact(second.Audit, "baseline"));
        Assert.Equal("true", host.Fact(second.Audit, "complete"));
        Assert.Null(second.AuditAsk);
        host.Valid();
    }

    [Fact]
    public void AnUnsetReadStatusNeverLetsALaterAuditStartAfterItsInterval()
    {
        using var host = new Host();
        Func<string, string?, TargetHistoryObservation> stated = host.Provider.TargetHistory;
        host.Provider.TargetHistory = (baseline, through) => stated(baseline, through) with { CommitHistoryRead = null };
        ChangeResponse first = host.Merge("1", OutsideMerge);
        RecordEnvelope ask = AssertGap(host.Fixture, first.Audit, first.AuditAsk, "The target commit history could not be read completely.");
        // The commits that could be verified are kept, and the unmatched one is still named.
        Assert.Equal(("2", "1", "1"), (host.Fact(first.Audit, "commits"), host.Fact(first.Audit, "matched"), host.Fact(first.Audit, "unmatched")));
        Assert.Contains(DirectPush, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
        Assert.Equal(first.AuditAsk, host.Observe(first, 3).AuditAsk);

        host.Provider.TargetHistory = stated;
        ChangeResponse second = host.Merge("2", LaterMerge);
        Assert.Equal(Head, host.Fact(second.Audit, "baseline"));
        Assert.Equal("true", host.Fact(second.Audit, "complete"));

        // Nothing new on the branch is an interval too.
        host.Provider.TargetHistory = (baseline, _) => new(baseline, []);
        ChangeResponse empty = host.Audit(LaterMerge, 4);
        AssertGap(host.Fixture, empty.Observation, empty.Ask, "The target commit history could not be read completely.");
        host.Valid();
    }

    [Fact]
    public void AMergeWhoseRangeALaterMergeCoveredIsStillAuditedUpToItsOwnLanding()
    {
        using var host = new Host();
        host.Unreadable.Add((Head, DirectPush));
        ChangeResponse first = host.Merge("1", DirectPush);
        AssertGap(host.Fixture, first.Audit, first.AuditAsk, Unread);
        ChangeResponse second = host.Merge("2", OutsideMerge);
        Assert.Equal((Head, "true"), (host.Fact(second.Audit, "baseline"), host.Fact(second.Audit, "complete")));

        host.Unreadable.Clear();
        ChangeResponse again = host.Observe(first, null);
        Assert.Equal((Head, "true"), (host.Fact(again.Audit, "baseline"), host.Fact(again.Audit, "complete")));
        Assert.Equal(DirectPush, host.Fact(again.Audit, "through"));
        Assert.Null(again.AuditAsk);
        Assert.Equal(first.AuditAsk!.Id, Assert.Single(host.Asks()).Id);
        host.Valid();
    }

    private static CheckedPushRulesObservation Rules(string check, bool queue) => new(true, [check], queue);

    private static bool IsAsk(RecordEnvelope record) => record.Type == "ask";

    /// <summary>A checked merge fixture on one line of commits whose readings a test closes and opens.</summary>
    private sealed class Host : IDisposable
    {
        private readonly RecordingCustody? custody;

        internal Host(bool queue = false, bool custody = true)
        {
            Provider = new();
            Fixture = new(provider: Provider);
            if (queue)
            {
                JsonObject declaration = Fixture.Entry("code");
                declaration["mergeQueue"] = "required";
                declaration["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
                declaration["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
                Product = Fixture.Declare(Fixture.Product, declaration);
                // The declaration moved the estate's clock to now, and the device must be admitted before its first signature.
                Fixture.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-10));
            }
            else
            {
                Product = Fixture.Product;
                Fixture.SeedPull();
            }
            Provider.CheckedPushRules = Rules(CheckedPushStatus.QueueCheck, queue: true);
            Provider.TargetHistory = Read;
            if (custody) this.custody = UsePresence(Fixture, Fixture.Estate.AdmitFileSigner().DeviceId);
        }

        internal TargetAuditTests.AuditProvider Provider { get; }
        internal Fixture Fixture { get; }
        internal string Product { get; }
        internal string By => Fixture.Estate.OperatorId;
        /// <summary>The branch's tip, or null while the host does not answer for it.</summary>
        internal string? Tip { get; set; }
        internal string Reason { get; set; } = Unread;
        internal bool WorkflowUnread { get; set; }
        internal HashSet<(string Start, string End)> Unreadable { get; } = [];

        private TargetHistoryObservation Read(string baseline, string? through)
        {
            string? end = through ?? Tip;
            if (end is null) return new(null, [], Complete: false, Reason: Reason) { CommitHistoryRead = false };
            if (Unreadable.Contains((baseline, end))) return new(end, [new(end, false)], Complete: false, Reason: Reason) { CommitHistoryRead = false };
            int start = Array.IndexOf(Line, baseline);
            int last = Array.IndexOf(Line, end);
            if (last < start) return new(null, [], Complete: false, Reason: "The selected landing was not found.") { CommitHistoryRead = false };
            return new(end, [.. Enumerable.Range(start + 1, last - start).Select(index => new TargetHistoryCommit(Line[index], false, Line[index - 1]))],
                Complete: !WorkflowUnread, Reason: WorkflowUnread ? "The queue workflow could not be read." : null) { CommitHistoryRead = true };
        }

        internal ChangesAuditRequest Request(string from) => new(Product, By) { From = from };

        internal ChangeResponse Audit(string from, int signatures) => Signed(signatures, () => Fixture.Service.ChangesAudit(Request(from)));

        internal ChangeResponse Merge(string number, string landing, int? signatures = null)
        {
            Provider.Memory.MergeCommit = landing;
            Provider.Memory.SetTarget("Example/widget", new("main", landing, Checks(landing)));
            Provider.Memory.Set("Example/widget", new(number, "work/change", "main", Head, "open", null, Checks(Head)));
            ChangeResponse merged = Signed(signatures, () => Fixture.Service.ChangesMerge(Fixture.Merge with { PullRequest = number }));
            Assert.True(merged.Ok, merged.Message);
            return merged;
        }

        internal ChangeResponse Observe(ChangeResponse merge, int? signatures) =>
            Signed(signatures, () => Fixture.Service.ChangesObserve(new(merge.Operation!.Id, By)));

        // With a count, the announced and the requested signatures must both be exactly that many.
        private ChangeResponse Signed(int? signatures, Func<ChangeResponse> action) =>
            signatures is int count ? WithPresence(Fixture, custody!, count, action) : action();

        internal void Interrupt(Func<RecordEnvelope, bool>? write) => Fixture.Service.BeforeValidatingRecords = write is null ? null : records =>
        {
            if (records.Any(record => write(record.Envelope))) throw new IOException("Interrupted write.");
        };

        internal RecordEnvelope Record(RecordWritten? written) => Fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(written).Id];
        internal string Question(RecordWritten? ask) => EstateModel.BodyString(Record(ask), "question")!;
        internal string? Fact(RecordWritten? written, string name) =>
            Record(written).Body.GetProperty("target").TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        internal RecordEnvelope[] Asks() => [.. Fixture.Service.Session.Load().Current("ask").OrderBy(ask => ask.Id, StringComparer.Ordinal)];
        internal void Valid()
        {
            Assert.Equal(0, Fixture.Service.Validate().Errors);
            TargetAuditStarts.Compare(Fixture.Service.Session.Load(), Assert.True);
        }
        public void Dispose() => Fixture.Dispose();
    }
}
