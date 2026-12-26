// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

/// <summary>
/// The folders of this process's secret scans, which from 0.9.7 can hold commit messages (FIX-250). A scan deletes its own folder as it
/// ends. The process can end first: a command stops waiting for the scan of a canceled judgment, and on Unix a termination signal and a
/// hang-up end the process at once. Its end now stops each scan, waits briefly for it, and deletes what is left.
/// </summary>
/// <remarks>A process that is killed outright (SIGKILL) or loses its power leaves the folder, which only its account can open.</remarks>
internal static class ScanFolders
{
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(2);
    private static readonly object Gate = new();
    private static readonly HashSet<Scan> Running = [];
    private static readonly HashSet<string> Left = new(StringComparer.Ordinal);
    // Kept for the life of the process: a registration that is collected no longer handles its signal.
    private static readonly List<PosixSignalRegistration> Signals = [];
    private static bool watched;

    /// <summary>Watches for the end of this process. The program that it is calls this before it handles a signal itself.</summary>
    /// <remarks>
    /// Handlers run in the reverse order of their registration, so this one sees whether another keeps the process alive, as the daemon's
    /// host does to end its work in order. It then leaves the scans alone. The signal otherwise ends the process as it did before.
    /// </remarks>
    internal static void Watch()
    {
        lock (Gate)
        {
            if (watched) return;
            watched = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => EndAll(static _ => true, ExitWait);
            if (OperatingSystem.IsWindows()) return;
            foreach (PosixSignal signal in (PosixSignal[])[PosixSignal.SIGTERM, PosixSignal.SIGHUP])
                Signals.Add(PosixSignalRegistration.Create(signal, static context => { if (!context.Cancel) EndAll(static _ => true, ExitWait); }));
        }
    }

    /// <summary>Names the folder that a scan is about to create. The scan has ended when the answer is disposed.</summary>
    internal static Scan Begin(string folder, CancellationToken cancellationToken)
    {
        var scan = new Scan(folder, cancellationToken);
        lock (Gate) Running.Add(scan);
        return scan;
    }

    /// <summary>Deletes a folder of a scan. False when a file of it cannot be deleted yet.</summary>
    internal static bool TryDelete(string folder)
    {
        try
        {
            // Git writes its objects read-only, which Windows deletes only after the attribute is cleared.
            if (Directory.Exists(folder)) WorkspaceCleanup.Delete(folder);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Stops the scans whose folder <paramref name="which"/> selects and waits for them, at most <paramref name="wait"/>, then deletes what
    /// they left. A test selects its own, since other tests in the same host may be scanning.
    /// </summary>
    internal static void EndAll(Func<string, bool> which, TimeSpan wait)
    {
        Scan[] running;
        lock (Gate) running = [.. Running.Where(scan => which(scan.Folder))];
        foreach (Scan scan in running) scan.Stop();

        string[] left;
        lock (Gate)
        {
            long started = Stopwatch.GetTimestamp();
            while (Running.Any(scan => which(scan.Folder)) && wait - Stopwatch.GetElapsedTime(started) is { Ticks: > 0 } remaining) Monitor.Wait(Gate, remaining);
            left = [.. Running.Select(scan => scan.Folder).Concat(Left).Where(which)];
        }
        // A process of the scan that was just stopped can hold a file a moment longer.
        foreach (string folder in left)
            for (int attempt = 1; !TryDelete(folder) && attempt < 10; attempt++) Thread.Sleep(50);
    }

    /// <summary>A scan that is running, its folder, and the token that stops it, for its caller's reason or because the process ends.</summary>
    internal sealed class Scan(string folder, CancellationToken cancellationToken) : IDisposable
    {
        private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        internal string Folder => folder;

        internal CancellationToken Stopped => stop.Token;

        internal void Stop()
        {
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { /* The scan has just ended. */ }
        }

        public void Dispose()
        {
            stop.Dispose();
            lock (Gate)
            {
                Running.Remove(this);
                if (Directory.Exists(folder)) Left.Add(folder);
                Monitor.PulseAll(Gate);
            }
        }
    }
}
