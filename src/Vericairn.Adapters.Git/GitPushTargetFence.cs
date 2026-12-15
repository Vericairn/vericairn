// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Vericairn.Records.Processes;

namespace Vericairn.Adapters.Git;

/// <summary>Holds the local receiving repository's verified target ref through its conditional topic update.</summary>
internal sealed class GitPushTargetFence(Process process) : IDisposable
{
    internal static GitPushTargetFence? TryAcquire(ProcessStartInfo info, string reference, string expected)
    {
        info.RedirectStandardInput = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        Process? started;
        try { started = ProgramPath.Start(info); }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException) { return null; }
        if (started is null) return null;

        var fence = new GitPushTargetFence(started);
        GitChildren.Contain(started);
        GitChildren.Track(started);
        bool prepared = false;
        try
        {
            // Preparing the transaction acquires the receiving repository's normal ref lock and checks its expected tip
            // under the lock. Keep the transaction open until receive-pack finishes its own update of the topic.
            started.StandardInput.Write($"start\noption no-deref\nverify {reference} {expected}\nprepare\n");
            started.StandardInput.Flush();
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            prepared = ReadAcknowledgement(started, budget.Token) == "start: ok"
                && ReadAcknowledgement(started, budget.Token) == "prepare: ok";
            return prepared ? fence : null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (!prepared) fence.Dispose();
        }
    }

    // Only fixed transaction acknowledgments are expected. Git's diagnostics are never returned to the caller.
    private static string? ReadAcknowledgement(Process process, CancellationToken token) =>
        process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(token).GetAwaiter().GetResult();

    internal bool Held => !process.HasExited;

    public void Dispose()
    {
        try
        {
            // EOF aborts the explicit transaction. No reference update is committed by this process.
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            if (!process.WaitForExit(TimeSpan.FromSeconds(2))) GitChildren.End(process, TimeSpan.FromSeconds(2));
        }
        finally
        {
            GitChildren.Release(process);
            process.Dispose();
        }
    }
}
