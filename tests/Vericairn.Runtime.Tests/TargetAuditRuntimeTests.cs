// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.TargetAuditGapTests;

namespace Vericairn.Runtime.Tests;

/// <summary>Two processes look at one target. One reads its history, and the other records something before the first one writes.</summary>
public sealed class TargetAuditRuntimeTests
{
    private const string Destination = "Example/widget";
    private const string Earlier = "The oldest page could not be read.";
    private const string Later = "The newest page could not be read.";
    private static readonly string Merged = ChangesFlowTests.Merged;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnObservationThatReadBeforeThePassingRunNeverFinishesTheAction(bool interruptedAfterRun)
    {
        using var f = new OperatorAction();
        OperatorRecordResponse waiting = f.Fixture.Run();
        Assert.Equal("pending", waiting.Change?.CheckStatus);
        f.LeaveAnInterruptedAudit();

        // The observer reads a whole history while the checks are pending. Before it writes, the checks pass and the history has a gap.
        using EstateService observer = f.Fixture.OpenAnother();
        f.WorkflowChanged = true;
        f.DuringRead = () =>
        {
            f.Pass();
            f.Gap = Later;
            if (interruptedAfterRun) OperatorAction.Interrupt(f.Fixture.Service, IsAuditReceipt);
            else f.Fixture.OnStep = step => { if (step == "target") throw new NotSupportedException("The controlled process stopped."); };
            if (interruptedAfterRun) Assert.False(f.Finish().Ok);
            else Assert.Throws<NotSupportedException>(f.Finish);
            OperatorAction.Interrupt(f.Fixture.Service, null);
            f.Fixture.OnStep = null;
        };
        ChangeResponse observed = observer.ChangesObserve(new(waiting.Change!.Operation!.Id, f.By));
        Assert.Equal("true", f.Fact(observed.Audit, "complete"));
        Assert.NotEqual(waiting.Change.Audit, observed.Audit);
        int reads = f.Reads;

        OperatorRecordResponse finished = f.Finish();

        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(reads + 1, f.Reads);
        Assert.NotEqual(observed.Audit, finished.Change?.Audit);
        Assert.Contains(Later, f.Question(finished.Change?.AuditAsk), StringComparison.Ordinal);
        f.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFinishThatAnotherProcessOvertakesReadsAgain(bool observerSeesTheGap)
    {
        using var f = new OperatorAction();
        f.Gap = Earlier;
        OperatorRecordResponse waiting = f.Fixture.Run();
        f.Pass();
        using EstateService observer = f.Fixture.OpenAnother();
        f.Gap = observerSeesTheGap ? null : Later;
        ChangeResponse? observed = null;
        f.DuringRead = () =>
        {
            f.Gap = observerSeesTheGap ? Later : null;
            observed = observer.ChangesObserve(new(waiting.Change!.Operation!.Id, f.By));
            f.Gap = Later;
        };
        int reads = f.Reads;

        OperatorRecordResponse finished = f.Finish();

        // Its first reading was older than the receipt that the observer had written by then.
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(reads + 3, f.Reads);
        Assert.Contains(Later, f.Question(finished.Change?.AuditAsk), StringComparison.Ordinal);
        Assert.Equal(observerSeesTheGap, observed!.Audit == finished.Change?.Audit);
        Assert.Equal(2, f.Asks);
        f.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStoredAuditAfterTheRunDoesNotStandInForTheActionsOwnLook(bool gapSince)
    {
        using var f = new OperatorAction();
        OperatorRecordResponse waiting = f.Fixture.Run();
        f.LeaveAnInterruptedAudit();
        using EstateService observer = f.Fixture.OpenAnother();
        f.Pass();
        f.WorkflowChanged = true;
        ChangeResponse observed = observer.ChangesObserve(new(waiting.Change!.Operation!.Id, f.By));
        Assert.Equal("passed", observed.CheckStatus);
        Assert.NotEqual(waiting.Change.Audit, observed.Audit);
        int reads = f.Reads;
        if (gapSince) f.Gap = Later;

        int records = f.Fixture.Service.Session.Load().Records.Count;
        OperatorRecordResponse finished = f.Finish();

        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(reads + 1, f.Reads);
        if (gapSince) Assert.Contains(Later, f.Question(finished.Change?.AuditAsk), StringComparison.Ordinal);
        else
        {
            // Nothing changed, so the look writes nothing and asks nothing. It is still made.
            Assert.Equal(records, f.Fixture.Service.Session.Load().Records.Count);
            Assert.Equal((observed.Audit, observed.AuditAsk), (finished.Change?.Audit, finished.Change?.AuditAsk));
        }
        f.Valid();
    }

    [Theory]
    [InlineData("an audit on demand", true)]
    [InlineData("an audit on demand", false)]
    [InlineData("an observation and an audit on demand", true)]
    [InlineData("rounds of audits and observations after a gap", true)]
    public void ALastLookAsksNothingAboutACommitThatAnAskNames(string between, bool push)
    {
        using var f = new OperatorAction();
        f.DirectPush = push ? new('d', 40) : null;
        if (between.EndsWith("gap", StringComparison.Ordinal)) f.Gap = Earlier;
        OperatorRecordResponse waiting = f.Fixture.Run();
        Assert.Equal("pending", waiting.Change?.CheckStatus);
        f.Gap = null;
        f.Pass();
        using EstateService other = f.Fixture.OpenAnother();
        for (int round = 0; round < (between.StartsWith("rounds", StringComparison.Ordinal) ? 3 : 1); round++)
        {
            if (!between.StartsWith("an audit", StringComparison.Ordinal)) other.ChangesObserve(new(waiting.Change!.Operation!.Id, f.By));
            Assert.True(other.ChangesAudit(new(f.Fixture.Product, f.By)).Ok);
        }
        int reads = f.Reads;
        int records = f.Fixture.Service.Session.Load().Records.Count;

        OperatorRecordResponse finished = f.Finish();

        // The look is made. It finds nothing new, so it writes nothing beyond the passing run where that was not on record, and asks nothing.
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(reads + 1, f.Reads);
        Assert.Equal(records + (between.StartsWith("an audit", StringComparison.Ordinal) ? 3 : 0), f.Fixture.Service.Session.Load().Records.Count);
        Assert.Equal(push ? 1 : 0, f.AsksAbout(new('d', 40)));
        Assert.Equal(push, finished.Change?.AuditAsk is not null);
        f.Valid();
    }

    [Fact]
    public void ALookAnswersWithTheAskThatStandsNow()
    {
        using var f = new OperatorAction { WorkflowChanged = true };
        OperatorRecordResponse waiting = f.Fixture.Run();
        RecordWritten? first = waiting.Change?.AuditAsk;
        Assert.NotNull(first);
        // Another process sees that the finding is gone, and then that it is back.
        using EstateService other = f.Fixture.OpenAnother();
        ChangesAuditRequest audit = new(f.Fixture.Product, f.By);
        f.WorkflowChanged = false;
        Assert.Null(other.ChangesAudit(audit).Ask);
        f.WorkflowChanged = true;
        RecordWritten? second = other.ChangesAudit(audit).Ask;
        Assert.NotEqual(first, second);
        f.Pass();

        OperatorRecordResponse finished = f.Finish();

        // The merge's first audit says the same as this look, but its ask no longer stands.
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(second, finished.Change?.AuditAsk);
        Assert.Equal(2, f.Asks);
        f.Valid();
    }

    [Fact]
    public void AFinishedActionKeepsItsAnswerWhenAFindingComesBackLater()
    {
        using var f = new OperatorAction(passing: true);
        f.LoseTheAuditOfTheMerge();
        using EstateService other = f.Fixture.OpenAnother();
        f.WorkflowChanged = true;
        ChangesAuditRequest audit = new(f.Fixture.Product, f.By);
        RecordWritten? first = other.ChangesAudit(audit).Ask;
        OperatorRecordResponse finished = f.Finish();
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(first, finished.Change?.AuditAsk);
        Assert.Contains("Named by ask: " + first!.Id, finished.Message, StringComparison.Ordinal);

        // The finding closes and comes back, so there is a second ask about it.
        f.WorkflowChanged = false;
        Assert.Null(other.ChangesAudit(audit).Ask);
        f.WorkflowChanged = true;
        Assert.NotEqual(first, other.ChangesAudit(audit).Ask);
        Assert.Equal(2, f.Asks);

        OperatorRecordResponse replayed = f.Fixture.Run();
        Assert.True(replayed.Ok, replayed.Message + " " + replayed.NextStep);
        Assert.Equal((finished.Change?.Audit, first), (replayed.Change?.Audit, replayed.Change?.AuditAsk));
        f.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALastLookThatTheDeadlineCutsShortIsNoReading(bool interrupted)
    {
        using var f = new OperatorAction();
        OperatorRecordResponse waiting = f.Fixture.Run();
        Assert.Equal("pending", waiting.Change?.CheckStatus);
        f.Pass();
        var clock = new ClientClock();
        OperatorRecordResponse stopped;
        using (ClientOperationActivity.Serving(TimeSpan.FromMinutes(1), clock))
        {
            // The deadline passes while the host answers. What it did not answer in time looks like a part that it could not read.
            if (interrupted) f.Gap = Later;
            f.DuringRead = () => clock.Elapse(TimeSpan.FromMinutes(1) + ClientOperation.StallLimit);
            stopped = f.Finish();
        }

        Assert.False(stopped.Ok);
        Assert.Contains("the action remains unfinished", stopped.Message, StringComparison.Ordinal);
        Assert.Contains("operator unfinished --finish", stopped.NextStep, StringComparison.Ordinal);
        Assert.Equal((waiting.Change!.Audit, 0), (stopped.Change?.Audit, f.Asks));
        f.Gap = null;
        OperatorRecordResponse finished = f.Finish();
        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(0, f.Asks);
        f.Valid();
    }

    [Fact]
    public void AMergeWhoseChecksHavePassedIsAuditedOnceByItsOwnAction()
    {
        using var f = new OperatorAction(passing: true);

        OperatorRecordResponse finished = f.Fixture.Run();

        Assert.True(finished.Ok, finished.Message + " " + finished.NextStep);
        Assert.Equal(1, f.Reads);
        Assert.NotNull(finished.Change?.Audit);
        f.Valid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadingThatWasOvertakenIsMadeAgainBeforeItIsRecorded(bool staleGap)
    {
        var provider = new TargetAuditTests.AuditProvider();
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);
        using EstateService other = fixture.OpenAnother();
        string by = fixture.Estate.OperatorId;
        var request = new ChangesAuditRequest(fixture.Product, by) { From = ChangesFlowTests.Basis };
        bool gap = staleGap;
        Action? during = null;
        int reads = 0;
        provider.TargetHistory = (baseline, _) =>
        {
            reads++;
            TargetHistoryObservation seen = gap ? Unread(Later) : Whole(baseline);
            Action? next = during;
            during = null;
            next?.Invoke();
            return seen;
        };
        ChangeResponse? overtaking = null;
        during = () =>
        {
            gap = !staleGap;
            overtaking = other.ChangesAudit(request);
        };

        ChangeResponse audited = fixture.Service.ChangesAudit(request);

        Assert.Equal(3, reads);
        Assert.Equal(!staleGap, audited.Status == "uncertain");
        if (staleGap)
        {
            // The gap was gone when the other process looked, so the stale reading asks nothing about it.
            Assert.DoesNotContain(fixture.Service.Session.Load().Current("ask"), ask => EstateModel.BodyString(ask, "question")!.Contains(Later, StringComparison.Ordinal));
        }
        else
        {
            // A whole history that was read before the gap does not close it.
            Assert.Equal((overtaking!.Observation, overtaking.Ask), (audited.Observation, audited.Ask));
            Assert.Equal(audited.Ask, fixture.Service.ChangesAudit(request).Ask);
            Assert.Single(fixture.Service.Session.Load().Current("ask"));
        }
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void AReadingThatIsAlwaysOvertakenRecordsNothingAndSaysSo()
    {
        var provider = new TargetAuditTests.AuditProvider();
        using var fixture = new ChangesFlowTests.Fixture(provider: provider);
        fixture.SeedPull();
        using EstateService other = fixture.OpenAnother();
        string by = fixture.Estate.OperatorId;
        bool overtake = false;
        int reads = 0;
        provider.TargetHistory = (baseline, through) =>
        {
            reads++;
            if (overtake && through is not null)
            {
                overtake = false;
                Assert.NotNull(other.ChangesAudit(new(fixture.Product, by) { From = ChangesFlowTests.Basis }).Observation);
                overtake = true;
            }
            return through is null ? Whole(baseline) : Unread(Later);
        };
        ChangeResponse merge = fixture.Service.ChangesMerge(fixture.Merge);
        Assert.NotNull(merge.AuditAsk);
        overtake = true;
        reads = 0;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(merge.Operation!.Id, by));

        // Three readings of its own, each with one of the other process during it.
        Assert.Equal(6, reads);
        Assert.Contains("The target audit is pending", observed.Message, StringComparison.Ordinal);
        Assert.Equal((merge.Audit, merge.AuditAsk), (observed.Audit, observed.AuditAsk));
        overtake = false;
        ChangeResponse again = fixture.Service.ChangesObserve(new(merge.Operation.Id, by));
        Assert.Contains(Later, EstateModel.BodyString(fixture.Service.Session.Load().ById[again.AuditAsk!.Id], "question"), StringComparison.Ordinal);
        Assert.DoesNotContain("The target audit is pending", again.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    private static TargetHistoryObservation Whole(string baseline, bool workflowChanged = false, string? push = null) => new(Merged,
        push is null ? [new(Merged, workflowChanged, baseline)] : [new(push, false, baseline), new(Merged, workflowChanged, push)]) { CommitHistoryRead = true };

    private static TargetHistoryObservation Unread(string reason) =>
        new(Merged, [new(Merged, false)], Complete: false, Reason: reason) { CommitHistoryRead = false };

    /// <summary>An operator action whose target checks and history a test changes, also while a process reads.</summary>
    private sealed class OperatorAction : IDisposable
    {
        private readonly TargetObservation passing;

        internal OperatorAction(bool passing = false)
        {
            this.passing = Fixture.Remote.Memory.ObserveTarget(Destination, "main", Merged);
            if (!passing) Fixture.Remote.Memory.SetTarget(Destination, this.passing with { Checks = [] });
            Fixture.Remote.ReadTargetHistory = (baseline, _) =>
            {
                Reads++;
                TargetHistoryObservation seen = Gap is { } reason ? Unread(reason) : Whole(baseline, WorkflowChanged, DirectPush);
                Action? next = DuringRead;
                DuringRead = null;
                next?.Invoke();
                return seen;
            };
        }

        internal OperatorRecordTests.Fixture Fixture { get; } = new();
        internal string By => Fixture.Estate.OperatorId;
        internal string? Gap { get; set; }
        internal bool WorkflowChanged { get; set; }
        internal string? DirectPush { get; set; }
        /// <summary>What happens once after the next read has its result and before its process records it.</summary>
        internal Action? DuringRead { get; set; }
        internal int Reads { get; private set; }
        internal int Asks => AsksAbout("");
        internal int AsksAbout(string finding) => Fixture.Service.Session.Load().Current("ask")
            .Count(ask => EstateModel.BodyString(ask, "question")!.Contains(finding, StringComparison.Ordinal));

        internal void Pass() => Fixture.Remote.Memory.SetTarget(Destination, passing);
        internal OperatorRecordResponse Finish() => Fixture.Service.OperatorFinish(new(By, 0), TestContext.Current.CancellationToken);

        /// <summary>The action waited, and its last look could not record the gap that it saw. The gap is gone again.</summary>
        internal void LeaveAnInterruptedAudit()
        {
            Gap = Earlier;
            Interrupt(Fixture.Service, IsAuditReceipt);
            Assert.False(Fixture.Service.OperatorFinish(new(By, 1), TestContext.Current.CancellationToken).Ok);
            Interrupt(Fixture.Service, null);
            Gap = null;
        }

        /// <summary>The action merges, and its look cannot record what it saw.</summary>
        internal void LoseTheAuditOfTheMerge()
        {
            Interrupt(Fixture.Service, IsAuditReceipt);
            Assert.False(Fixture.Run().Ok);
            Interrupt(Fixture.Service, null);
        }

        internal static void Interrupt(EstateService service, Func<RecordEnvelope, bool>? write) => service.BeforeValidatingRecords = write is null ? null : records =>
        {
            if (records.Any(record => write(record.Envelope))) throw new IOException("Interrupted write.");
        };
        internal string? Fact(RecordWritten? written, string name) =>
            Fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(written).Id].Body.GetProperty("target").GetProperty(name).GetString();
        internal string Question(RecordWritten? ask) =>
            EstateModel.BodyString(Fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(ask).Id], "question")!;
        internal void Valid() => Assert.Equal(0, Fixture.Service.Validate().Errors);
        public void Dispose() => Fixture.Dispose();
    }
}
