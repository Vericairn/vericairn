// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// An operation that may write can sign with a device that waits up to five minutes for its owner's presence. Its client keeps
/// observing for longer than that, so a Touch ID prompt answered in time is not reported as an unknown outcome (FIX-78, issue 251);
/// a timeout after the window still reports an unknown outcome, and nothing retries. From 0.9.6 (FIX-204) that window is the write's
/// deadline, after which its client asks it to stop at a safe point and keeps waiting while it progresses.
/// </summary>
public sealed class ClientPresenceDeadlineTests
{
    [Fact]
    public void EveryWriteIsObservedForLongerThanThePresenceWait()
    {
        Assert.Equal(DeviceKeyStores.PresenceWait, ClientOperation.PresenceWait);
        Assert.True(ClientOperation.EffectDeadline > ClientOperation.PresenceWait);
        foreach (string operation in new[] { "NewRecord", "WorkNew", "Assign", "Attempt", "GoalActivate", "DeviceRevoke", "OperatorRequestWrite", "PackagesDeprecate" })
        {
            Assert.Equal(ClientOperation.EffectDeadline, ClientOperation.Deadline(operation, mayHaveEffect: true));
        }

        // A longer named deadline is kept, and a read keeps its short one.
        Assert.Equal(TimeSpan.FromMinutes(15), ClientOperation.Deadline("RunStart", mayHaveEffect: true));
        Assert.Equal(TimeSpan.FromSeconds(30), ClientOperation.Deadline("NewRecord", mayHaveEffect: false));
        Assert.Equal(TimeSpan.FromSeconds(30), ClientOperation.Deadline("Health"));
    }

    [Fact]
    public async Task AWriteWaitingOnPresenceIsStillObservedAtFiveMinutes()
    {
        var clock = new ClientClock();
        var signed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        Task<string> observed = ClientOperation.RunAsync("NewRecord", _ => { calls++; return signed.Task; }, () => true, null, clock, TestContext.Current.CancellationToken);

        clock.Elapse(TimeSpan.FromSeconds(35));
        Assert.False(observed.IsCompleted);
        clock.Elapse(TimeSpan.FromSeconds(270));
        Assert.False(observed.IsCompleted);
        signed.SetResult("written");

        Assert.Equal("written", await observed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AWritePastTheWindowReportsAnUnknownOutcomeAndIsNotRetried()
    {
        var clock = new ClientClock();
        var signed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        Task<string> observed = ClientOperation.RunAsync("NewRecord", _ => { calls++; return signed.Task; }, () => true, null, clock, TestContext.Current.CancellationToken);

        // From 0.9.6 (FIX-204) the deadline asks the write to stop at its next safe point, and its client keeps waiting for the answer: it
        // stops only after a stretch without progress.
        clock.Elapse(ClientOperation.EffectDeadline);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(observed.IsCompleted);
        clock.Elapse(ClientOperation.StallLimit);
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => observed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        Assert.Null(failure.Read);
        StoppedWrite write = Assert.IsType<StoppedWrite>(failure.Write);
        Assert.Equal(("NewRecord", ClientOperation.EffectDeadline, ClientOperation.StallLimit), (write.Operation, write.Deadline, write.Stall));
        Assert.Equal(1, calls);
        signed.SetResult("written later");
    }

    [Fact]
    public async Task AWriteThatKeepsReportingProgressIsWaitedForPastItsDeadlineAndNotAskedToStop()
    {
        // FIX-204: each stage the write's runtime reports is progress; past its deadline the client waits, whatever the total, while it
        // progresses, and asks it to stop only after a stretch without progress.
        var clock = new ClientClock();
        var progressing = new SemaphoreSlim(0);
        var proceed = new SemaphoreSlim(0);
        bool asked = false;
        Task<string> observed = ClientOperation.RunAsync("NewRecord", _ => Task.Run(() =>
        {
            for (int step = 0; step < 6; step++)
            {
                using (ClientOperationActivity.Stage("step " + step)) { }
                progressing.Release();
                Assert.True(proceed.Wait(TestTiming.HangTimeout));
            }
            asked = ClientOperationActivity.StopRequested;
            return "answered at a safe point";
        }), () => true, null, clock, TestContext.Current.CancellationToken);

        for (int step = 0; step < 6; step++)
        {
            Assert.True(await progressing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            clock.Elapse(ClientOperation.StallLimit - TimeSpan.FromMinutes(1));
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.False(observed.IsCompleted);
            proceed.Release();
        }

        Assert.Equal("answered at a safe point", await observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
        Assert.False(asked);
    }

    [Fact]
    public async Task AWriteThatHasBegunWritingIsAskedToStopButNeverGivenUpOnAStall()
    {
        // FIX-204: once the operation takes the write lock its client waits for its answer: a stall past the deadline only asks it to stop.
        var clock = new ClientClock();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        Task<bool> observed = ClientOperation.RunAsync("NewRecord", _ => Task.Run(() =>
        {
            Assert.True(ClientOperationActivity.Commit());
            writing.SetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            return ClientOperationActivity.StopRequested;
        }), () => true, null, clock, TestContext.Current.CancellationToken);

        await writing.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        for (int i = 0; i < 3; i++)
        {
            clock.Elapse(ClientOperation.EffectDeadline + ClientOperation.StallLimit);
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        Assert.False(observed.IsCompleted);
        release.Set();
        Assert.True(await observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFirstInterruptOfAWriteThatHasBegunWritingAsksItToStopAndASecondStopsAtOnce(bool second)
    {
        // FIX-204: under the command line's interrupt, a write that has begun writing is asked to stop at its next safe point and waited for,
        // with a notice; a second interrupt stops at once, naming what it last recorded.
        var clock = new ClientClock();
        using var caller = new CancellationTokenSource();
        using var force = new CancellationTokenSource();
        var notices = new List<string>();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        Task<string> observed;
        using (ClientInterrupt.Open(notices.Add, force.Token))
        {
            observed = ClientOperation.RunAsync("ChangesPush", _ => Task.Run(() =>
            {
                Assert.True(ClientOperationActivity.Commit());
                ClientOperationActivity.Wrote("01M9JJ4R3M793QQ2H718F7JX68", "Operation 01M9JJ4R3M793QQ2H718F7JX68 is recorded not-started");
                writing.SetResult();
                Assert.True(release.Wait(TestTiming.HangTimeout));
                return ClientOperationActivity.StopRequested ? "stopped at the next safe point" : "not asked";
            }), () => true, null, clock, caller.Token);
        }

        await writing.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        await caller.CancelAsync();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(observed.IsCompleted);
        Assert.Equal([ClientOperation.InterruptNotice], notices);
        if (second)
        {
            await force.CancelAsync();
            ClientCancelledException stopped = await Assert.ThrowsAsync<ClientCancelledException>(() => observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            Assert.True(stopped.OutcomeUnknown);
            StoppedWrite write = Assert.IsType<StoppedWrite>(stopped.Write);
            Assert.True(write.Interrupted);
            Assert.Equal("01M9JJ4R3M793QQ2H718F7JX68", write.Recorded);
            release.Set();
            return;
        }

        release.Set();
        Assert.Equal("stopped at the next safe point", await observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AWriteThatHangsAfterItBeganWritingStopsAtTheCeilingSayingItsRecordsMayBePartWritten()
    {
        // FIX-204: the wait for a write that has begun writing is bounded by the ceiling, set in one place; past it the client stops waiting
        // and says the records may be part-written, never that nothing was written.
        var clock = new ClientClock();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        Task<string> observed = ClientOperation.RunAsync("ChangesPush", _ => Task.Run(() =>
        {
            ClientOperationActivity.Hosted();
            Assert.True(ClientOperationActivity.Commit());
            ClientOperationActivity.Wrote("01M9JJ4R3M793QQ2H718F7JX68", "Operation 01M9JJ4R3M793QQ2H718F7JX68 is recorded not-started");
            writing.SetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            return "hung step returned";
        }), () => true, null, clock, TestContext.Current.CancellationToken);

        await writing.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        TimeSpan step = ClientOperation.Deadline("ChangesPush", mayHaveEffect: true) + ClientOperation.StallLimit;
        for (TimeSpan passed = step; passed < ClientOperation.WriteCeiling; passed += step)
        {
            clock.Elapse(step);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.False(observed.IsCompleted);
        }

        clock.Elapse(step);
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        StoppedWrite write = Assert.IsType<StoppedWrite>(failure.Write);
        Assert.True(write.Ceiling);
        Assert.True(write.Committed);
        Assert.False(write.NothingWritten);
        Assert.Equal("01M9JJ4R3M793QQ2H718F7JX68", write.Recorded);
        Assert.Equal(TimeSpan.FromHours(2), ClientOperation.WriteCeiling);
        release.Set();
    }

    [Fact]
    public async Task AWriteStoppedBeforeItWritesWritesNothingAfterwardsAndItsOutcomeIsKnown()
    {
        // FIX-204: the client stops waiting before the first write only by marking the operation so that it writes nothing afterwards: "nothing
        // was written" stays true however late the runtime gets to its write.
        var clock = new ClientClock();
        var judging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        Task<bool>? inner = null;
        Task<bool> observed = ClientOperation.RunAsync("OperatorRequestDone", _ => inner = Task.Run(() =>
        {
            ClientOperationActivity.Hosted();
            judging.SetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            return ClientOperationActivity.Commit();
        }), () => true, null, clock, TestContext.Current.CancellationToken);

        await judging.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        clock.Elapse(ClientOperation.EffectDeadline + ClientOperation.StallLimit);
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
        StoppedWrite write = Assert.IsType<StoppedWrite>(failure.Write);
        Assert.True(write.NothingWritten);
        release.Set();
        Assert.False(await inner!.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnInterruptBeforeAWriteBeginsWritingStopsAtOnce()
    {
        var clock = new ClientClock();
        using var caller = new CancellationTokenSource();
        using var force = new CancellationTokenSource();
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> observed;
        using (ClientInterrupt.Open(_ => Assert.Fail("Nothing to wait for is announced."), force.Token))
            observed = ClientOperation.RunAsync("ChangesPush", _ => answer.Task, () => true, null, clock, caller.Token);

        await caller.CancelAsync();
        ClientCancelledException stopped = await Assert.ThrowsAsync<ClientCancelledException>(() => observed.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
        Assert.Null(stopped.Write);
        answer.SetResult("late");
    }

    [Fact]
    public async Task AWriteWithItsOwnTimeoutKeepsAFixedWallClock()
    {
        var clock = new ClientClock();
        var signed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> observed = ClientOperation.RunAsync("NewRecord", _ => signed.Task, () => true, TimeSpan.FromMinutes(2), clock, TestContext.Current.CancellationToken);

        clock.Elapse(TimeSpan.FromMinutes(2));
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => observed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        Assert.Null(failure.Write);
        signed.SetResult("late");
    }

    [Fact]
    public async Task AReadKeepsItsShortDeadline()
    {
        var clock = new ClientClock();
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> observed = ClientOperation.RunAsync("Health", _ => answer.Task, () => false, null, clock, TestContext.Current.CancellationToken);

        clock.Elapse(TimeSpan.FromSeconds(30));
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => observed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
        answer.SetResult("late");
    }
}
