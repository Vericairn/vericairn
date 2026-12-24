// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// From 0.9.6 (FIX-204; decision 01M9JRWET1HRMXKNP3FBAGZBDE): a checked change checks its command's deadline only at safe points. The
/// regression of December 11, 2026: the push of <c>records/candidate-review-and-096</c> recorded its intent, its next signed writes were
/// slowed by a contended disk past the client's fixed six-minute deadline, and the client walked away with no outcome, leaving the
/// intent <c>not-started</c> and its rerun refused. Here the same push, its signed writes slowed on the operation's clock, either
/// completes while it progresses, or, once it stalls past its deadline, records a no-effect outcome with its operation, and its rerun
/// is admitted. Once its intent is written the client waits for its answer: a dispatched effect and a stalled step are never abandoned.
/// A write that stalls before its first record stops waiting, saying the action resumes with the same command. No real time passes.
/// </summary>
public sealed class ChangeDeadlineTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APushWhoseSignedWritesAreSlowedPastTheOldDeadlineCompletes()
    {
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        // Each whole-estate judgment, which every signed write makes, takes 45 seconds on a contended disk, as on December 11: the push's
        // steps before its dispatch take past the old six-minute deadline, and its whole run past the command's own deadline, which passes
        // after its dispatch, where no safe point remains.
        f.Service.Session.Judged = _ => clock.Elapse(TimeSpan.FromSeconds(45));

        ChangeResponse pushed = await f.Service.ExerciseCheckedPushAsync(f.Push, Token).WaitAsync(TestTiming.HangTimeout, Token);

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal("observed-success", pushed.Status);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.True(clock.GetElapsedTime(0) > ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true), clock.GetElapsedTime(0).ToString());
    }

    [Fact]
    public async Task APushStoppedAtItsDeadlineBeforeDispatchRecordsNoEffectAndItsRerunIsAdmitted()
    {
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        // Once the intent is recorded, the next judgment stalls past the command's deadline and a stretch without progress, as the December 11
        // push's writes after its intent were slowed: it recorded its intent at 12:44:41, and nothing more before its client gave up.
        bool slowed = false;
        f.Service.Session.Judged = model =>
        {
            if (slowed || !model.Current("operation").Any(o => EstateModel.BodyString(o, "action") == "change-push")) return;
            slowed = true;
            clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true) + ClientOperation.StallLimit + TimeSpan.FromMinutes(1));
            Assert.True(SpinWait.SpinUntil(() => ClientOperationActivity.StopRequested, TestTiming.HangTimeout), "The client asks the change to stop at its next safe point.");
        };

        ChangeResponse stopped = await f.Service.ExerciseCheckedPushAsync(f.Push, Token).WaitAsync(TestTiming.HangTimeout, Token);

        // A normal answer, never a timeout: the intent is settled as a known failure that requested no effect, named by its operation.
        Assert.False(stopped.Ok);
        Assert.Equal("known-failure", stopped.Status);
        Assert.Equal(EstateService.DeadlineStopCode, stopped.Problem?.Code);
        Assert.NotNull(stopped.Operation);
        Assert.Contains("no repository effect was requested", stopped.Message, StringComparison.Ordinal);
        Assert.Contains("--reconciliation \"" + EstateService.DeadlineReconciliation + "\"", stopped.Message, StringComparison.Ordinal);
        Assert.Contains("while scanning exactly the push's commits", stopped.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        RecordEnvelope intent = f.Current("change-push");
        Assert.Equal(stopped.Operation!.Id, intent.Id);
        Assert.Equal("known-failure", EstateModel.BodyString(intent, "status"));
        Assert.False(intent.Body.TryGetProperty("dispatchedAt", out _));

        // The rerun, as its answer names it, is admitted and pushes.
        f.Service.Session.Judged = null;
        ChangeResponse rerun = await f.Service.ExerciseCheckedPushAsync(f.Push with { Reconciliation = EstateService.DeadlineReconciliation }, Token)
            .WaitAsync(TestTiming.HangTimeout, Token);
        Assert.True(rerun.Ok, rerun.Message);
        Assert.Equal("observed-success", rerun.Status);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void AFirstPublicPushStoppedDuringItsAdvertisementReadDoesNotDispatch()
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        string refs = ContentHash.Sha256("fixture advertised refs"u8);
        f.Adapter.HistorySnapshot = new(refs, new("scanner", "1.2.3", refs, "passed", 0), []);
        f.Adapter.ObservedHistory = refs;
        ChangeResponse scan = f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId));
        Assert.True(scan.Ok, scan.Message);
        var clock = new ClientClock();
        TimeSpan deadline = TimeSpan.FromMinutes(1);
        using IDisposable serving = ClientOperationActivity.Serving(deadline, clock);
        f.Adapter.BeforeHistoryObservation = () =>
        {
            clock.Elapse(deadline + ClientOperation.StallLimit);
            Assert.True(ClientOperationActivity.StopRequested);
        };

        ChangeResponse stopped = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(stopped.Ok);
        Assert.Equal("known-failure", stopped.Status);
        Assert.Equal(EstateService.DeadlineStopCode, stopped.Problem?.Code);
        Assert.Single(f.Adapter.HistoryObservations);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.False(f.Current("change-push").Body.TryGetProperty("dispatchedAt", out _));
    }

    [Fact]
    public async Task ADispatchedPushIsNeverAbandonedHoweverLongItsOwnBoundRuns()
    {
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        f.Adapter.BeforePush = () =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
        };

        Task<ChangeResponse> pushing = f.Service.ExerciseCheckedPushAsync(f.Push, Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        // Far past the deadline and the stretch without progress after which a step that dispatched nothing is given up.
        for (int i = 0; i < 4; i++)
        {
            clock.Elapse(ClientOperation.StallLimit + TimeSpan.FromMinutes(1));
            await Task.Delay(50, Token);
        }

        Assert.False(pushing.IsCompleted);
        release.Set();
        ChangeResponse pushed = await pushing.WaitAsync(TestTiming.HangTimeout, Token);
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal("observed-success", EstateModel.BodyString(f.Current("change-push"), "status"));
    }

    [Fact]
    public async Task AStepStalledAfterTheIntentIsWaitedForAndTheIntentSettledBeforeTheCommandAnswers()
    {
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        bool released = false;
        f.Scanner.BeforeScan = () =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            released = true;
        };

        Task<ChangeResponse> pushing = f.Service.ExerciseCheckedPushAsync(f.Push, Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        // Far past the deadline and the stretch without progress: the intent is written, so the client keeps waiting.
        for (int i = 0; i < 3; i++)
        {
            clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true) + ClientOperation.StallLimit);
            await Task.Delay(50, Token);
        }

        Assert.False(pushing.IsCompleted);
        release.Set();
        ChangeResponse stopped = await pushing.WaitAsync(TestTiming.HangTimeout, Token);

        // The answer comes only once the stalled step ended and the intent is settled at the next safe point, so the outcome the command
        // prints is the recorded one, whatever happens to its process afterwards.
        Assert.True(released);
        Assert.Equal("known-failure", stopped.Status);
        Assert.Equal(EstateService.DeadlineStopCode, stopped.Problem?.Code);
        RecordEnvelope intent = f.Current("change-push");
        Assert.Equal(stopped.Operation!.Id, intent.Id);
        Assert.Equal("known-failure", EstateModel.BodyString(intent, "status"));
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public async Task AChangeStalledBeforeItsIntentStopsWaitingWithNothingRecordedAndResumesWithTheSameCommand()
    {
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        long writes = f.Service.Session.Writes;
        using var stall = new FirstJudgmentStall(f.Service);

        Task<ChangeResponse> pushing = f.Service.ExerciseCheckedPushAsync(f.Push, Token);
        StoppedWrite write = await stall.StopWaitingAsync(pushing, clock, ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true));

        Assert.True(write.InProcess);
        Assert.False(write.Interrupted);
        Assert.True(write.NothingWritten);
        Assert.Null(write.Recorded);
        Assert.Null(write.Next);
        Assert.Equal(writes, stall.WritesWhenStopped);
    }

    [Theory]
    [InlineData("operator act")]
    [InlineData("operator close")]
    [InlineData("operator answer")]
    [InlineData("operator done")]
    public async Task AnOperatorActionStalledBeforeItWritesStopsWaitingWithNothingRecordedAndResumesWithTheSameCommand(string action)
    {
        using var f = new OperatorCloseFixture();
        var clock = new ClientClock();
        f.Api.OperationClock = clock;
        long writes = f.Api.Session.Writes;
        string by = f.Estate.OperatorId;
        using var stall = new FirstJudgmentStall(f.Api);

        (Task pending, string operation) = action switch
        {
            "operator act" => ((Task)f.Api.OperatorActAsync(new OperatorActRequest(by, [], All: true), Token), nameof(EstateService.OperatorAct)),
            "operator close" => (f.Api.OperatorCloseAsync(new OperatorCloseRequest(by, [], All: true), Token), nameof(EstateService.OperatorClose)),
            "operator answer" => (f.Api.OperatorAnswerAsync(new OperatorAnswerRequest(by, [], All: true), Token), nameof(EstateService.OperatorAnswer)),
            _ => (((IEstateApi)f.Api).OperatorRequestDoneAsync(new string('0', 26), new OperatorRequestCloseRequest(by), Token), nameof(IEstateApi.OperatorRequestDone)),
        };
        StoppedWrite write = await stall.StopWaitingAsync(pending, clock, ClientOperation.Deadline(operation, mayHaveEffect: true));

        // The command line then says the action resumes with the same command (ChangesDeadlineCommandTests): nothing was written, and the
        // process the runtime ran in ends with the command.
        Assert.True(write.InProcess);
        Assert.True(write.NothingWritten);
        Assert.Null(write.Recorded);
        Assert.Null(write.Next);
        Assert.Equal(writes, stall.WritesWhenStopped);
    }

    [Fact]
    public async Task AWriteWhoseClientStoppedBeforeItWroteIsRefusedWhenItReachesTheWriteLock()
    {
        // FIX-204: the stop before any write marks the operation, and a write it reaches afterwards is refused at the write lock, so the stop's
        // "nothing was written" holds even in a process that outlives the client, as the Workbench or MCP does.
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        var judging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        long writes = f.Service.Session.Writes;
        int decisions = f.Service.Session.Load().OfType("decision").Count();
        using JsonDocument decision = JsonDocument.Parse($$"""
            {"title":"A late decision","statement":"Written after the client stopped waiting.","summary":"Late.","synthesis":"Late.","effects":["None."],
             "affects":[],"decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"2026-12-11T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """);
        Task<WriteOutcome>? inner = null;
        Task<WriteOutcome> observed = ClientOperation.RunAsync("NewRecord", _ => inner = Task.Run(() =>
        {
            using IDisposable retained = f.Service.RetainClientOperation();
            judging.SetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            return f.Service.NewRecord(new NewRecordRequest("decision", f.Estate.OperatorId, decision.RootElement));
        }), () => true, null, clock, Token);

        await judging.Task.WaitAsync(TestTiming.HangTimeout, Token);
        clock.Elapse(ClientOperation.EffectDeadline + ClientOperation.StallLimit);
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => observed.WaitAsync(TestTiming.HangTimeout, Token));
        Assert.True(Assert.IsType<StoppedWrite>(failure.Write).NothingWritten);
        release.Set();

        WriteOutcome late = await inner!.WaitAsync(TestTiming.HangTimeout, Token);
        Assert.False(late.Ok);
        Assert.Contains("stopped waiting before this write", late.Problem!.Message, StringComparison.Ordinal);
        Assert.Equal(writes, f.Service.Session.Writes);
        Assert.Equal(decisions, f.Service.Session.Load().OfType("decision").Count());
    }

    [Fact]
    public async Task AnObserveStoppedAfterItsUncertainRevisionSaysWhatItRecorded()
    {
        using var f = new ChangesFlowTests.Fixture();
        // An intent left not-started, as an abandoned command leaves it.
        f.Adapter.BeforePrepare = () => throw new NotSupportedException("The command's process ended here.");
        Assert.Throws<NotSupportedException>(() => f.Service.ExerciseCheckedPush(f.Push));
        RecordEnvelope intent = f.Current("change-push");
        Assert.Equal("not-started", EstateModel.BodyString(intent, "status"));
        var clock = new ClientClock();
        f.Adapter.BeforePrepare = null;
        // The daemon serving the observation asks it to stop once the uncertain revision is written and the deadline and a stretch without
        // progress have passed, before it observes the host.
        using IDisposable serving = ClientOperationActivity.Serving(TimeSpan.FromMinutes(1), clock);
        bool stopped = false;
        Action<RecordEnvelope>? journal = f.Service.Session.Written;
        f.Service.Session.Written = record =>
        {
            journal?.Invoke(record);
            if (stopped || record.Supersedes is null || EstateModel.BodyString(record, "status") != "uncertain") return;
            stopped = true;
            clock.Elapse(TimeSpan.FromMinutes(1) + ClientOperation.StallLimit);
        };

        ChangeResponse observed = f.Service.ChangesObserve(new(intent.Id, f.Estate.OperatorId));

        Assert.True(stopped);
        Assert.False(observed.Ok);
        Assert.Equal(EstateService.DeadlineStopCode, observed.Problem?.Code);
        RecordEnvelope bridge = f.Current("change-push");
        Assert.Equal("uncertain", EstateModel.BodyString(bridge, "status"));
        Assert.Contains("after it recorded the original operation as uncertain (revision " + bridge.Id + ")", observed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("unchanged", observed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(f.Service.Session.Load().OfType("operation"), o => EstateModel.BodyString(o, "action") == "change-observe");
    }

    [Fact]
    public async Task AnObserveStoppedAtItsDeadlineRecordsNothingAndNamesTheSameCommand()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Adapter.Uncertain = true;
        ChangeResponse uncertain = f.Service.ExerciseCheckedPush(f.Push);
        Assert.Equal("uncertain", uncertain.Status);
        int records = f.Service.Session.Load().OfType("operation").Count();
        var clock = new ClientClock();
        f.Adapter.BeforePrepare = () => Assert.Fail("Nothing is prepared.");
        // A daemon serves the observation under its deadline, which has passed, with a stretch without progress, when the observation begins.
        using IDisposable serving = ClientOperationActivity.Serving(TimeSpan.FromMinutes(1), clock);
        clock.Elapse(TimeSpan.FromMinutes(1) + ClientOperation.StallLimit);

        ChangeResponse observed = f.Service.ChangesObserve(new(uncertain.Operation!.Id, f.Estate.OperatorId));

        Assert.False(observed.Ok);
        Assert.Equal(EstateService.DeadlineStopCode, observed.Problem?.Code);
        Assert.Contains($"vericairn changes observe --operation {uncertain.Operation.Id} --by {f.Estate.OperatorId}", observed.Message, StringComparison.Ordinal);
        Assert.Contains("before it recorded or observed anything; the original operation is unchanged", observed.Message, StringComparison.Ordinal);
        Assert.Equal(records, f.Service.Session.Load().OfType("operation").Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExactAuditRecoveryStoppedBeforeItsFirstWriteRecordsAndSignsNothing(bool stopDuringRecovery)
    {
        var provider = new TargetAuditTests.AuditProvider();
        using var f = new ChangesFlowTests.Fixture(provider: provider);
        var signer = f.Estate.AdmitFileSigner();
        f.SeedPull();
        provider.TargetAuditVisibility = "public";
        f.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "ask")) throw new IOException("Interrupted audit ask.");
        };
        ChangeResponse merge = f.Service.ChangesMerge(f.Merge);
        RecordWritten receipt = Assert.IsType<RecordWritten>(merge.Audit);
        Assert.Null(merge.AuditAsk);
        f.Service.BeforeValidatingRecords = null;
        long writes = f.Service.Session.Writes;
        int signatures = 0;
        f.Service.BeforeSigningRecord = () => signatures++;

        var clock = new ClientClock();
        TimeSpan expired = TimeSpan.FromMinutes(1) + ClientOperation.StallLimit;
        long lockedJudgments = f.Service.Session.LockedJudgments;
        ChangeResponse stopped;
        using (ClientOperationActivity.Serving(TimeSpan.FromMinutes(1), clock))
        {
            if (stopDuringRecovery) f.Service.Session.Judged = _ =>
            {
                if (f.Service.Session.LockedJudgments > lockedJudgments) clock.Elapse(expired);
            };
            else clock.Elapse(expired);
            Assert.Equal(!stopDuringRecovery, ClientOperationActivity.StopRequested);

            stopped = f.Service.ChangesObserve(new(receipt.Id, f.Estate.OperatorId));

            Assert.True(ClientOperationActivity.StopRequested);
            f.Service.Session.Judged = null;
        }

        Assert.Equal(0, signatures);
        Assert.Equal(writes, f.Service.Session.Writes);
        Assert.False(stopped.Ok);
        Assert.Equal(EstateService.DeadlineStopCode, stopped.Problem?.Code);
        Assert.Contains($"changes observe --operation {receipt.Id} --by {f.Estate.OperatorId}", stopped.Message, StringComparison.Ordinal);
        Assert.Empty(f.Service.Session.Load().Current("ask"));
        ChangeResponse recovered = f.Service.ChangesObserve(new(receipt.Id, f.Estate.OperatorId));
        Assert.True(recovered.Ok, recovered.Message);
        Assert.Equal(receipt, recovered.Observation);
        Assert.Equal(1, signatures);
        RecordEnvelope ask = Assert.Single(f.Service.Session.Load().Current("ask"));
        Assert.Equal(receipt.Hash, ask.Subject?.Hash);
        Assert.Equal(signer.DeviceId, Assert.Single(ask.Signatures).Device);
    }

    // Stalls an operation in its first judgment of the estate, before it writes anything, with no progress; StopWaitingAsync passes the
    // deadline and a stretch without progress on the operation's clock and returns what the client says it stopped at, then ends the stall.
    private sealed class FirstJudgmentStall : IDisposable
    {
        private readonly EstateService service;
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim release = new();
        private readonly ManualResetEventSlim ended = new();
        private int stalled;

        internal FirstJudgmentStall(EstateService service)
        {
            this.service = service;
            service.Session.Judged = _ =>
            {
                if (Interlocked.Exchange(ref stalled, 1) == 1) return;
                entered.TrySetResult();
                Assert.True(release.Wait(TestTiming.HangTimeout));
                ended.Set();
                // The operation ends here, as it would with the command's process.
                throw new IOException("The command's process ended.");
            };
        }

        internal long WritesWhenStopped { get; private set; } = -1;

        internal async Task<StoppedWrite> StopWaitingAsync(Task pending, ClientClock clock, TimeSpan deadline)
        {
            await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            clock.Elapse(deadline);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
            clock.Elapse(ClientOperation.StallLimit);
            ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => pending.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            // Nothing was written and nothing will be: the outcome is known.
            Assert.False(failure.OutcomeUnknown);
            WritesWhenStopped = service.Session.Writes;
            return Assert.IsType<StoppedWrite>(failure.Write);
        }

        public void Dispose()
        {
            release.Set();
            if (Volatile.Read(ref stalled) == 1) Assert.True(ended.Wait(TestTiming.HangTimeout));
            // The operation unwinds from the stall before the estate it reads is disposed.
            Thread.Sleep(100);
            service.Session.Judged = null;
        }
    }
}
