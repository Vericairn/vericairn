// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using Vericairn.Records.Processes;

namespace Vericairn.TestSupport;

/// <summary>
/// The daemons one test launches for an estate through the command line. Each launch carries a request identifier chosen here, so
/// its receipt is known before the command runs, and the launched process is held through that receipt from the moment the receipt
/// names it. Stopping runs the ordinary runtime stop, then confirms through each held reference that its process exited, and
/// signals through that reference a daemon the ordinary stop missed. A launched daemon whose exit cannot be confirmed fails the test.
/// </summary>
internal sealed class LaunchedDaemons(string root) : IAsyncDisposable
{
    // How long a daemon gets to exit after the ordinary stop, and then after its signal.
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SignalWait = TimeSpan.FromSeconds(10);

    private readonly object gate = new();
    private readonly List<Guid> requests = [];
    private readonly Dictionary<Guid, DaemonLaunchProcess> held = [];
    private readonly HashSet<Guid> ended = [];
    private readonly List<Task> watchers = [];
    private readonly CancellationTokenSource watching = new();
    private Func<CancellationToken, Task>? ordinaryStop;
    private Task? stopping;
    private bool closed;

    internal string Root => root;

    /// <summary>Every launch request given out so far, in order.</summary>
    internal IReadOnlyList<Guid> Requests
    {
        get
        {
            lock (gate) return [.. requests];
        }
    }

    /// <summary>How many held daemons outlived the ordinary stop, so that stopping signaled them.</summary>
    internal int Signaled { get; private set; }

    /// <summary>The ordinary stop for this estate's runtime, which runs before any held daemon is signaled.</summary>
    internal void StopWith(Func<CancellationToken, Task> stop) => ordinaryStop = stop;

    /// <summary>A new launch request, watched from now on until the daemon its receipt names is held.</summary>
    internal Guid NextRequest()
    {
        Guid request = Guid.NewGuid();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(stopping is not null, this);
            requests.Add(request);
            CancellationToken token = watching.Token;
            watchers.Add(Task.Run(() => WatchAsync(request, token), CancellationToken.None));
        }

        return request;
    }

    /// <summary>Gives a command line that may start this estate's daemon a new launch request.</summary>
    internal Guid Request(ProcessStartInfo start)
    {
        Guid request = NextRequest();
        start.Environment[DaemonLaunchReceipt.RequestVariable] = request.ToString("N");
        return request;
    }

    /// <summary>The daemon launched for a request, held since its receipt named it; null while none is. Stopping disposes it.</summary>
    internal DaemonLaunchProcess? Held(Guid request)
    {
        TryHold(request);
        lock (gate) return held.GetValueOrDefault(request);
    }

    /// <summary>Stops every daemon launched for this test and confirms that each exited; throws naming any that did not.</summary>
    internal Task StopAsync()
    {
        lock (gate) return stopping ??= Task.Run(StopAllAsync, CancellationToken.None);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task StopAllAsync()
    {
        await watching.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(watchers).ConfigureAwait(false);
        Guid[] launched;
        lock (gate) launched = [.. requests];
        // A last read of each receipt by its known identifier, for a launch whose receipt appeared after the last poll.
        foreach (Guid request in launched) TryHold(request);

        KeyValuePair<Guid, DaemonLaunchProcess>[] daemons;
        lock (gate)
        {
            closed = true;
            daemons = [.. held];
        }

        // Without an ordinary stop, nothing asks a held daemon to exit before its signal.
        TimeSpan grace = TimeSpan.Zero;
        if (ordinaryStop is { } stop && daemons.Length > 0)
        {
            grace = StopWait;
            using var bound = new CancellationTokenSource(StopWait);
            try
            {
                await stop(bound.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A failed ordinary stop leaves each daemon to its signal below.
            }
        }

        var failures = new List<string>();
        foreach ((Guid request, DaemonLaunchProcess daemon) in daemons)
        {
            using (daemon)
            {
                if (await ExitedAsync(daemon, grace).ConfigureAwait(false)) continue;
                Signaled++;
                string? refused = null;
                try
                {
                    daemon.TryKill();
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or Win32Exception)
                {
                    refused = exception.Message;
                }

                if (!await ExitedAsync(daemon, SignalWait).ConfigureAwait(false))
                {
                    failures.Add($"Daemon {daemon.Receipt.ProcessId} of launch {request:N} did not exit after the runtime stop and its signal"
                        + (refused is null ? "." : $": {refused}"));
                }
            }
        }

        foreach (Guid request in launched)
        {
            lock (gate)
            {
                if (held.ContainsKey(request) || ended.Contains(request)) continue;
            }

            // Never held: no receipt was published (the launcher then never released its child), or the launcher retired the
            // receipt after it confirmed the child's exit. A receipt that remains must show that its process is gone.
            if (DaemonLaunchReceipt.ReadFor(root, request) is { } receipt && !await ProvenDeadAsync(receipt).ConfigureAwait(false))
                failures.Add($"Daemon {receipt.ProcessId} of launch {request:N} could be neither held nor confirmed stopped.");
        }

        watching.Dispose();
        if (failures.Count > 0)
            throw new InvalidOperationException("A daemon this test launched may still be running. " + string.Join(" ", failures));
    }

    private async Task WatchAsync(Guid request, CancellationToken cancellationToken)
    {
        try
        {
            while (!TryHold(request))
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping reads the receipt once more by its known identifier.
        }
    }

    // True once the request's daemon is held, or its receipt shows that its process is gone.
    private bool TryHold(Guid request)
    {
        lock (gate)
        {
            if (closed || held.ContainsKey(request) || ended.Contains(request)) return true;
        }

        try
        {
            if (DaemonLaunchReceipt.ReadFor(root, request) is not { } receipt) return false;
            DaemonLaunchProcess? daemon = DaemonLaunchProcess.Open(receipt);
            lock (gate)
            {
                if (daemon is not null)
                {
                    if (closed || !held.TryAdd(request, daemon)) daemon.Dispose();
                    return true;
                }

                if (!DaemonLaunchProcess.IsProvenDead(receipt)) return false;
                ended.Add(request);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception)
        {
            // Unreadable evidence now; the next poll or the last read tries again.
            return false;
        }
    }

    private static async Task<bool> ExitedAsync(DaemonLaunchProcess daemon, TimeSpan wait)
    {
        using var bound = new CancellationTokenSource(wait);
        try
        {
            await daemon.WaitForExitAsync(bound.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task<bool> ProvenDeadAsync(DaemonLaunchReceipt receipt)
    {
        using var bound = new CancellationTokenSource(SignalWait);
        try
        {
            while (!DaemonLaunchProcess.IsProvenDead(receipt))
                await Task.Delay(25, bound.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            return false;
        }
    }
}
