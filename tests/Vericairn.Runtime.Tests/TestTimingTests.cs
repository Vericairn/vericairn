// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Sockets;
using System.Threading.Channels;
using Vericairn.Records.Tests;
using Xunit.Sdk;

namespace Vericairn.Runtime.Tests;

public sealed class TestTimingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileBarrierObservesReadinessBeforeOrAfterTheWaitStarts(bool alreadyReady)
    {
        using var estate = new TestEstate();
        string path = Path.Combine(estate.Root, "ready");
        if (alreadyReady) File.WriteAllText(path, "ready");
        using var changed = new FileSignal(estate.Root);
        Task waiting = changed.UntilAsync(() => File.Exists(path), "fixture readiness", TestContext.Current.CancellationToken);
        if (!alreadyReady)
        {
            Assert.False(waiting.IsCompleted);
            File.WriteAllText(path, "ready");
        }

        await waiting.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task AFileBarrierObservesNestedCreationAndAnAtomicReplacement()
    {
        using var estate = new TestEstate();
        string path = Path.Combine(estate.Root, "nested", "ready");
        using var changed = new FileSignal(estate.Root);
        Task created = changed.UntilAsync(() => File.Exists(path), "nested creation", TestContext.Current.CancellationToken);
        Assert.False(created.IsCompleted);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "before");
        await created.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Task replaced = changed.UntilAsync(() => File.ReadAllText(path) == "after", "atomic replacement", TestContext.Current.CancellationToken);
        Assert.False(replaced.IsCompleted);
        File.WriteAllText(path + ".next", "after");
        File.Move(path + ".next", path, overwrite: true);
        await replaced.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.Equal("after", File.ReadAllText(path));
    }

    // CODE-94: a .NET child process whose TMPDIR is in the watched tree creates its diagnostic socket there. A socket cannot be opened
    // for events on macOS (EOPNOTSUPP), and the barrier failed both when it started and when a later change made it register again.
    // A socket in the tree, before the watch starts or appearing during it, leaves the barrier observing the files beside it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileBarrierObservesFilesBesideAUnixSocket(bool socketFirst)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The diagnostic socket and the event-only open are Unix behaviors.");
        TestPrerequisites.RequireLocalIpc();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        DirectoryInfo directory = Directory.CreateTempSubdirectory("vc-socket-");
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            string nested = Directory.CreateDirectory(Path.Combine(directory.FullName, "nested")).FullName;
            string ready = Path.Combine(nested, "ready");
            if (socketFirst) socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(nested, "s")));
            using var changed = new FileSignal(directory.FullName);
            if (!socketFirst)
            {
                // The socket's appearance is a change: the barrier registers the tree again and must not fail on it.
                Task appeared = changed.UntilAsync(() => File.Exists(Path.Combine(nested, "s")), "the socket to appear", cancel);
                socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(nested, "s")));
                await appeared.WaitAsync(TestTiming.HangTimeout, cancel);
            }

            Task waiting = changed.UntilAsync(() => File.Exists(ready), "a file beside the socket", cancel);
            Assert.False(waiting.IsCompleted);
            File.WriteAllText(ready, "ready");
            await waiting.WaitAsync(TestTiming.HangTimeout, cancel);
        }
        finally
        {
            socket.Dispose();
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AFileBarrierStopsWaitingForAReadBlockedAfterANotification()
    {
        using var estate = new TestEstate();
        using var changed = new FileSignal(estate.Root);
        var clock = new ClientClock();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        TaskCompletionSource firstRead = TestTiming.Signal();
        TaskCompletionSource blocked = TestTiming.Signal();
        TaskCompletionSource released = TestTiming.Signal();
        using var release = new ManualResetEventSlim();
        int reads = 0;
        Task waiting = changed.UntilAsync(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                firstRead.SetResult();
                return false;
            }

            blocked.SetResult();
            release.Wait(cancel);
            released.SetResult();
            return true;
        }, "the next run observation", TestTiming.HangTimeout, clock, cancel);

        try
        {
            await firstRead.Task.WaitAsync(TestTiming.HangTimeout, cancel);
            changed.Notify();
            await blocked.Task.WaitAsync(TestTiming.HangTimeout, cancel);
            clock.Elapse(TestTiming.HangTimeout);
            var failure = await Assert.ThrowsAnyAsync<XunitException>(() => waiting.WaitAsync(TestTiming.HangTimeout, cancel));
            Assert.Contains("Timed out waiting for the next run observation", failure.Message, StringComparison.Ordinal);
            Assert.False(released.Task.IsCompleted);
        }
        finally
        {
            release.Set();
            if (blocked.Task.IsCompletedSuccessfully) await released.Task.WaitAsync(TestTiming.HangTimeout, cancel);
        }
    }

    [Fact]
    public async Task AFileBarrierRejectsAReadThatTurnsTrueAfterTheDeadline()
    {
        using var estate = new TestEstate();
        using var changed = new FileSignal(estate.Root);
        var clock = new ClientClock();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var failure = await Assert.ThrowsAnyAsync<XunitException>(() => changed.UntilAsync(() =>
        {
            // The clock advances past the ceiling with its cancellation callback still pending.
            clock.Advance(TestTiming.HangTimeout + TimeSpan.FromTicks(1));
            return true;
        }, "an in-budget observation", TestTiming.HangTimeout, clock, cancel));
        Assert.Contains("Timed out waiting for an in-budget observation", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AParallelObservationCanFinishAfterTheOrdinaryCeilingButStillHasADeadline()
    {
        var clock = new ClientClock();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var observation = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> waiting = TestTiming.WaitForParallelAsync(observation.Task, clock, cancel);
        clock.Elapse(TestTiming.HangTimeout + TimeSpan.FromTicks(1));
        observation.SetResult(7);
        Assert.Equal(7, await waiting);

        Task stuck = TestTiming.WaitForParallelAsync(TestTiming.Signal().Task, clock, cancel);
        clock.Elapse(TestTiming.JourneyHangTimeout);
        await Assert.ThrowsAsync<TimeoutException>(() => stuck.WaitAsync(TestTiming.HangTimeout, cancel));
        Assert.True(stuck.IsFaulted, "The observation wait did not enforce its own deadline.");
    }

    // FIX-170: a watcher whose buffer overflows, as Windows' does under heavy file activity, has lost which changes it saw, not that
    // something changed. The wait checks its condition again and goes on waiting, where it failed with InternalBufferOverflowException;
    // any other failure of the watcher still ends the wait with that failure.
    [Fact]
    public async Task AWatcherOverflowMakesAFileBarrierCheckAgainAndGoOnWaiting()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        DirectoryInfo quiet = Directory.CreateTempSubdirectory("vericairn-file-signal-");
        try
        {
            int ready = 0, checks = 0;
            TaskCompletionSource checkedAgain = TestTiming.Signal();
            using (var changed = new FileSignal(quiet.FullName))
            {
                Task waiting = changed.UntilAsync(() =>
                {
                    if (Interlocked.Increment(ref checks) == 2) checkedAgain.TrySetResult();
                    return Volatile.Read(ref ready) == 1;
                }, "a condition only an overflow reports", cancel);
                Assert.False(waiting.IsCompleted);

                // An overflow while the condition does not hold: it is checked again, and the wait goes on.
                changed.Failed(new InternalBufferOverflowException());
                await Task.WhenAny(checkedAgain.Task, waiting).WaitAsync(TestTiming.HangTimeout, cancel);
                Assert.True(checkedAgain.Task.IsCompleted, waiting.Exception?.ToString());
                Assert.False(waiting.IsCompleted);

                // The condition comes to hold with nothing reported but an overflow: the wait sees it.
                Volatile.Write(ref ready, 1);
                changed.Failed(new InternalBufferOverflowException());
                await waiting.WaitAsync(TestTiming.HangTimeout, cancel);
            }

            using var failing = new FileSignal(quiet.FullName);
            Task failed = failing.UntilAsync(() => false, "a condition that never holds", cancel);
            failing.Failed(new IOException("The watcher failed."));
            ChannelClosedException closed = await Assert.ThrowsAsync<ChannelClosedException>(() => failed.WaitAsync(TestTiming.HangTimeout, cancel));
            Assert.IsType<IOException>(closed.InnerException);
        }
        finally
        {
            quiet.Delete(recursive: true);
        }
    }

    [Fact]
    public void AManualClockFiresOneShotAndPeriodicTimersOnlyWhenAdvanced()
    {
        var clock = new ClientClock(allowPeriodic: true);
        int once = 0, repeated = 0;
        using ITimer one = clock.CreateTimer(_ => once++, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        using ITimer periodic = clock.CreateTimer(_ => repeated++, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        clock.FireDueTimers();
        Assert.Equal((0, 0), (once, repeated));
        clock.Elapse(TimeSpan.FromSeconds(1));
        Assert.Equal((1, 0), (once, repeated));
        clock.Elapse(TimeSpan.FromSeconds(1));
        Assert.Equal((1, 1), (once, repeated));
        clock.Elapse(TimeSpan.FromSeconds(2));
        Assert.Equal((1, 2), (once, repeated));
        periodic.Dispose();
        clock.Elapse(TimeSpan.FromDays(1));
        Assert.Equal((1, 2), (once, repeated));
    }

    [Fact]
    public void AMissingOutsidePrerequisiteIsNamedBeforeAnyTestAction()
    {
        Exception failure = Assert.ThrowsAny<Exception>(() => TestPrerequisites.RequireExecutable("vericairn-test-missing-prerequisite"));
        Assert.Contains("Missing prerequisite: vericairn-test-missing-prerequisite", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("skip", failure.Message, StringComparison.OrdinalIgnoreCase);
    }
}
