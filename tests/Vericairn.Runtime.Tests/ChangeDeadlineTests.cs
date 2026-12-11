// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// From 0.9.6 (FIX-204; decision 01M9JRWET1HRMXKNP3FBAGZBDE): a checked change checks its command's deadline only at safe points. The
/// regression of December 11, 2026: the push of <c>records/candidate-review-and-096</c> recorded its intent, its next signed writes were
/// slowed by a contended disk past the client's fixed six-minute deadline, and the client walked away with no outcome, leaving the
/// intent <c>not-started</c> and its rerun refused. Here the same push, its signed writes slowed on the operation's clock, either
/// completes or records a no-effect outcome with its operation, and its rerun is admitted; a dispatched effect is never abandoned; and a
/// client that stops waiting on a stalled step names that step, the operation and the observe command. No real time passes.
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

        ChangeResponse pushed = await ((IEstateApi)f.Service).ChangesPushAsync(f.Push, Token).WaitAsync(TestTiming.HangTimeout, Token);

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
        // Once the intent is recorded, the next judgment is slowed past the command's deadline, as the December 11 push's writes after its
        // intent were: it recorded its intent at 12:44:41, and nothing more before its client gave up six minutes later.
        bool slowed = false;
        f.Service.Session.Judged = model =>
        {
            if (slowed || !model.Current("operation").Any(o => EstateModel.BodyString(o, "action") == "change-push")) return;
            slowed = true;
            clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true) + TimeSpan.FromMinutes(1));
            Assert.True(SpinWait.SpinUntil(() => ClientOperationActivity.StopRequested, TestTiming.HangTimeout), "The client asks the change to stop at its next safe point.");
        };

        ChangeResponse stopped = await ((IEstateApi)f.Service).ChangesPushAsync(f.Push, Token).WaitAsync(TestTiming.HangTimeout, Token);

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
        ChangeResponse rerun = await ((IEstateApi)f.Service).ChangesPushAsync(f.Push with { Reconciliation = EstateService.DeadlineReconciliation }, Token)
            .WaitAsync(TestTiming.HangTimeout, Token);
        Assert.True(rerun.Ok, rerun.Message);
        Assert.Equal("observed-success", rerun.Status);
        Assert.Equal(1, f.Adapter.Pushes);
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

        Task<ChangeResponse> pushing = ((IEstateApi)f.Service).ChangesPushAsync(f.Push, Token);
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
    public async Task AClientThatStopsWaitingOnAStalledStepNamesItAndTheIntentIsStillSettled()
    {
        using var f = new ChangesFlowTests.Fixture();
        var clock = new ClientClock();
        f.Service.OperationClock = clock;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        f.Scanner.BeforeScan = () =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
        };

        Task<ChangeResponse> pushing = ((IEstateApi)f.Service).ChangesPushAsync(f.Push, Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        TimeSpan deadline = ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true);
        clock.Elapse(deadline);
        await Task.Delay(50, Token);
        Assert.False(pushing.IsCompleted);
        clock.Elapse(ClientOperation.StallLimit);

        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => pushing.WaitAsync(TestTiming.HangTimeout, Token));
        Assert.True(failure.OutcomeUnknown);
        StoppedWrite write = Assert.IsType<StoppedWrite>(failure.Write);
        RecordEnvelope intent = f.Current("change-push");
        Assert.Equal("scanning exactly the push's commits", write.Stage);
        Assert.Equal(intent.Id, write.Recorded);
        Assert.Equal($"vericairn changes observe --operation {intent.Id} --by {f.Estate.OperatorId}", write.Next);
        Assert.Equal(deadline, write.Deadline);

        // The runtime, still running, settles its intent at its next safe point: never left not-started.
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => EstateModel.BodyString(f.Current("change-push"), "status") == "known-failure", TestTiming.HangTimeout));
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public async Task AnObserveStoppedAtItsDeadlineRecordsNothingAndNamesTheSameCommand()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Adapter.Uncertain = true;
        ChangeResponse uncertain = f.Service.ChangesPush(f.Push);
        Assert.Equal("uncertain", uncertain.Status);
        int records = f.Service.Session.Load().OfType("operation").Count();
        var clock = new ClientClock();
        f.Adapter.BeforePrepare = () => Assert.Fail("Nothing is prepared.");
        // A daemon serves the observation under its deadline, which has passed when the observation begins.
        using IDisposable serving = ClientOperationActivity.Serving(TimeSpan.FromMinutes(1), clock);
        clock.Elapse(TimeSpan.FromMinutes(2));

        ChangeResponse observed = f.Service.ChangesObserve(new(uncertain.Operation!.Id, f.Estate.OperatorId));

        Assert.False(observed.Ok);
        Assert.Equal(EstateService.DeadlineStopCode, observed.Problem?.Code);
        Assert.Contains($"vericairn changes observe --operation {uncertain.Operation.Id} --by {f.Estate.OperatorId}", observed.Message, StringComparison.Ordinal);
        Assert.Equal(records, f.Service.Session.Load().OfType("operation").Count());
    }
}
