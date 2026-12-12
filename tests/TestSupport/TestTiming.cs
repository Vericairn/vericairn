// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Threading.Channels;

namespace Vericairn.TestSupport;

/// <summary>Ceilings detect a hung test. Only a signal or a controlled clock establishes readiness.</summary>
internal static class TestTiming
{
    internal const int HangTimeoutMilliseconds = 120_000;
    internal static readonly TimeSpan HangTimeout = TimeSpan.FromMilliseconds(HangTimeoutMilliseconds);

    /// <summary>The ceiling for a whole journey of many signed writes and Git commands. Such a journey takes about forty
    /// seconds on a fast machine and more than two minutes on a loaded Windows runner, so the ordinary ceiling would stop a
    /// slow journey rather than a hung one.</summary>
    internal static readonly TimeSpan JourneyHangTimeout = TimeSpan.FromMinutes(10);

    // Parallel run journeys share the host with other signed writes, Git calls and native subprocesses.
    internal static readonly TimeSpan ParallelHangTimeout = JourneyHangTimeout;

    internal static Task WaitForParallelAsync(Task task, TimeProvider? clock = null, CancellationToken cancellationToken = default) =>
        task.WaitAsync(ParallelHangTimeout, clock ?? TimeProvider.System, cancellationToken);

    internal static async Task<T> WaitForParallelAsync<T>(Task<T> task, TimeProvider? clock = null, CancellationToken cancellationToken = default)
    {
        await WaitForParallelAsync((Task)task, clock, cancellationToken).ConfigureAwait(false);
        return await task.ConfigureAwait(false);
    }

    internal static Task WaitForCleanupAsync(Task cleanup, TimeProvider? clock)
    {
        // A caller that has stopped waiting may never see an eventual cleanup failure.
        _ = cleanup.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return cleanup.WaitAsync(HangTimeout, clock ?? TimeProvider.System);
    }

    internal static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static async Task<bool> CompletesAsync(Task task, CancellationToken token)
    {
        try { await task.WaitAsync(HangTimeout, token); return true; }
        catch (TimeoutException) { return false; }
    }

    internal static Task UntilCancelled(CancellationToken token) =>
        new TaskCompletionSource().Task.WaitAsync(token);
}

/// <summary>Observe test-owned files without sleeping or racing a notification against the initial check.</summary>
internal sealed class FileSignal : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly MacFileNotifications? native;
    private readonly Channel<bool> changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    internal FileSignal(params string[] directories)
    {
        foreach (string directory in directories)
            Assert.True(Directory.Exists(directory), "The test-owned directory must exist before watching it.");
        if (OperatingSystem.IsMacOS())
        {
            native = new MacFileNotifications(directories, Notify, Failed);
            return;
        }

        foreach (string directory in directories)
        {
            var watcher = new FileSystemWatcher(directory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += Changed;
            watcher.Created += Changed;
            watcher.Deleted += Changed;
            watcher.Renamed += Changed;
            watcher.Error += (_, args) => Failed(args.GetException());
            watcher.EnableRaisingEvents = true;
            watchers.Add(watcher);
        }
    }

    private void Changed(object sender, FileSystemEventArgs args) => changes.Writer.TryWrite(true);
    internal void Notify() => changes.Writer.TryWrite(true);

    /// <summary>
    /// A watcher's failure. One whose buffer overflowed, as Windows' does under heavy file activity, lost which changes it saw, not that
    /// something changed, and goes on watching: the condition is checked again (FIX-170). Any other failure ends the wait with it.
    /// </summary>
    internal void Failed(Exception error)
    {
        if (error is InternalBufferOverflowException) changes.Writer.TryWrite(true);
        else changes.Writer.TryComplete(error);
    }

    internal Task UntilAsync(Func<bool> condition, string because, CancellationToken cancellationToken = default) =>
        UntilAsync(condition, because, TestTiming.HangTimeout, cancellationToken);

    internal Task UntilAsync(Func<bool> condition, string because, TimeSpan hangTimeout, CancellationToken cancellationToken = default) =>
        UntilAsync(condition, because, hangTimeout, TimeProvider.System, cancellationToken);

    internal async Task UntilAsync(Func<bool> condition, string because, TimeSpan hangTimeout, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        long started = clock.GetTimestamp();
        using var timeout = new CancellationTokenSource(hangTimeout, clock);
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        CancellationToken waiting = guard.Token;
        try
        {
            while (true)
            {
                // A synchronous state read can wait for a worker lock. The caller must be able to stop waiting for it.
                bool holds = await Task.Run(Holds, waiting).WaitAsync(waiting).ConfigureAwait(false);
                CheckDeadline();
                if (holds) return;
                await changes.Reader.ReadAsync(waiting).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Assert.Fail("Timed out waiting for " + because);
        }

        // Windows refuses a read while another process replaces the file; that moment means not yet, so check again.
        bool Holds()
        {
            CheckDeadline();
            try
            {
                return condition();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                changes.Writer.TryWrite(true);
                return false;
            }
        }

        void CheckDeadline()
        {
            // A timer callback may still be queued when a read finishes after the deadline.
            waiting.ThrowIfCancellationRequested();
            if (hangTimeout != Timeout.InfiniteTimeSpan && clock.GetElapsedTime(started) >= hangTimeout)
                throw new OperationCanceledException(waiting);
        }
    }

    internal void Until(Func<bool> condition, string because, CancellationToken cancellationToken = default) =>
        UntilAsync(condition, because, cancellationToken).GetAwaiter().GetResult();

    internal void Until(Func<bool> condition, string because, TimeSpan hangTimeout, CancellationToken cancellationToken = default) =>
        UntilAsync(condition, because, hangTimeout, cancellationToken).GetAwaiter().GetResult();

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS()) native?.Dispose();
        foreach (FileSystemWatcher watcher in watchers) watcher.Dispose();
        changes.Writer.TryComplete();
    }
}
