// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Workers;

namespace Vericairn.Adapters.Git;

/// <summary>
/// The folders of this process's secret scans, which from 0.9.7 can hold commit messages (FIX-250). A scan deletes its own folder as it
/// ends. A command whose judgment was canceled stops waiting for its scan, so the process could exit first and leave the folder behind.
/// Its exit now waits briefly for the scan to end, then deletes what is left.
/// </summary>
internal static class ScanFolders
{
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(2);
    private static readonly object Gate = new();
    private static readonly HashSet<string> Running = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Left = new(StringComparer.Ordinal);
    private static bool exitHooked;

    /// <summary>Names the folder that a scan is about to create. The scan has ended when the answer is disposed.</summary>
    internal static IDisposable Begin(string folder)
    {
        lock (Gate)
        {
            Running.Add(folder);
            if (!exitHooked) AppDomain.CurrentDomain.ProcessExit += (_, _) => EndAll(static _ => true, ExitWait);
            exitHooked = true;
        }
        return new Scan(folder);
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
    /// Waits for the scans whose folder <paramref name="which"/> selects, at most <paramref name="wait"/>, then deletes what they left. A
    /// test selects its own, since other tests in the same host may be scanning.
    /// </summary>
    internal static void EndAll(Func<string, bool> which, TimeSpan wait)
    {
        string[] left;
        lock (Gate)
        {
            long started = Stopwatch.GetTimestamp();
            while (Running.Any(which) && wait - Stopwatch.GetElapsedTime(started) is { Ticks: > 0 } remaining) Monitor.Wait(Gate, remaining);
            left = [.. Running.Concat(Left).Where(which)];
        }
        // A process of the scan that was just stopped can hold a file a moment longer.
        foreach (string folder in left)
            for (int attempt = 1; !TryDelete(folder) && attempt < 10; attempt++) Thread.Sleep(50);
    }

    private sealed class Scan(string folder) : IDisposable
    {
        public void Dispose()
        {
            lock (Gate)
            {
                Running.Remove(folder);
                if (Directory.Exists(folder)) Left.Add(folder);
                Monitor.PulseAll(Gate);
            }
        }
    }
}
